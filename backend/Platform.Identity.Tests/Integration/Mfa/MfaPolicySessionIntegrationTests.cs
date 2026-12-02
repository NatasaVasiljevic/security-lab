using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Platform.Audit.Application;
using Platform.Api.Contracts.Identity;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;
using Platform.Audit.Infrastructure.Persistence;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Options.Mfa;
using Platform.Identity.Services.Audit;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Mfa;

[TestFixture]
[NonParallelizable]
[Category("IDN-06")]
[Category("US-32")]
public sealed class MfaPolicySessionIntegrationTests : MfaIntegrationTestBase
{
    private const string MeUrl = "/api/auth/me";
    private string auditRuntimeConnection = null!;

    [OneTimeSetUp]
    public async Task EnsureAuditSchema()
    {
        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(TestDatabaseFixture.ConnectionString);
        auditRuntimeConnection = await AuditTestData.CreateRestrictedRuntimeAsync();
    }

    [Test]
    public async Task ValidateAsync_PrivilegedRoleAddedWithoutMfa_RevokesAndAuditsThenRequiresEnrollment()
    {
        // Arrange
        var email = $"us32-promoted-{Guid.NewGuid():N}@platform.com";
        var user = await UserTestData.AddAsync(Factory, email, Password);
        var session = await SessionTestData.CreateAsync(Factory, user.Id);
        await UserTestData.SetStatusAndRoleAsync(Factory, user.Id, AccountStatus.Active, AccountRole.Teacher);
        using var auditedHost = CreateAuditedHost();
        using var client = auditedHost.CreateClient();

        // Act
        using var request = new HttpRequestMessage(HttpMethod.Get, MeUrl);
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={session.RawToken}");
        using var rejected = await client.SendAsync(request);
        var correlationId = rejected.Headers.GetValues("X-Correlation-ID").Single();
        var auditRows = await AuditTestData.GetByCorrelationAsync(Factory, correlationId);
        var accountAuditRows = await AuditTestData.RowsAsync(user.Id, AuditEventTypes.AuthSessionRevoked);
        var storedSession = await SessionTestData.GetAsync(Factory, session.Session.Id);
        Assert.That(
            auditRows.Any(row => row.EventType == AuditEventTypes.AuthSessionRevoked),
            Is.True,
            $"HTTP {(int)rejected.StatusCode}; revoked at {storedSession?.RevokedAt}; correlation {correlationId}; " +
            $"account audit rows: " +
            string.Join(Environment.NewLine, accountAuditRows.Select(row => row.Raw)));
        var revokedEvent = auditRows.Single(row => row.EventType == AuditEventTypes.AuthSessionRevoked);
        var login = await LoginAsync(email);
        var loginBody = await login.Content.ReadFromJsonAsync<LoginResponse>();
        var newSession = await SessionTestData.FindByTokenAsync(Factory, SessionTokenFrom(login));
        var details = JsonSerializer.Deserialize<Dictionary<string, string>>(revokedEvent.DetailsJson);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(rejected.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(revokedEvent.Outcome, Is.EqualTo(AuditOutcome.Success));
            Assert.That(revokedEvent.ActorKind, Is.EqualTo(AuditActorKind.Service));
            Assert.That(revokedEvent.ActorId, Is.EqualTo(IdentityAuditPrincipal.ServiceActorId));
            Assert.That(revokedEvent.ResourceType, Is.EqualTo(AuditResourceTypes.Account));
            Assert.That(revokedEvent.ResourceId, Is.EqualTo(user.Id.ToString()));
            Assert.That(details, Is.EquivalentTo(
                new Dictionary<string, string> { ["revocationCause"] = "mfa_policy" }));
            Assert.That(revokedEvent.DetailsJson, Does.Not.Contain(session.RawToken));
            Assert.That(revokedEvent.DetailsJson, Does.Not.Contain(session.Session.Id.ToString()));
            Assert.That(revokedEvent.DetailsJson, Does.Not.Contain(session.Session.SessionHandle.ToString()));
            Assert.That(storedSession!.RevokedAt, Is.Not.Null);
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(loginBody, Is.EqualTo(new LoginResponse(user.Id, true, true)));
            Assert.That(newSession!.AuthLevel, Is.EqualTo(AuthLevel.MfaPending));
        });
    }

    private WebApplicationFactory<Program> CreateAuditedHost() =>
        Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<AuditDbContext>();
            services.RemoveAll<DbContextOptions<AuditDbContext>>();
            services.AddDbContext<AuditDbContext>(options => options.UseNpgsql(auditRuntimeConnection,
                postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "audit")));
            services.RemoveAll<ITrustedAuditWriter>();
            services.AddScoped<ITrustedAuditWriter>(provider => provider.GetRequiredService<AuditWriter>());
        }));

    [Test]
    public async Task ValidateAsync_PrivilegedRoleWithMfaEnabled_KeepsActiveSession()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, $"us32-mfa-{Guid.NewGuid():N}@platform.com", Password);
        await MfaTestData.AddEnabledAsync(Factory, user.Id, "JBSWY3DPEHPK3PXP");
        var session = await SessionTestData.CreateAsync(Factory, user.Id);
        await UserTestData.SetStatusAndRoleAsync(Factory, user.Id, AccountStatus.Active, AccountRole.Administrator);

        // Act
        using var response = await GetWithSessionAsync(MeUrl, session.RawToken);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await SessionTestData.GetAsync(Factory, session.Session.Id))!.RevokedAt, Is.Null);
    }

    [Test]
    public async Task ValidateAsync_NonPrivilegedRoleWithoutMfa_KeepsActiveSession()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, $"us32-student-{Guid.NewGuid():N}@platform.com", Password);
        var session = await SessionTestData.CreateAsync(Factory, user.Id);

        // Act
        using var response = await GetWithSessionAsync(MeUrl, session.RawToken);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await SessionTestData.GetAsync(Factory, session.Session.Id))!.RevokedAt, Is.Null);
    }

    [Test]
    public async Task ValidateAsync_PrivilegedMfaPendingSession_KeepsSessionPending()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, $"us32-pending-{Guid.NewGuid():N}@platform.com", Password);
        var session = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.MfaPending);
        await UserTestData.SetStatusAndRoleAsync(Factory, user.Id, AccountStatus.Active, AccountRole.Teacher);

        // Act
        using var response = await GetWithSessionAsync(MeUrl, session.RawToken);
        var savedSession = await SessionTestData.GetAsync(Factory, session.Session.Id);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(savedSession!.AuthLevel, Is.EqualTo(AuthLevel.MfaPending));
        Assert.That(savedSession.RevokedAt, Is.Null);
    }

    [Test]
    public void ApiHost_ProductionWithoutRoleList_DoesNotStart()
    {
        // Arrange
        const string mfaRolesVariable = "Identity__Mfa__RequiredForRoles";
        var original = Environment.GetEnvironmentVariable(mfaRolesVariable);
        Environment.SetEnvironmentVariable(mfaRolesVariable, null);
        try
        {
            using var host = Factory.WithWebHostBuilder(builder => builder.UseEnvironment(Environments.Production));

            // Act
            var error = Assert.Catch(() => host.CreateClient());

            // Assert
            Assert.That(error, Is.Not.Null);
            Assert.That(error!.ToString(), Does.Contain($"{MfaPolicyOptions.Section}:RequiredForRoles"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(mfaRolesVariable, original);
        }
    }

    [Test]
    public void ApiHost_ProductionWithExplicitlyEmptyRoleList_Starts()
    {
        // Arrange
        using var host = Factory.WithWebHostBuilder(builder => builder
            .UseEnvironment(Environments.Production)
            .UseSetting($"{MfaPolicyOptions.Section}:RequiredForRoles", "")
            // The shared MFA fixture overrides this option after binding; this test verifies configuration binding.
            .ConfigureTestServices(services =>
                services.RemoveAll<IPostConfigureOptions<MfaPolicyOptions>>()));

        // Act
        using var client = host.CreateClient();
        var roles = host.Services.GetRequiredService<IOptions<MfaPolicyOptions>>().Value.RequiredForRoles;

        // Assert
        Assert.That(roles, Is.Empty);
    }
}
