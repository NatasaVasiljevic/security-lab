using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Platform.Identity.Persistence;
using Platform.Identity.Tests.Helpers;
using Platform.Identity.Testing;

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
    private static bool _insideTest;

    [OneTimeSetUp]
    public void BaseClassSetup()
    {
        Factory = new CustomWebApplicationFactory<Program>();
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
        _insideTest = true;
    }

    [TearDown]
    public async Task BaseTearDown()
    {
        _insideTest = false;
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
    /// A service from the running app, resolved in a scope that lives until the end of the current test. Call it
    /// from a test or from [SetUp] / [TearDown], never from [OneTimeSetUp]: a scoped service kept for the whole
    /// class would be disposed after the first test.
    /// </summary>
    protected static TService GetService<TService>() where TService : notnull
    {
        if (!_insideTest)
            throw new InvalidOperationException(
                "GetService works only inside a test, [SetUp] or [TearDown]. In [OneTimeSetUp] open your own scope " +
                "with 'await using var scope = Factory.Services.CreateAsyncScope();'.");

        var scope = Factory.Services.CreateAsyncScope();
        lock (TestScopesLock)
            TestScopes.Add(scope);
        return scope.ServiceProvider.GetRequiredService<TService>();
    }

    /// <summary>
    /// A variant of <see cref="Factory"/> whose requests come from <paramref name="clientAddress"/>. TestServer
    /// leaves <c>Connection.RemoteIpAddress</c> empty, so a startup filter sets it before the app's pipeline runs.
    /// </summary>
    protected static WebApplicationFactory<Program> HostWithClientAddress(IPAddress clientAddress) =>
        Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IStartupFilter>(new ClientAddressStartupFilter(clientAddress))));
    #endregion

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