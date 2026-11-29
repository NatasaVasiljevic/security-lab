using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Platform.Api.Interfaces.Identity;
using Platform.Api.Services.Identity;
using Platform.Identity.Entities;
using Platform.Identity.Persistence;
using IdentityAccountStatus = Platform.Identity.Enums.AccountStatus;
using AuthLevel = Platform.Identity.Enums.AuthLevel;
using Team21AccountStatus = Team21.Acc.Core.Groups.Visibility.AccountStatus;
using Team21AccountStatusReader = Team21.Acc.Core.Groups.Visibility.Interfaces.IAccountStatusReader;

namespace Team21.Acc.Tests.Api;

public class AuthoritativeIdentityPostgreSqlTests
{
    [TestCase(IdentityAccountStatus.Blocked, Team21AccountStatus.Blocked)]
    [TestCase(IdentityAccountStatus.Archived, Team21AccountStatus.Inactive)]
    [Category("PostgreSql")]
    public async Task AccountStatusChanges_AffectReaderAndNextRequestWithExistingSession(
        IdentityAccountStatus updatedStatus, Team21AccountStatus expectedStatus)
    {
        var connectionString = Environment.GetEnvironmentVariable("TEAM21_IDENTITY_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Assert.Ignore("Set TEAM21_IDENTITY_TEST_POSTGRES to a disposable local PostgreSQL test database.");
            return;
        }

        var target = new NpgsqlConnectionStringBuilder(connectionString);
        if (target.Host != "127.0.0.1" || string.IsNullOrEmpty(target.Database))
            throw new InvalidOperationException("The Identity test requires a named loopback PostgreSQL database.");

        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Identity", connectionString);
            builder.ConfigureLogging(logging => logging.ClearProviders());
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false
        });
        var id = Guid.NewGuid();
        var coursePath = $"/api/courses/{Guid.NewGuid()}";
        await using var seedScope = factory.Services.CreateAsyncScope();
        var db = seedScope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        Assert.That(db.Database.GetConnectionString() == connectionString, Is.True,
            "The host must use the explicitly supplied disposable Identity connection.");
        await db.Database.MigrateAsync();

        var account = new UserAccount(id, $"{id:N}@example.invalid");
        db.Accounts.Add(account);
        await db.SaveChangesAsync();
        var sessions = seedScope.ServiceProvider.GetRequiredService<ISessionCreator>();
        var session = await sessions.CreateAsync(id, AuthLevel.Active);
        Assert.That(session is not null, Is.True, "The real Identity store must issue an active session.");
        var reader = seedScope.ServiceProvider.GetRequiredService<Team21AccountStatusReader>();
        Assert.That(seedScope.ServiceProvider.GetServices<Team21AccountStatusReader>(), Has.Exactly(1).Items);
        Assert.That(seedScope.ServiceProvider.GetRequiredService<Team21AccountStatusReader>(), Is.SameAs(reader));
        Assert.That(await reader.GetStatusAsync(id), Is.EqualTo(Team21AccountStatus.Active));
        Assert.That(await reader.GetStatusAsync(Guid.NewGuid()), Is.EqualTo(Team21AccountStatus.Inactive));

        using var before = await SendAsync(client, HttpMethod.Get, coursePath, session!.Token);
        Assert.That(before.StatusCode, Is.EqualTo(HttpStatusCode.NotFound),
            "An active session reaches course authorization, which still refuses access to this course.");
        using var csrf = await SendAsync(client, HttpMethod.Post, "/api/courses", session.Token);
        Assert.That(csrf.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        var csrfBody = await csrf.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        Assert.That(csrfBody?["code"], Is.EqualTo(CsrfToken.InvalidCode));

        account.Status = updatedStatus;
        await db.SaveChangesAsync();

        await using var nextScope = factory.Services.CreateAsyncScope();
        var nextReader = nextScope.ServiceProvider.GetRequiredService<Team21AccountStatusReader>();
        Assert.That(nextReader, Is.Not.SameAs(reader));
        Assert.That(await nextReader.GetStatusAsync(id), Is.EqualTo(expectedStatus));
        using var after = await SendAsync(client, HttpMethod.Get, coursePath, session.Token);
        Assert.That(after.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string path, string token)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={token}");
        return await client.SendAsync(request);
    }
}
