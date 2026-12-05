using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Platform.Identity.Services.Audit;
using Platform.Laboratories.Infrastructure.Persistence;
namespace Platform.Api.Modules.Identity.RateLimiting;

/// <summary>
/// IDN-05: ograničenje broja pokušaja po IP adresi klijenta (prijava, reset lozinke, promena statusa naloga, MFA).
/// Politike su u <see cref="IdentityRateLimitPolicyCatalog"/>.
/// </summary>
public static class IdentityRateLimitingExtensions
{
    private const string LogCategory = "Platform.Api.Modules.Identity.RateLimiting";

    public static IServiceCollection AddIdentityRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<IdentityRateLimitOptions>()
            .Bind(configuration.GetSection(IdentityRateLimitOptions.Section))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<IdentityRateLimitOptions>, IdentityRateLimitOptionsValidator>();

        // X-Forwarded-For se prihvata ISKLJUČIVO od eksplicitno navedenih proxy-ja.
        // Bez toga bi napadač slao lažnu adresu u svakom zahtevu i zaobišao limiter.
        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IOptions<IdentityRateLimitOptions>>((forwarded, rateLimit) =>
            {
                forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                forwarded.ForwardLimit = 1; // uzima se samo adresa koju je dopisao naš proxy
                forwarded.KnownProxies.Clear();
                forwarded.KnownIPNetworks.Clear(); // podrazumevano veruje loopback-u; ovde ništa nije implicitno
                foreach (var proxy in rateLimit.Value.KnownProxies)
                    if (IPAddress.TryParse(proxy, out var address)) forwarded.KnownProxies.Add(address);
                foreach (var network in rateLimit.Value.KnownNetworks)
                    if (System.Net.IPNetwork.TryParse(network, out var parsed)) forwarded.KnownIPNetworks.Add(parsed);

                // Pažnja: kada su obe liste prazne, ForwardedHeadersMiddleware NE proverava izvor
                // i prihvata header od bilo koga. Zato bez podešenog proxy-ja potpuno isključujemo obradu.
                if (forwarded.KnownProxies.Count == 0 && forwarded.KnownIPNetworks.Count == 0)
                    forwarded.ForwardedHeaders = ForwardedHeaders.None;
            });

