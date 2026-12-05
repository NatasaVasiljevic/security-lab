using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Platform.Identity.Persistence;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Tests.Helpers;
using Platform.Identity.Testing;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Platform.Audit.Contracts;

namespace Platform.Identity.Tests.Integration;

[TestFixture]
public abstract class IntegrationTestBase
{
    #region Properties
    protected static CustomWebApplicationFactory<Program> Factory { get; private set; } = null!;
    protected static HttpClient Client { get; private set; } = null!;
    #endregion

    // Scopes opened by GetService during the current test. The base [TearDown] disposes them, so every scoped
    // service (PlatformIdentityDbContext above all) is disposed when its test ends, as it is after a request.
    private static readonly List<AsyncServiceScope> TestScopes = [];
    private static readonly Lock TestScopesLock = new();

    [OneTimeSetUp]
    public void BaseClassSetup()
    {
        Factory = CreateFactory();
        Client = Factory.CreateCsrfClient();
    }

    [OneTimeTearDown]
    public void BaseClassTeardown()
    {
        Client.Dispose();
        Factory.Dispose();
    }

    [SetUp]
    public async Task BaseSetUp()
    {
        // Respawn sam automatski čisti sve tabele, bez obzira ko ih je i kada dodao
        await TestDatabaseFixture.ResetDatabaseAsync();
        // Skida kolac iy header-a pre svakog testa
        Client.DefaultRequestHeaders.Remove("Cookie");
    }

    [TearDown]
    public async Task BaseTearDown()
    {
        AsyncServiceScope[] scopes;
        lock (TestScopesLock)
        {
            scopes = [.. TestScopes];
            TestScopes.Clear();
        }

        foreach (var scope in scopes)
            await scope.DisposeAsync();
    }

    #region Helper methods
    protected virtual CustomWebApplicationFactory<Program> CreateFactory() =>
        new();

    // Insert u bazu
    protected static async Task InsertAsync<TEntity>(TEntity entity) where TEntity : class
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        db.Set<TEntity>().Add(entity);
        await db.SaveChangesAsync();
    }
    // Citanje iz baze
    protected static async Task<TEntity?> GetAsync<TEntity>(Guid id) where TEntity : class
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        var entity = await db.Set<TEntity>().FindAsync(id);
        return entity;
    }
    /// <summary>
    /// A service from the running app, resolved in a scope that the base [TearDown] disposes at the end of the
    /// current test. A singleton (options, TimeProvider, IPasswordHasher) is not disposed with the scope, so it may
    /// be taken in [OneTimeSetUp] and kept for the class. A scoped service (PlatformIdentityDbContext, a store) is
    /// valid only until the end of the test that resolved it.
    /// </summary>
    protected static TService GetService<TService>() where TService : notnull
    {
        var scope = Factory.Services.CreateAsyncScope();
        lock (TestScopesLock)
            TestScopes.Add(scope);
        return scope.ServiceProvider.GetRequiredService<TService>();
    }

    /// <summary>POSTs <paramref name="body"/> as JSON with the session cookie <paramref name="rawToken"/>.</summary>
    protected static async Task<HttpResponseMessage> PostWithSessionAsync(
        string url, string rawToken, object body, HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={rawToken}");
        return await (client ?? Client).SendAsync(request);
    }

    /// <summary>The raw session token from the session cookie that <paramref name="response"/> sets.</summary>
    protected static string SessionTokenFrom(HttpResponseMessage response)
    {
        var cookie = response.Headers.GetValues("Set-Cookie")
            .Single(value => value.StartsWith(SessionCookie.Name + "=", StringComparison.Ordinal))
            .Split(';')[0];
        return cookie[(cookie.IndexOf('=') + 1)..];
    }

    /// <summary>
    /// A variant of <see cref="Factory"/> whose requests come from <paramref name="clientAddress"/>. TestServer
    /// leaves <c>Connection.RemoteIpAddress</c> empty, so a startup filter sets it before the app's pipeline runs.
    /// </summary>
    protected static WebApplicationFactory<Program> HostWithClientAddress(IPAddress clientAddress) =>
        Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IStartupFilter>(new ClientAddressStartupFilter(clientAddress))));

    /// <summary>
    /// A variant of <see cref="Factory"/> whose <see cref="TimeProvider"/> is <paramref name="clock"/>, usually a Moq
    /// mock with <c>Setup(t => t.GetUtcNow())</c>, so a test can move time. <see cref="Factory"/> itself keeps the real clock.
    /// </summary>
    protected static WebApplicationFactory<Program> HostWithClock(TimeProvider clock) =>
        Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton(clock);
        }));

    /// <summary>
    /// A variant of <see cref="Factory"/> whose PlatformIdentityDbContext runs <paramref name="interceptor"/>, for tests
    /// that inject a concurrent change at an exact point of a save. <see cref="Factory"/> itself stays without it.
    /// </summary>
    protected static WebApplicationFactory<Program> HostWithIdentityInterceptor(IInterceptor interceptor) =>
        Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<PlatformIdentityDbContext>>();
            services.AddDbContext<PlatformIdentityDbContext>(options =>
                options.UseNpgsql(TestDatabaseFixture.ConnectionString).AddInterceptors(interceptor));
        }));
    #endregion

    /// <summary>
    /// A variant of <see cref="IntegrationTestBase.Factory"/> whose ITransactionalAuditWriter is <paramref name="audit"/>,
    /// for tests that make the Audit write fail or cancel at an exact point. Factory itself stays unchanged.
    /// </summary>
    protected static WebApplicationFactory<Program> HostWithTransactionalAudit(ITransactionalAuditWriter audit) =>
        Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ITransactionalAuditWriter>();
            services.AddSingleton(audit);
        }));
    private sealed class ClientAddressStartupFilter(IPAddress clientAddress) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = clientAddress;
                return nextMiddleware(context);
            });
            next(app);
        };
    }
}