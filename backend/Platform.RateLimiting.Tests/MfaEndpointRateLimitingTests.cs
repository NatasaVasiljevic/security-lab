using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using Platform.Api.Modules.Identity.RateLimiting;
using Platform.Audit.Contracts;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Mfa;
using Platform.Identity.Interfaces;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Testing;
using Platform.SessionSecurity.Contracts;

namespace Platform.RateLimiting.Tests;

/// <summary>
/// IDN-05 / SEC-04 (#270): the routes that accept a TOTP code are limited per client before <c>MfaService</c>.
///
/// The requests go through the real pipeline of Program.cs (CSRF, session check, Access, rate limiter,
/// AuthController). <c>IMfaService</c> and <c>ISessionManager</c> are replaced: the per-account MFA lockout and the
/// session store are not the subject of IDN-05 and are tested in Platform.Identity.Tests.
/// </summary>
[TestFixture, Category("Integration"), Category("IDN-05")]
public sealed class MfaEndpointRateLimitingTests
{
    private const string VerifyPath = "/api/auth/mfa/verify";
    private const string EnrollConfirmPath = "/api/auth/mfa/enroll/confirm";
    private const string RequiredConfirmPath = "/api/auth/mfa/enroll/required/confirm";

    private const string ClientA = "203.0.113.10";
    private const string ClientB = "203.0.113.20";
    private const int Limit = 3;
    private const int WindowSeconds = 300;

    private const string WrongCode = "654321";

    private static readonly string[] CodeRoutes = [VerifyPath, EnrollConfirmPath, RequiredConfirmPath];

    // ---------------------------------------------------------------- limit na svakoj ruti sa TOTP kodom

    [TestCaseSource(nameof(CodeRoutes))]
    public async Task WrongCodes_AboveTheLimit_AreAnswered429_WithRetryAfter(string path)
    {
        using var api = new MfaApiFactory(Limit);

        for (var i = 1; i <= Limit; i++)
            Assert.That((await SendCode(api, path, ClientA, WrongCode)).Response.StatusCode,
                Is.EqualTo(StatusCodes.Status401Unauthorized), $"Pokusaj {i} treba da stigne do provere koda.");

        var blocked = await SendCode(api, path, ClientA, WrongCode);

        Assert.Multiple(() =>
        {
            Assert.That(blocked.Response.StatusCode, Is.EqualTo(StatusCodes.Status429TooManyRequests),
                $"{path} nema [EnableRateLimiting(RateLimitPolicies.MfaVerify)] na akciji.");
            Assert.That(int.TryParse(blocked.Response.Headers.RetryAfter.ToString(), out var seconds), Is.True,
                "Retry-After mora biti broj sekundi.");
            Assert.That(seconds, Is.InRange(1, WindowSeconds));
            Assert.That(blocked.Response.Headers.CacheControl.ToString(), Does.Contain("no-store"));
            Assert.That(blocked.Response.Headers["X-Correlation-ID"].ToString(), Is.Not.Empty);
        });
        Assert.That(await BodyCode(blocked), Is.EqualTo("rate_limited"));
    }

    [TestCaseSource(nameof(CodeRoutes))]
    public async Task ThrottledAttempt_NeverReachesTheCodeCheck(string path)
    {
        using var api = new MfaApiFactory(Limit);
        for (var i = 0; i < Limit; i++) await SendCode(api, path, ClientA, WrongCode);
        var checksBefore = api.Mfa.Calls;

        var blocked = await SendCode(api, path, ClientA, CountingMfaService.ValidCode);

        Assert.Multiple(() =>
        {
            Assert.That(blocked.Response.StatusCode, Is.EqualTo(StatusCodes.Status429TooManyRequests),
                "Posle blokade ni tacan kod ne sme da prodje: inace napadac sazna da je pogodio.");
            Assert.That(api.Mfa.Calls, Is.EqualTo(checksBefore),
                "Blokirani zahtev ne sme da potrosi proveru koda ni brojac zakljucavanja naloga.");
            Assert.That(blocked.Response.Headers.SetCookie.ToString(), Does.Not.Contain(SessionCookie.Name));
        });
    }

