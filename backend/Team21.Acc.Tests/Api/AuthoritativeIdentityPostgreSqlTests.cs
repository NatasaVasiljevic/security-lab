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
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Persistence;
using Platform.Identity.Services.Sessions;
using Platform.Membership.Domain;
using Team21.Acc.Tests.Support;
using Platform.Membership.Infrastructure.Persistence;
using Team21.Acc.Core.Courses;
using Team21.Acc.Infrastructure.Common;
using Team21.Acc.Infrastructure.Courses.Data;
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
        Assert.That(target.Host == "127.0.0.1" && !string.IsNullOrEmpty(target.Database), Is.True,
            "The Identity test requires a named loopback PostgreSQL database.");

        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Identity", connectionString);
            builder.UseSetting("ConnectionStrings:Membership", connectionString);
            builder.UseSetting($"ConnectionStrings:{TeamDbContextRegistration.ConnectionStringName}", connectionString);
            builder.ConfigureLogging(logging => logging.ClearProviders());
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false
        });
        var id = Guid.NewGuid();
        await using var seedScope = factory.Services.CreateAsyncScope();
        var services = seedScope.ServiceProvider;
        var db = services.GetRequiredService<PlatformIdentityDbContext>();
        var courses = services.GetRequiredService<CoursesDbContext>();
        var membershipFactory = services.GetRequiredService<IDbContextFactory<MembershipDbContext>>();
        await using var memberships = await membershipFactory.CreateDbContextAsync();
        foreach (var context in new DbContext[] { db, courses, memberships })
        {
            Assert.That(context.Database.GetConnectionString() == connectionString, Is.True,
                "All fixture schemas must use the explicitly supplied disposable Identity database.");
            await context.Database.MigrateAsync();
        }

        var account = new UserAccount(id, $"{id:N}@example.invalid");
        var course = CourseFixture.Create(Guid.NewGuid().ToString("N"), "Identity status fixture", null, id);
        var membership = MembershipTestData.Enroll(course.Id, id, MemberRole.Student, id, DateTimeOffset.UtcNow);
        var coursePath = $"/api/courses/{course.Id}";

        try
        {
            db.Accounts.Add(account);
            await db.SaveChangesAsync();
            courses.Courses.Add(course);
            await courses.SaveChangesAsync();
            memberships.CourseMembers.Add(membership);
            await memberships.SaveChangesAsync();

            var sessions = services.GetRequiredService<ISessionCreator>();
            var session = (await sessions.CreateAsync(id, AuthLevel.Active)).Session;
            Assert.That(session is not null, Is.True, "The real Identity store must issue an active session.");
            var reader = services.GetRequiredService<Team21AccountStatusReader>();
            Assert.That(services.GetServices<Team21AccountStatusReader>(), Has.Exactly(1).Items);
            Assert.That(services.GetRequiredService<Team21AccountStatusReader>(), Is.SameAs(reader));
            Assert.That(await reader.GetStatusAsync(id), Is.EqualTo(Team21AccountStatus.Active));
            Assert.That(await reader.GetStatusAsync(Guid.NewGuid()), Is.EqualTo(Team21AccountStatus.Inactive));

            using var before = await SendAsync(client, HttpMethod.Get, coursePath, session!.Token);
            Assert.That(before.StatusCode, Is.EqualTo(HttpStatusCode.OK),
                "This session and membership must allow access before the account status changes.");
            var visibleCourse = await before.Content.ReadFromJsonAsync<CourseDto>();
            Assert.That(visibleCourse?.Id, Is.EqualTo(course.Id));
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
            Assert.That(await memberships.CourseMembers.AnyAsync(member =>
                member.Id == membership.Id && member.Status == MemberStatus.Active), Is.True,
                "The membership must remain active so the rejection proves the account-status check.");
            using var after = await SendAsync(client, HttpMethod.Get, coursePath, session.Token);
            Assert.That(after.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        }
        finally
        {
            await memberships.CourseMembers.Where(member => member.Id == membership.Id).ExecuteDeleteAsync();
            await courses.Courses.Where(item => item.Id == course.Id).ExecuteDeleteAsync();
            await db.Accounts.Where(item => item.Id == account.Id).ExecuteDeleteAsync();
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string path, string token)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={token}");
        return await client.SendAsync(request);
    }
}
