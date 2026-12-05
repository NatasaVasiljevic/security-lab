using System.Data.Common;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Npgsql;
using Platform.Audit.Application;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Persistence;
using Platform.Identity.Tests.Helpers;
using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;

// IDN-11 TIM 09
namespace Platform.Identity.Tests.Integration.Persistence.Sessions;

/// <summary>
/// IDN-11 / IDN-18 (#485): <see cref="ISensitiveChangeSessionRotation"/> from the host's DI, with the real
/// IdentitySessionRotationStore and the real transactional audit writer, inside a transaction the test opens on the
/// request's PlatformIdentityDbContext as a caller (Team 1's MfaService) does. The token replacement and its
/// session.rotated row become visible only when the caller commits and disappear when it rolls back; every refusal
/// returns null. A rotation outside a caller's transaction still uses its own transaction and the trusted writer.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("IDN-11")]
public sealed class SensitiveChangeSessionRotationIntegrationTests : IntegrationTestBase
{
    private const string Password = "synthetic-password-2026";
    private const string UserA = "user-a@example.com";
    private const string UserB = "user-b@example.com";
    private const string CorrelationId = "corr-idn11-in-transaction";

    [OneTimeSetUp]
    public async Task MigrateAuditSchema() =>
        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(TestDatabaseFixture.ConnectionString);

