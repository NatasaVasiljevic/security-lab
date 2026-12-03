using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Options.Login;
using Platform.Identity.Persistence;
using Platform.Identity.Testing;
using Platform.Laboratories.Infrastructure.Persistence;

namespace Platform.Laboratories.IntegrationTests;

public sealed partial class RevisionHttpWorkflowTests
{
    private const string LifecyclePassword = "Lifecycle-Strong-Password!2026";
    private const string LifecycleWrongPassword = "Lifecycle-Wrong-Password!2026";

    /// <summary>
    /// REV-05: one revision goes from submission to publication through the HTTP API, using the persisted
    /// revision and Audit stores, and the durable Audit records name the right actors.
    /// </summary>
    [Test, Category("REV-05")]
    public async Task RevisionPublication_AuthorSubmitsAndReviewerApproves_PublishesAndAuditsBothActors()
    {
        // Arrange
        var (revisionId, contentHash) = await CreateDraft();

        // Act
        await Command(authorClient, revisionId, contentHash, "submit", 1,
            "cross-module-submit", HttpStatusCode.OK);
        await Command(reviewerClient, revisionId, contentHash, "approve", 2,
            "cross-module-approve", HttpStatusCode.OK);

        // Assert
        using (var scope = host.Services.CreateScope())
        {
            var revisions = scope.ServiceProvider.GetRequiredService<LaboratoriesDbContext>();
            var published = await revisions.LabRevisions.SingleAsync(value => value.Id == revisionId);
            Assert.That(published.Status.ToString(), Is.EqualTo("Published"));
        }

        var revisionAudit = await AuditEvents(revisionId);
        Assert.That(revisionAudit.Select(value => value.Type), Is.EquivalentTo(new[]
        {
            AuditEventTypes.RevisionSubmitted,
            AuditEventTypes.RevisionApproved
        }));
        Assert.That(revisionAudit.Single(value => value.Type == AuditEventTypes.RevisionSubmitted).Actor,
            Is.EqualTo(author));
        Assert.That(revisionAudit.Single(value => value.Type == AuditEventTypes.RevisionApproved).Actor,
            Is.EqualTo(reviewer));
    }