    [Test]
    public async Task AllCodeRoutes_ShareOneCounterPerClient()
    {
        // Promena rute ne daje nove pokusaje: sva tri endpointa pogadjaju isti 6-cifreni prostor.
        using var api = new MfaApiFactory(Limit);
        await SendCode(api, VerifyPath, ClientA, WrongCode);
        await SendCode(api, EnrollConfirmPath, ClientA, WrongCode);
        await SendCode(api, RequiredConfirmPath, ClientA, WrongCode);

        var blocked = await SendCode(api, VerifyPath, ClientA, WrongCode);

        Assert.That(blocked.Response.StatusCode, Is.EqualTo(StatusCodes.Status429TooManyRequests));
    }

    [Test]
    public async Task Throttling_IsPerClient_AnotherClientStillReachesTheCodeCheck()
    {
        using var api = new MfaApiFactory(Limit);
        for (var i = 0; i < Limit; i++) await SendCode(api, VerifyPath, ClientA, WrongCode);
        Assert.That((await SendCode(api, VerifyPath, ClientA, WrongCode)).Response.StatusCode,
            Is.EqualTo(StatusCodes.Status429TooManyRequests));

        var other = await SendCode(api, EnrollConfirmPath, ClientB, CountingMfaService.ValidCode);

        Assert.That(other.Response.StatusCode, Is.EqualTo(StatusCodes.Status200OK));
    }

    [Test]
    public async Task RotatingForwardedForHeader_DoesNotBypassTheLimit()
    {
        // Nijedan proxy nije podesen, pa se X-Forwarded-For ignorise i na MFA rutama.
        using var api = new MfaApiFactory(Limit);
        for (var i = 0; i < Limit; i++)
            await SendCode(api, VerifyPath, ClientA, WrongCode, forwardedFor: $"198.51.100.{i + 1}");

        var spoofed = await SendCode(api, VerifyPath, ClientA, WrongCode, forwardedFor: "198.51.100.99");

        Assert.That(spoofed.Response.StatusCode, Is.EqualTo(StatusCodes.Status429TooManyRequests));
    }

    [Test]
    public async Task CorrectCode_WithinTheLimit_StillWorks()
    {
        using var api = new MfaApiFactory(Limit);

        var ok = await SendCode(api, EnrollConfirmPath, ClientA, CountingMfaService.ValidCode);

        Assert.That(ok.Response.StatusCode, Is.EqualTo(StatusCodes.Status200OK));
    }

    [Test]
    public async Task LoginAttempts_DoNotUseUpTheMfaLimit()
    {
        // Login ima svoj brojac: korisnik koji je pogresio lozinku i dalje moze da unese kod.
        using var api = new MfaApiFactory(Limit);
        for (var i = 0; i < Limit * 2; i++) await Login(api, ClientA);

        var code = await SendCode(api, VerifyPath, ClientA, WrongCode);

        Assert.That(code.Response.StatusCode, Is.EqualTo(StatusCodes.Status401Unauthorized));
    }

    // ---------------------------------------------------------------- audit / log (AUD-01, AUD-03)

    [Test]
    public async Task ThrottledAttempt_WritesOneAnonymousMfaAudit_WithServerCorrelationAndNoSecrets()
    {
        var audit = new MfaThrottleAuditWriter(MfaThrottleAuditWriter.Mode.Record);
        using var api = new MfaApiFactory(Limit, audit);
        for (var i = 0; i < Limit; i++) await SendCode(api, VerifyPath, ClientA, WrongCode);

        var blocked = await SendCode(api, VerifyPath, ClientA, WrongCode, correlation: "client-correlation");

        var throttled = audit.Writes.Where(value => value.Draft.EventType == AuditEventTypes.AuthMfaThrottled).ToList();
        var serialized = JsonSerializer.Serialize(throttled.Select(value => new { value.Draft, value.Context }));
        var logs = string.Join('\n', api.Logs.Messages);
        Assert.That(throttled, Has.Count.EqualTo(1), "Jedno odbijanje, jedan auth.mfa.throttled zapis.");
        Assert.Multiple(() =>
        {
            Assert.That(blocked.Response.StatusCode, Is.EqualTo(StatusCodes.Status429TooManyRequests));
            Assert.That(audit.Writes.Any(value => value.Draft.EventType == AuditEventTypes.AuthLoginThrottled), Is.False,
                "MFA ruta ne sme da se audituje kao odbijena prijava.");
            Assert.That(throttled[0].Draft.Outcome, Is.EqualTo(AuditOutcome.Denied));
            Assert.That(throttled[0].Draft.Resource, Is.Null);
            Assert.That(throttled[0].Draft.Details, Is.Null);
            Assert.That(throttled[0].Context.Actor, Is.EqualTo(AuditActor.Anonymous));
            Assert.That(throttled[0].Context.CorrelationId,
                Is.EqualTo(blocked.Response.Headers["X-Correlation-ID"].ToString()));
            Assert.That(throttled[0].Context.CorrelationId, Is.Not.EqualTo("client-correlation"));
            Assert.That(serialized, Does.Not.Contain(WrongCode).And.Not.Contain(FakeSessionManager.PendingToken));
            Assert.That(logs, Does.Not.Contain(WrongCode).And.Not.Contain(FakeSessionManager.PendingToken));
            Assert.That(api.Logs.Messages.Any(message => message.Contains("Rate limit exceeded")
                && message.Contains(RateLimitPolicies.MfaVerify)), Is.True);
        });
    }