        services.AddSingleton<PasswordChangeAccountRateLimiter>();

        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            foreach (var policy in IdentityRateLimitPolicyCatalog.All)
                limiter.AddPolicy(policy.Name, http => Partition(http, policy.Window));
            limiter.OnRejected = OnRejected;
        });

        return services;
    }

    /// <summary>Mora se pozvati pre autentifikacije i mapiranja endpointa.</summary>
    public static WebApplication UseIdentityRateLimiting(this WebApplication app)
    {
        app.UseForwardedHeaders(); // prvo: RemoteIpAddress postaje stvarna adresa klijenta
        app.UseRouting();          // limiter mora da vidi endpoint da bi znao koja politika važi
        app.UseRateLimiter();
        return app;
    }

    /// <summary>
    /// Ključ particije. IPv6 se svodi na /64 jer jedan korisnik obično dobija ceo /64 blok
    /// i mogao bi da menja adrese unutar njega.
    /// </summary>
    public static string ClientPartitionKey(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    private static RateLimitPartition<string> Partition(HttpContext http, Func<IdentityRateLimitOptions, WindowLimit> select)
    {
        var limit = select(http.RequestServices.GetRequiredService<IOptions<IdentityRateLimitOptions>>().Value);
        // Sliding window: nema "duple ture" na granici prozora kao kod fixed window.
        return RateLimitPartition.GetSlidingWindowLimiter(
            ClientPartitionKey(http.Connection.RemoteIpAddress),
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = limit.PermitLimit,
                Window = TimeSpan.FromSeconds(limit.WindowSeconds),
                SegmentsPerWindow = SegmentsPerWindow,
                QueueLimit = 0,
                AutoReplenishment = true
            });
    }

    private const int SegmentsPerWindow = 6;

    private static async ValueTask OnRejected(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var http = context.HttpContext;
        // Isti identifikator koji koriste ostali delovi identity modula (AUD-04, OPS-08).
        var correlation = http.TraceIdentifier;
        var policyName = http.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;
        var policy = IdentityRateLimitPolicyCatalog.Find(policyName);

        http.Response.Headers["X-Correlation-ID"] = correlation;
        http.Response.Headers.CacheControl = "no-store";
        // Namerno: odbijanje bez poznate IP politike (ne bi trebalo da se desi) dobija login prozor, kao i pre kataloga,
        // pa Retry-After uvek postoji i nikad nije kraći od stvarnog prozora login politike.
        http.Response.Headers.RetryAfter = RetryAfterSeconds(context.Lease, http, policy ?? IdentityRateLimitPolicyCatalog.Login)
            .ToString(CultureInfo.InvariantCulture);

        // Bez emaila, lozinke, MFA koda ili tela zahteva u logu (AUD-03).
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(LogCategory).LogWarning(
            "Rate limit exceeded. Policy={Policy} Client={Client} CorrelationId={CorrelationId}",
            policyName ?? "unknown", ClientPartitionKey(http.Connection.RemoteIpAddress), correlation);

        if (policy?.Audit is { } audit)
            await AuditThrottledRequestAsync(http, audit, correlation);

        // Isti odgovor bez obzira na nalog, da se ne bi otkrilo da li postoji (IDN-04, OPS-07).
        await http.Response.WriteAsJsonAsync(new
        {
            code = "rate_limited",
            message = "Previse pokusaja. Pokusajte ponovo kasnije."
        }, cancellationToken);
    }

    private static async Task AuditThrottledRequestAsync(HttpContext http, ThrottledRequestAudit audit, string correlation)
    {
        var logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(LogCategory);
        // The rejection has happened even if the client disconnects. Bound the audit attempt
        // independently of RequestAborted; an unavailable writer must not change the 429.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var scopeResult = await PersistenceOperation.RunAsync(() =>
            Task.FromResult(http.RequestServices.GetRequiredService<IServiceScopeFactory>()));
        if (scopeResult is not PersistenceResult<IServiceScopeFactory>.Success scopes)
        {
            logger.LogError("Throttled {Kind} audit unavailable. CorrelationId={CorrelationId}", audit.Kind, correlation);
            return;
        }
        // This operation observes even a late failure after the response deadline has passed.
        var write = WriteObservedInScopeAsync(scopes.Value, audit, correlation, timeout.Token);
        var completion = await PersistenceOperation.RunAsync(() => write.WaitAsync(timeout.Token));
        if (completion is not PersistenceResult<PersistenceResult<bool>>.Success { Value: PersistenceResult<bool>.Success })
        {
            if (timeout.IsCancellationRequested)
                logger.LogError("Throttled {Kind} audit timed out. CorrelationId={CorrelationId}", audit.Kind, correlation);
            else
                logger.LogError("Throttled {Kind} audit unavailable. CorrelationId={CorrelationId}", audit.Kind, correlation);
        }

        static Task<PersistenceResult<bool>> WriteObservedInScopeAsync(IServiceScopeFactory scopes, ThrottledRequestAudit audit,
            string correlation, CancellationToken ct) =>
            PersistenceOperation.RunAsync(async () =>
            {
                // The task owns its scope until the writer finishes, even if an adapter ignores
                // cancellation and outlives the response. It never retains the HttpContext.
                await using var scope = scopes.CreateAsyncScope();
                await audit.Write(scope.ServiceProvider.GetRequiredService<IdentityAuditProducer>(), correlation, ct);
                return true;
            });
    }

    /// <summary>
    /// Sliding window ne vraća uvek RetryAfter u metapodacima. Tada se vraća trajanje celog prozora politike:
    /// to je jedina vrednost za koju je sigurno da posle nje zahtev prolazi. Kraće vreme (npr. jedan
    /// segment) moglo bi da bude premalo ako su svi zahtevi stigli u poslednjem segmentu.
    /// </summary>
    private static int RetryAfterSeconds(RateLimitLease lease, HttpContext http, IdentityRateLimitPolicy policy)
    {
        if (lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            return Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));

        var options = http.RequestServices.GetRequiredService<IOptions<IdentityRateLimitOptions>>().Value;
        return Math.Max(1, policy.Window(options).WindowSeconds);
    }
}