    /// <summary>
    /// IDN-05: a real login goes through failed attempts to account lockout, administrator unlock and a successful
    /// login, with durable Audit records for every step. The same API host and PostgreSQL database serve Identity
    /// and Audit.
    /// </summary>
    [Test, Category("IDN-05")]
    public async Task LoginLockoutAndAdminUnlock_ThreeFailedLogins_LockThenUnlockAndAuditEveryStep()
    {
        // Arrange: a real password for the reviewer and a session for the administrator account created in Start().
        string reviewerEmail = $"{reviewer:N}@example.test";
        string adminToken;
        int lockoutMinutes;
        using (var scope = host.Services.CreateScope())
        {
            var identity = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
            var reviewerAccount = await identity.Accounts.SingleAsync(value => value.Id == reviewer);
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            reviewerAccount.SetPasswordHash(hasher.Hash(LifecyclePassword));
            adminToken = AddSession(identity, LifecycleAdminId);
            await identity.SaveChangesAsync();
            lockoutMinutes = scope.ServiceProvider.GetRequiredService<IOptions<IdentityLockoutOptions>>()
                .Value.LockoutMinutes;
        }

        // Act & Assert: real HTTP login attempts reach the configured per-account threshold. The same public 401 is
        // returned for the threshold attempt and a subsequent correct password while the account is locked.
        using var loginClient = host.CreateCsrfClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false
        });

        var failedAttempts = new List<StoredLifecycleAuditEvent>();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var response = await loginClient.PostAsJsonAsync("/api/auth/login", new
            {
                email = reviewerEmail,
                password = LifecycleWrongPassword
            });
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized),
                await response.Content.ReadAsStringAsync());
            var correlation = response.Headers.GetValues("X-Correlation-ID").Single();
            failedAttempts.Add((await AuditByCorrelationAsync(correlation)).Single());
        }

        Assert.Multiple(() =>
        {
            Assert.That(failedAttempts.Select(value => value.EventType),
                Is.All.EqualTo(AuditEventTypes.AuthLogin));
            Assert.That(failedAttempts.Select(value => value.Outcome),
                Is.All.EqualTo(AuditOutcome.Failure.ToString()));
            Assert.That(failedAttempts.Select(value => value.ActorKind),
                Is.All.EqualTo(AuditActorKind.Anonymous.ToString()));
            Assert.That(failedAttempts.All(value => value.ActorId is null), Is.True);
            Assert.That(failedAttempts.All(value =>
                !value.Details.Contains(reviewerEmail, StringComparison.Ordinal)), Is.True);
            Assert.That(failedAttempts.All(value =>
                !value.Details.Contains(LifecycleWrongPassword, StringComparison.Ordinal)), Is.True);
            Assert.That(failedAttempts[0].ResourceType, Is.Null);
            Assert.That(failedAttempts[0].ResourceId, Is.Null);
            Assert.That(failedAttempts[1].ResourceType, Is.Null);
            Assert.That(failedAttempts[1].ResourceId, Is.Null);
            Assert.That(ReasonCode(failedAttempts[0]), Is.EqualTo("invalid_credentials"));
            Assert.That(ReasonCode(failedAttempts[1]), Is.EqualTo("invalid_credentials"));
            Assert.That(ReasonCode(failedAttempts[2]), Is.EqualTo("account_locked"));
            Assert.That(failedAttempts[2].ResourceType, Is.EqualTo(AuditResourceTypes.Account));
            Assert.That(failedAttempts[2].ResourceId, Is.EqualTo(reviewer.ToString()));
        });

        using (var scope = host.Services.CreateScope())
        {
            var locked = await scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>()
                .Accounts.SingleAsync(value => value.Id == reviewer);
            Assert.That(locked.LockoutEnd,
                Is.EqualTo(DateTimeOffset.UtcNow.AddMinutes(lockoutMinutes)).Within(TimeSpan.FromMinutes(1)),
                "the account stays locked for the configured lockout duration, not just until some later moment");
            Assert.That(locked.FailedLoginCount, Is.Zero,
                "the lockout transition resets the counter after the threshold is reached");
        }

        using (var lockedLogin = await loginClient.PostAsJsonAsync("/api/auth/login", new
        {
            email = reviewerEmail,
            password = LifecyclePassword
        }))
        {
            Assert.That(lockedLogin.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            var publicBody = await lockedLogin.Content.ReadAsStringAsync();
            Assert.That(publicBody, Does.Contain("invalid_credentials").And.Not.Contain("account_locked"));
            var lockedAudit = (await AuditByCorrelationAsync(
                lockedLogin.Headers.GetValues("X-Correlation-ID").Single())).Single();
            Assert.That(lockedAudit.EventType, Is.EqualTo(AuditEventTypes.AuthLogin));
            Assert.That(lockedAudit.Outcome, Is.EqualTo(AuditOutcome.Failure.ToString()));
            Assert.That(ReasonCode(lockedAudit), Is.EqualTo("account_locked"));
            Assert.That(lockedAudit.ActorKind, Is.EqualTo(AuditActorKind.Anonymous.ToString()));
            Assert.That(lockedAudit.ActorId, Is.Null);
            Assert.That(lockedAudit.ResourceId, Is.EqualTo(reviewer.ToString()));
            Assert.That(lockedAudit.Details, Does.Not.Contain(reviewerEmail).And.Not.Contain(LifecyclePassword));
        }

        // The real account.unlock endpoint clears the same identity.accounts row that login reads.
        using var adminClient = Client(adminToken);
        using (var unlock = await adminClient.PostAsync($"/api/admin/accounts/{reviewer:D}/unlock", content: null))
        {
            Assert.That(unlock.StatusCode, Is.EqualTo(HttpStatusCode.OK),
                await unlock.Content.ReadAsStringAsync());
            var body = await unlock.Content.ReadFromJsonAsync<JsonElement>();
            Assert.That(body.GetProperty("id").GetGuid(), Is.EqualTo(reviewer));
            Assert.That(body.GetProperty("unlocked").GetBoolean(), Is.True);

            var unlockAudit = (await AuditByCorrelationAsync(
                unlock.Headers.GetValues("X-Correlation-ID").Single())).Single();
            using var unlockDetails = JsonDocument.Parse(unlockAudit.Details);
            Assert.Multiple(() =>
            {
                Assert.That(unlockAudit.EventType, Is.EqualTo(AuditEventTypes.AccountUnlocked));
                Assert.That(unlockAudit.Outcome, Is.EqualTo(AuditOutcome.Success.ToString()));
                Assert.That(unlockAudit.ActorKind, Is.EqualTo(AuditActorKind.User.ToString()));
                Assert.That(unlockAudit.ActorId, Is.EqualTo(LifecycleAdminId));
                Assert.That(unlockAudit.ResourceType, Is.EqualTo(AuditResourceTypes.Account));
                Assert.That(unlockAudit.ResourceId, Is.EqualTo(reviewer.ToString()));
                Assert.That(unlockAudit.Details, Does.Not.Contain(reviewerEmail).And.Not.Contain(LifecyclePassword));
                Assert.That(unlockDetails.RootElement.GetProperty("lockoutKind").GetString(),
                    Is.EqualTo("password"));
            });
        }

        using (var scope = host.Services.CreateScope())
        {
            var unlocked = await scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>()
                .Accounts.SingleAsync(value => value.Id == reviewer);
            Assert.That(unlocked.LockoutEnd, Is.Null);
            Assert.That(unlocked.FailedLoginCount, Is.Zero);
            Assert.That(unlocked.Status, Is.EqualTo(AccountStatus.Active));
        }

        // A correct password now succeeds and creates a new durable session; the success is audited as the user.
        using (var login = await loginClient.PostAsJsonAsync("/api/auth/login", new
        {
            email = reviewerEmail,
            password = LifecyclePassword
        }))
        {
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK), await login.Content.ReadAsStringAsync());
            var loginAudit = (await AuditByCorrelationAsync(
                login.Headers.GetValues("X-Correlation-ID").Single())).Single();
            Assert.Multiple(() =>
            {
                Assert.That(loginAudit.EventType, Is.EqualTo(AuditEventTypes.AuthLogin));
                Assert.That(loginAudit.Outcome, Is.EqualTo(AuditOutcome.Success.ToString()));
                Assert.That(loginAudit.ActorKind, Is.EqualTo(AuditActorKind.User.ToString()));
                Assert.That(loginAudit.ActorId, Is.EqualTo(reviewer));
                Assert.That(loginAudit.ResourceType, Is.EqualTo(AuditResourceTypes.Account));
                Assert.That(loginAudit.ResourceId, Is.EqualTo(reviewer.ToString()));
            });
        }

        using (var scope = host.Services.CreateScope())
        {
            var identity = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
            Assert.That(await identity.Sessions.CountAsync(value => value.UserId == reviewer), Is.EqualTo(2),
                "the successful post-unlock login must create one additional session");
        }
    }

    private async Task<List<StoredLifecycleAuditEvent>> AuditByCorrelationAsync(string correlation)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT event_type, actor_kind, actor_id, outcome, resource_type, resource_id,
                   details::text, correlation_id
            FROM audit.audit_events
            WHERE correlation_id = @correlation
            """, connection);
        command.Parameters.AddWithValue("correlation", correlation);
        var records = new List<StoredLifecycleAuditEvent>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            records.Add(new StoredLifecycleAuditEvent(
                reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetGuid(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetString(6),
                reader.GetString(7)));
        }

        return records;
    }

    private static string? ReasonCode(StoredLifecycleAuditEvent record)
    {
        using var details = JsonDocument.Parse(record.Details);
        return details.RootElement.TryGetProperty("reasonCode", out var reason)
            ? reason.GetString()
            : null;
    }

    private sealed record StoredLifecycleAuditEvent(
        string EventType,
        string ActorKind,
        Guid? ActorId,
        string Outcome,
        string? ResourceType,
        string? ResourceId,
        string Details,
        string CorrelationId);
}