    [TestCase(MfaThrottleAuditWriter.Mode.Unavailable)]
    [TestCase(MfaThrottleAuditWriter.Mode.Rejected)]
    public async Task ThrottledAuditFailure_Keeps429AndDoesNotCheckTheCode(MfaThrottleAuditWriter.Mode mode)
    {
        var audit = new MfaThrottleAuditWriter(mode);
        using var api = new MfaApiFactory(Limit, audit);
        for (var i = 0; i < Limit; i++) await SendCode(api, VerifyPath, ClientA, WrongCode);
        var checksBefore = api.Mfa.Calls;

        var blocked = await SendCode(api, VerifyPath, ClientA, CountingMfaService.ValidCode);

        Assert.Multiple(() =>
        {
            Assert.That(blocked.Response.StatusCode, Is.EqualTo(StatusCodes.Status429TooManyRequests));
            Assert.That(blocked.Response.Headers.RetryAfter.ToString(), Is.Not.Empty);
            Assert.That(api.Mfa.Calls, Is.EqualTo(checksBefore));
            Assert.That(audit.Writes.Count(value => value.Draft.EventType == AuditEventTypes.AuthMfaThrottled),
                Is.EqualTo(1));
            Assert.That(api.Logs.Messages.Any(message => message.Contains("Audit write")), Is.True,
                "Neuspeo audit mora ostati vidljiv u operativnom logu.");
        });
        Assert.That(await BodyCode(blocked), Is.EqualTo("rate_limited"));
    }

    [Test]
    public async Task AuditWriterIgnoringCancellation_DoesNotHoldThe429Response()
    {
        var audit = new MfaThrottleAuditWriter(MfaThrottleAuditWriter.Mode.Pending);
        using var api = new MfaApiFactory(Limit, audit);
        for (var i = 0; i < Limit; i++) await SendCode(api, VerifyPath, ClientA, WrongCode);

        var blocked = await SendCode(api, VerifyPath, ClientA, WrongCode).WaitAsync(TimeSpan.FromSeconds(5));
        var deadlineCancelled = audit.Token.IsCancellationRequested;
        audit.Pending.TrySetResult(AuditWriteResult.Unavailable());
        await audit.Finished.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Multiple(() =>
        {
            Assert.That(blocked.Response.StatusCode, Is.EqualTo(StatusCodes.Status429TooManyRequests));
            Assert.That(deadlineCancelled, Is.True, "Audit dobija svoj rok i ne drzi odgovor duze od njega.");
            Assert.That(api.Logs.Messages.Any(message => message.Contains("Throttled mfa audit timed out")), Is.True);
        });
    }

    // ---------------------------------------------------------------- pomocno