    [Test]
    public async Task RotateInTransaction_CallerCommits_ShouldRejectOldToken_AndAcceptNewToken()
    {
        // Arrange
        var (userId, oldToken) = await SeedSessionAsync(UserA);

        // Act
        var rotated = await RotateInCallerTransactionAsync(Factory, oldToken, userId, commit: true);

        // Assert
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(rotated, Is.Not.Null);
            Assert.That(await IsAcceptedBySessionCheckAsync(oldToken), Is.False);
            // Not null: checked above.
            Assert.That(await IsAcceptedBySessionCheckAsync(rotated!.Token), Is.True);
        });
    }

    [Test]
    public async Task RotateInTransaction_CallerCommits_ShouldKeepTheAbsoluteExpiry()
    {
        // Arrange
        var (userId, oldToken) = await SeedSessionAsync(UserA);
        var before = (await SessionTestData.GetForUserAsync(Factory, userId)).Single();

        // Act
        var rotated = await RotateInCallerTransactionAsync(Factory, oldToken, userId, commit: true);

        // Assert
        var after = (await SessionTestData.GetForUserAsync(Factory, userId)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(rotated?.ExpiresAt, Is.EqualTo(before.ExpiresAt));
            Assert.That(after.ExpiresAt, Is.EqualTo(before.ExpiresAt));
            Assert.That(after.SessionHandle, Is.EqualTo(before.SessionHandle));
        });
    }

    [Test]
    public async Task RotateInTransaction_CallerCommits_ShouldWriteOneSessionRotatedRow_WithReauthTrigger()
    {
        // Arrange
        var (userId, oldToken) = await SeedSessionAsync(UserA);

        // Act
        var rotated = await RotateInCallerTransactionAsync(Factory, oldToken, userId, commit: true);

        // Assert
        var row = (await RotationRowsAsync(userId)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.Outcome, Is.EqualTo("Success"));
            Assert.That(row.ActorId, Is.EqualTo(userId));
            Assert.That(row.CorrelationId, Is.EqualTo(CorrelationId));
            Assert.That(row.Raw, Does.Contain("\"reauth_for_sensitive_change\""));
            Assert.That(row.Raw, Does.Not.Contain(oldToken));
            // Not null: the rotation succeeded, see the tests above.
            Assert.That(row.Raw, Does.Not.Contain(rotated!.Token));
        });
    }

    [Test]
    public async Task RotateInTransaction_CallerRollsBack_ShouldKeepOldToken_AndRejectNewToken_AndWriteNoRow()
    {
        // Arrange
        var (userId, oldToken) = await SeedSessionAsync(UserA);

        // Act
        var rotated = await RotateInCallerTransactionAsync(Factory, oldToken, userId, commit: false);

        // Assert
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(rotated, Is.Not.Null);
            Assert.That(await IsAcceptedBySessionCheckAsync(oldToken), Is.True);
            // Not null: checked above.
            Assert.That(await IsAcceptedBySessionCheckAsync(rotated!.Token), Is.False);
            Assert.That(await RotationRowsAsync(userId), Is.Empty);
        });
    }

    [Test]
    public async Task RotateInTransaction_MfaPendingSession_ShouldReturnNull_AndKeepTheSessionPending()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, UserA, Password);
        var (pendingToken, _) = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.MfaPending);

        // Act
        var rotated = await RotateInCallerTransactionAsync(Factory, pendingToken, user.Id, commit: false);

        // Assert
        var session = (await SessionTestData.GetForUserAsync(Factory, user.Id)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(rotated, Is.Null);
            Assert.That(session.AuthLevel, Is.EqualTo(AuthLevel.MfaPending));
            Assert.That(session.RevokedAt, Is.Null);
        });
    }

    [Test]
    public async Task RotateInTransaction_SessionOfAnotherUser_ShouldReturnNull_AndKeepThatSession()
    {
        // Arrange
        var (_, tokenOfA) = await SeedSessionAsync(UserA);
        var userB = await UserTestData.AddAsync(Factory, UserB, Password);

        // Act
        var rotated = await RotateInCallerTransactionAsync(Factory, tokenOfA, userB.Id, commit: false);

        // Assert
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(rotated, Is.Null);
            Assert.That(await IsAcceptedBySessionCheckAsync(tokenOfA), Is.True);
        });
    }

    [Test]
    public async Task RotateInTransaction_TransactionOfAnotherConnection_ShouldReturnNull_AndKeepTheSession()
    {
        // Arrange
        var (userId, oldToken) = await SeedSessionAsync(UserA);
        await using var foreignConnection = new NpgsqlConnection(TestDatabaseFixture.ConnectionString);
        await foreignConnection.OpenAsync();
        await using var foreignTransaction = await foreignConnection.BeginTransactionAsync();
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        await using var contextTransaction = await db.Database.BeginTransactionAsync();
        var rotation = scope.ServiceProvider.GetRequiredService<ISensitiveChangeSessionRotation>();

        // Act
        var rotated = await rotation.RotateInTransactionAsync(
            oldToken, userId, CorrelationId, foreignTransaction, CancellationToken.None);
        await contextTransaction.RollbackAsync();
        await foreignTransaction.RollbackAsync();

        // Assert
        var session = (await SessionTestData.GetForUserAsync(Factory, userId)).Single();
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(rotated, Is.Null);
            Assert.That(await IsAcceptedBySessionCheckAsync(oldToken), Is.True);
            Assert.That(session.RevokedAt, Is.Null);
        });
    }

    [Test]
    public async Task RotateInTransaction_AuditUnavailable_ShouldReturnNull_AndAfterRollbackKeepOldToken()
    {
        // Arrange
        var (userId, oldToken) = await SeedSessionAsync(UserA);
        var audit = new Mock<ITransactionalAuditWriter>(MockBehavior.Strict);
        audit
            .Setup(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(), It.IsAny<DbTransaction>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(AuditWriteResult.Unavailable());
        using var host = HostWithTransactionalAudit(audit.Object);

        // Act
        var rotated = await RotateInCallerTransactionAsync(host, oldToken, userId, commit: false);

        // Assert
        var session = (await SessionTestData.GetForUserAsync(Factory, userId)).Single();
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(rotated, Is.Null);
            Assert.That(await IsAcceptedBySessionCheckAsync(oldToken), Is.True);
            Assert.That(session.RevokedAt, Is.Null);
        });
    }

    // #485 review: a PostgreSQL error of the transactional audit write aborts the caller's transaction. The port
    // must still return null, not raise "current transaction is aborted" from a cleanup in that transaction.
    [Test]
    public async Task RotateInTransaction_AuditWriteAbortsTheTransaction_ShouldReturnNull_AndAfterRollbackKeepOldToken()
    {
        // Arrange
        var (userId, oldToken) = await SeedSessionAsync(UserA);
        var audit = new Mock<ITransactionalAuditWriter>(MockBehavior.Strict);
        audit
            .Setup(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(), It.IsAny<DbTransaction>(),
                It.IsAny<CancellationToken>()))
            .Returns((AuditEventDraft _, AuditContext _, DbTransaction transaction, CancellationToken ct) =>
                AbortTransactionAndReportUnavailableAsync(transaction, ct));
        using var host = HostWithTransactionalAudit(audit.Object);

        // Act
        var rotated = await RotateInCallerTransactionAsync(host, oldToken, userId, commit: false);

        // Assert
        var session = (await SessionTestData.GetForUserAsync(Factory, userId)).Single();
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(rotated, Is.Null);
            Assert.That(await IsAcceptedBySessionCheckAsync(oldToken), Is.True);
            Assert.That(session.RevokedAt, Is.Null);
        });
        audit.Verify(writer => writer.WriteAsync(
            It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(), It.IsAny<DbTransaction>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task RotateSession_AfterACommittedRotationInTheSameScope_ShouldUseItsOwnTransaction_AndTrustedWriter()
    {
        // Arrange
        var (userId, oldToken) = await SeedSessionAsync(UserA);
        using var host = HostWithRealTrustedAudit();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        RotatedSession? first;
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            first = await scope.ServiceProvider.GetRequiredService<ISensitiveChangeSessionRotation>()
                .RotateInTransactionAsync(
                    oldToken, userId, CorrelationId, transaction.GetDbTransaction(), CancellationToken.None);
            await transaction.CommitAsync();
        }

        // Act
        // Not null when the first rotation succeeded; the assertion below checks it.
        var second = await scope.ServiceProvider.GetRequiredService<IRotateSessionUseCase>().RotateAsync(
            new RotateSessionRequest(
                first?.Token, userId.ToString("D"), RotationTrigger.ReauthenticatedForSensitiveChange,
                SessionPrivilegeLevel.Authenticated, CorrelationId));

        // Assert
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(first, Is.Not.Null);
            Assert.That(second.Succeeded, Is.True);
            Assert.That(await IsAcceptedBySessionCheckAsync(second.NewToken!), Is.True);
            Assert.That(await RotationRowsAsync(userId), Has.Count.EqualTo(2));
        });
    }

    // What the Audit module does on a database error inside the caller's transaction: the statement fails, PostgreSQL
    // marks the transaction as aborted, and the writer reports the record as not stored.
    private static async ValueTask<AuditWriteResult> AbortTransactionAndReportUnavailableAsync(
        DbTransaction transaction, CancellationToken ct)
    {
        await using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 / 0";
        try
        {
            await command.ExecuteNonQueryAsync(ct);
        }
        catch (PostgresException)
        {
            // Expected: division by zero, the transaction is now aborted.
        }

        return AuditWriteResult.Unavailable();
    }

    private async Task<(Guid UserId, string RawToken)> SeedSessionAsync(string email)
    {
        var user = await UserTestData.AddAsync(Factory, email, Password);
        var (rawToken, _) = await SessionTestData.CreateAsync(Factory, user.Id);
        return (user.Id, rawToken);
    }

    // As Team 1's MfaService: one request scope, a transaction on its PlatformIdentityDbContext, the port called
    // inside it, then a commit or a rollback by the caller.
    private static async Task<RotatedSession?> RotateInCallerTransactionAsync(
        WebApplicationFactory<Program> host, string rawToken, Guid userId, bool commit)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var rotation = scope.ServiceProvider.GetRequiredService<ISensitiveChangeSessionRotation>();

        var rotated = await rotation.RotateInTransactionAsync(
            rawToken, userId, CorrelationId, transaction.GetDbTransaction(), CancellationToken.None);

        if (commit && rotated is not null)
        {
            await transaction.CommitAsync();
        }
        else
        {
            await transaction.RollbackAsync();
        }

        return rotated;
    }

    // The shared factory replaces ITrustedAuditWriter with a writer that stores nothing; the last test counts the
    // rows of both writers, so the real one is restored (ConnectionStrings:Audit is the test database).
    private static WebApplicationFactory<Program> HostWithRealTrustedAudit() =>
        Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ITrustedAuditWriter>();
            services.AddScoped<ITrustedAuditWriter>(provider => provider.GetRequiredService<AuditWriter>());
        }));

    private static async Task<bool> IsAcceptedBySessionCheckAsync(string rawToken) =>
        await GetService<ISessionManager>().ValidateAsync(rawToken) is not null;

    private static Task<List<AuditTestData.Row>> RotationRowsAsync(Guid userId) =>
        AuditTestData.RowsAsync(userId, AuditEventTypes.SessionRotated);
}