    /// <summary>
    /// Salje kod direktno u pipeline: jedino tako test bira IP adresu klijenta. Sesija i CSRF par su kao iz
    /// pravog frontenda: <c>enroll/confirm</c> trazi Active sesiju, druge dve rute MfaPending sesiju.
    /// </summary>
    private static async Task<HttpContext> SendCode(MfaApiFactory api, string path, string remoteIp, string code,
        string? forwardedFor = null, string? correlation = null)
    {
        var session = path == EnrollConfirmPath ? FakeSessionManager.ActiveToken : FakeSessionManager.PendingToken;
        using var tokenClient = api.CreateClient();
        var csrf = await CsrfPair.FetchAsync(tokenClient, session);
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { code }));

        return await api.Server.SendAsync(ctx =>
        {
            ctx.Request.Method = HttpMethods.Post;
            ctx.Request.Path = path;
            ctx.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
            if (forwardedFor is not null) ctx.Request.Headers["X-Forwarded-For"] = forwardedFor;
            if (correlation is not null) ctx.Request.Headers["X-Correlation-ID"] = correlation;
            ctx.Request.Headers.Cookie = $"{SessionCookie.Name}={session}";
            csrf.ApplyTo(ctx.Request);
            ctx.Request.ContentType = "application/json";
            ctx.Request.ContentLength = bytes.Length;
            ctx.Request.Body = new MemoryStream(bytes);
        });
    }

    private static async Task<HttpContext> Login(MfaApiFactory api, string remoteIp)
    {
        using var tokenClient = api.CreateClient();
        var csrf = await CsrfPair.FetchAsync(tokenClient);
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new { email = FakeCredentialVerifier.ValidEmail, password = "Pogresna-Lozinka-1!" }));

        return await api.Server.SendAsync(ctx =>
        {
            ctx.Request.Method = HttpMethods.Post;
            ctx.Request.Path = "/api/auth/login";
            ctx.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
            csrf.ApplyTo(ctx.Request);
            ctx.Request.ContentType = "application/json";
            ctx.Request.ContentLength = bytes.Length;
            ctx.Request.Body = new MemoryStream(bytes);
        });
    }

    private static async Task<string?> BodyCode(HttpContext ctx)
    {
        using var reader = new StreamReader(ctx.Response.Body);
        using var json = JsonDocument.Parse(await reader.ReadToEndAsync());
        return json.RootElement.GetProperty("code").GetString();
    }

    private sealed class MfaApiFactory(int permitLimit, ITrustedAuditWriter? auditWriter = null)
        : WebApplicationFactory<Program>
    {
        public CountingMfaService Mfa { get; } = new();
        public CapturingLoggerProvider Logs { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Real Program registrations: CSRF, session check, Access, central audit producer and the limiter.
            builder.UseEnvironment("Production");
            builder.ConfigureLogging(logging =>
            {
                logging.ClearProviders();
                logging.AddProvider(Logs);
            });
            builder.UseSetting("RateLimiting:MfaVerify:PermitLimit", permitLimit.ToString());
            builder.UseSetting("RateLimiting:MfaVerify:WindowSeconds", WindowSeconds.ToString());
            builder.UseSetting("RateLimiting:Login:PermitLimit", permitLimit.ToString());
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IMfaService>();
                services.AddSingleton<IMfaService>(Mfa);
                services.RemoveAll<ISessionManager>();
                services.AddSingleton<ISessionManager, FakeSessionManager>();
                services.RemoveAll<ICredentialVerifier>();
                services.AddSingleton<ICredentialVerifier, FakeCredentialVerifier>();
                services.RemoveAll<ISessionCreator>();
                services.AddSingleton<ISessionCreator, FakeSessionCreator>();
                services.RemoveAll<IMfaCredentialsStore>();
                services.AddSingleton<IMfaCredentialsStore, NoMfaCredentialsStore>();
                services.RemoveAll<ITrustedAuditWriter>();
                services.AddSingleton<ITrustedAuditWriter>(auditWriter ?? new SuccessfulAuditWriter());
                // IDN-11 (Team 09, #479): a confirmed enrollment rotates the session. This host has no database, so
                // the rotation is replaced as well; these tests check only the limiter.
                services.RemoveAll<IRotateSessionUseCase>();
                services.AddSingleton<IRotateSessionUseCase, AlwaysRotatingSessionUseCase>();
            });
        }
    }
}

/// <summary>IDN-11 (Team 09): a session rotation that always succeeds, for a host without the session database.</summary>
internal sealed class AlwaysRotatingSessionUseCase : IRotateSessionUseCase
{
    private static readonly DateTimeOffset AbsoluteExpiry = new(2100, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public ValueTask<SessionRotationResult> RotateAsync(
        RotateSessionRequest? request, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(SessionRotationResult.Rotated("rotated-session-token", AbsoluteExpiry));
}

/// <summary>Accepts one code and counts how many times a code really reached the MFA check.</summary>
internal sealed class CountingMfaService : IMfaService
{
    public const string ValidCode = "123456";

    private int _calls;
    public int Calls => Volatile.Read(ref _calls);

    public Task<(MfaOutcome Outcome, string? Uri)> EnrollAsync(
        string? rawToken, string? password, string correlationId, CancellationToken ct) =>
        Task.FromResult<(MfaOutcome, string?)>((MfaOutcome.InvalidRequest, null));

    public Task<(MfaOutcome Outcome, string? Uri)> EnrollRequiredAsync(
        string? rawToken, string correlationId, CancellationToken ct) =>
        Task.FromResult<(MfaOutcome, string?)>((MfaOutcome.InvalidRequest, null));

    public Task<MfaOutcome> ConfirmEnrollAsync(
        string? rawToken, string? code, string correlationId, CancellationToken ct) =>
        Task.FromResult(Check(code));

    public Task<MfaOutcome> ConfirmEnrollRequiredAsync(
        string? rawToken, string? code, string correlationId, CancellationToken ct) =>
        Task.FromResult(Check(code));

    public Task<(MfaOutcome Outcome, IssuedSession? Session)> VerifyAsync(
        string? rawToken, string? code, string correlationId, CancellationToken ct) =>
        Task.FromResult<(MfaOutcome, IssuedSession?)>(Check(code) == MfaOutcome.Success
            ? (MfaOutcome.Success, NewSession())
            : (MfaOutcome.InvalidCode, null));

    private static IssuedSession NewSession() =>
        new(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(1));

    private MfaOutcome Check(string? code)
    {
        Interlocked.Increment(ref _calls);
        return code == ValidCode ? MfaOutcome.Success : MfaOutcome.InvalidCode;
    }
}

/// <summary>Two known sessions: an Active one for enrollment and a MfaPending one for the second login step.</summary>
internal sealed class FakeSessionManager : ISessionManager
{
    public const string ActiveToken = "active-session-token-for-mfa-tests";
    public const string PendingToken = "pending-session-token-for-mfa-tests";

    private static readonly Guid UserId = Guid.NewGuid();

    private static readonly IReadOnlyDictionary<string, ValidateSession> Sessions =
        new Dictionary<string, ValidateSession>(StringComparer.Ordinal)
        {
            [ActiveToken] = new(Guid.NewGuid(), UserId, AuthLevel.Active),
            [PendingToken] = new(Guid.NewGuid(), UserId, AuthLevel.MfaPending),
        };

    public Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default) =>
        Task.FromResult(Sessions.GetValueOrDefault(token));

    public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default) =>
        Task.FromResult(0);

    public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default) =>
        Task.FromResult(false);

    public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SessionInfo>>([]);
}

/// <summary>
/// Records every audit write. For <c>auth.mfa.throttled</c> it answers by <see cref="Mode"/>; failures are results,
/// as the writer contract reports them, and <see cref="Mode.Pending"/> ignores the cancellation token.
/// </summary>
public sealed class MfaThrottleAuditWriter : ITrustedAuditWriter
{
    public enum Mode
    {
        Record,
        Unavailable,
        Rejected,
        Pending
    }

    private readonly Mode _mode;

    internal MfaThrottleAuditWriter(Mode mode) => _mode = mode;

    internal ConcurrentQueue<(AuditEventDraft Draft, AuditContext Context)> Writes { get; } = new();
    internal TaskCompletionSource<AuditWriteResult> Pending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal CancellationToken Token { get; private set; }

    public async ValueTask<AuditWriteResult> WriteAsync(AuditEventDraft draft, AuditContext context,
        CancellationToken cancellationToken = default)
    {
        Writes.Enqueue((draft, context));
        if (draft.EventType != AuditEventTypes.AuthMfaThrottled)
            return AuditWriteResult.Recorded(Guid.NewGuid());

        Token = cancellationToken;
        var result = _mode switch
        {
            Mode.Unavailable => AuditWriteResult.Unavailable(),
            Mode.Rejected => AuditWriteResult.Rejected(AuditRejectionCode.InvalidContext),
            Mode.Pending => await Pending.Task,
            _ => AuditWriteResult.Recorded(Guid.NewGuid())
        };
        Finished.TrySetResult();
        return result;
    }
}
