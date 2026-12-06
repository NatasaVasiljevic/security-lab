using System.Data.Common;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NUnit.Framework;
using Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Mfa;
using Platform.Identity.Interfaces;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Models.Mfa;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Persistence;
using Platform.Identity.Tests.Helpers;
using Microsoft.Extensions.Options;
using Platform.Identity.Options.Mfa;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Audit.Application;
using Platform.Audit.Composition;

namespace Platform.Identity.Tests.Integration.Mfa;

[TestFixture]
[NonParallelizable]
[Category("IDN-09")]
public sealed class BackupCodeMfaVerificationIntegrationTests
    : IntegrationTestBase
{
    private const string Password =
        "BackupVerification123!";

    private const string Secret =
        "JBSWY3DPEHPK3PXP";

    private const string BackupCode =
        "01234567-89ABCDEF-01234567-89ABCDEF";

    private const string WrongBackupCode =
        "11111111-11111111-11111111-11111111";

    private const long LastTotpStep = 12345;

    [Test]
    public async Task VerifyAsync_ValidBackupCode_ShouldConsumeCodeAndRotateSession()
    {
        // Arrange
        VerificationData data =
            await CreateVerificationDataAsync();

        IBackupCodeMfaVerificationService service =
            GetService<IBackupCodeMfaVerificationService>();

        string correlationId =
            Guid.NewGuid().ToString("D");

        // Act
        (MfaOutcome outcome, IssuedSession? issued) =
            await service.VerifyAsync(
                data.RawToken,
                BackupCode,
                correlationId,
                CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.Success));

        if (issued is not { } active)
        {
            Assert.Fail("Expected a new active session.");
            return;
        }

        Assert.That(
            active.Token,
            Is.Not.EqualTo(data.RawToken));

        Session? previous =
            await SessionTestData.GetAsync(
                Factory,
                data.SessionId);

        Assert.That(previous, Is.Not.Null);
        Assert.That(previous?.RevokedAt, Is.Not.Null);

        Session? replacement =
            await SessionTestData.FindByTokenAsync(
                Factory,
                active.Token);

        Assert.That(replacement, Is.Not.Null);
        Assert.That(replacement?.UserId, Is.EqualTo(data.UserId));
        Assert.That(replacement?.AuthLevel, Is.EqualTo(AuthLevel.Active));
        Assert.That(replacement?.RevokedAt, Is.Null);

        await AssertCodeStateAsync(data, true);
        await AssertTotpStateAsync(data.UserId, 0);

        Assert.That(
            await AuditTestData.RowsAsync(
                data.UserId,
                "auth.mfa.verified"),
            Has.Count.EqualTo(1));
        Assert.That(
            await AuditTestData.RowsAsync(
                data.UserId,
                AuditEventTypes.AuthMfaBackupCodeRedeemed),
            Has.Count.EqualTo(1));

        Assert.That(
            await AuditTestData.RowsAsync(
                data.UserId,
                AuditEventTypes.AuthMfaBackupCodeRejected),
            Is.Empty);
    }

    [Test]
    public async Task VerifyAsync_UsedBackupCode_ShouldRejectReplay()
    {
        // Arrange
        VerificationData data =
            await CreateVerificationDataAsync();

        IBackupCodeMfaVerificationService firstService =
            GetService<IBackupCodeMfaVerificationService>();

        (MfaOutcome firstOutcome, IssuedSession? firstSession) =
            await firstService.VerifyAsync(
                data.RawToken,
                BackupCode,
                Guid.NewGuid().ToString("D"),
                CancellationToken.None);

        Assert.That(firstOutcome, Is.EqualTo(MfaOutcome.Success));
        Assert.That(firstSession, Is.Not.Null);

        (string secondToken, Session secondSession) =
            await SessionTestData.CreateAsync(
                Factory,
                data.UserId,
                AuthLevel.MfaPending);

        using WebApplicationFactory<Program> host =
            HostWithRealTrustedAudit();

        await using AsyncServiceScope scope =
            host.Services.CreateAsyncScope();

        IBackupCodeMfaVerificationService secondService =
            scope.ServiceProvider
                .GetRequiredService<IBackupCodeMfaVerificationService>();

        // Act
        (MfaOutcome outcome, IssuedSession? issued) =
            await secondService.VerifyAsync(
                secondToken,
                BackupCode,
                Guid.NewGuid().ToString("D"),
                CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.InvalidCode));
        Assert.That(issued, Is.Null);

        await AssertPendingSessionAsync(secondSession.Id);
        await AssertCodeStateAsync(data, true);
        await AssertTotpStateAsync(data.UserId, 1);

        Assert.That(
            await AuditTestData.RowsAsync(
                data.UserId,
                AuditEventTypes.AuthMfaBackupCodeRedeemed),
            Has.Count.EqualTo(1));

        Assert.That(
            await AuditTestData.RowsAsync(
                data.UserId,
                AuditEventTypes.AuthMfaBackupCodeRejected),
            Has.Count.EqualTo(1));
    }

    [Test]
    public async Task VerifyAsync_ActiveSession_ShouldRejectBackupCode()
    {
        // Arrange
        VerificationData data =
            await CreateVerificationDataAsync(
                AuthLevel.Active);

        IBackupCodeMfaVerificationService service =
            GetService<IBackupCodeMfaVerificationService>();

        // Act
        (MfaOutcome outcome, IssuedSession? issued) =
            await service.VerifyAsync(
                data.RawToken,
                BackupCode,
                Guid.NewGuid().ToString("D"),
                CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.Unauthorized));
        Assert.That(issued, Is.Null);

        await AssertCodeStateAsync(data, false);
        await AssertTotpStateAsync(data.UserId, 0);
    }

    [Test]
    public async Task VerifyAsync_DisabledMfa_ShouldRejectBackupCode()
    {
        // Arrange
        VerificationData data =
            await CreateVerificationDataAsync(
                enableMfa: false);

        IBackupCodeMfaVerificationService service =
            GetService<IBackupCodeMfaVerificationService>();

        // Act
        (MfaOutcome outcome, IssuedSession? issued) =
            await service.VerifyAsync(
                data.RawToken,
                BackupCode,
                Guid.NewGuid().ToString("D"),
                CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.Unauthorized));
        Assert.That(issued, Is.Null);

        await AssertCodeStateAsync(data, false);
        await AssertPendingSessionAsync(data.SessionId);
    }

    [Test]
    public async Task VerifyAsync_LockedMfa_ShouldRejectValidBackupCode()
    {
        // Arrange
        VerificationData data =
            await CreateVerificationDataAsync();

        await MfaTestData.LockAsync(
            Factory,
            data.UserId,
            10,
            TimeSpan.FromMinutes(10));

        IBackupCodeMfaVerificationService service =
            GetService<IBackupCodeMfaVerificationService>();

        // Act
        (MfaOutcome outcome, IssuedSession? issued) =
            await service.VerifyAsync(
                data.RawToken,
                BackupCode,
                Guid.NewGuid().ToString("D"),
                CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.InvalidCode));
        Assert.That(issued, Is.Null);

        Session? session =
            await SessionTestData.GetAsync(
                Factory,
                data.SessionId);

        Assert.That(session, Is.Not.Null);
        Assert.That(session?.RevokedAt, Is.Not.Null);

        await AssertCodeStateAsync(data, false);
        await AssertTotpStateAsync(data.UserId, 10);
    }

    [Test]
    public async Task VerifyAsync_InvalidBackupAndTotpCodes_ShouldShareFailedAttempts()
    {
        // Arrange
        VerificationData data =
            await CreateVerificationDataAsync();

        IMfaService totpService =
            GetService<IMfaService>();

        using WebApplicationFactory<Program> host =
            HostWithRealTrustedAudit();

        await using AsyncServiceScope scope =
            host.Services.CreateAsyncScope();

        IBackupCodeMfaVerificationService backupService =
            scope.ServiceProvider
                .GetRequiredService<IBackupCodeMfaVerificationService>();

        // Act
        (MfaOutcome totpOutcome, IssuedSession? totpSession) =
            await totpService.VerifyAsync(
                data.RawToken,
                MfaTestData.WrongCode(Secret),
                Guid.NewGuid().ToString("D"),
                CancellationToken.None);

        (MfaOutcome backupOutcome, IssuedSession? backupSession) =
            await backupService.VerifyAsync(
                data.RawToken,
                WrongBackupCode,
                Guid.NewGuid().ToString("D"),
                CancellationToken.None);

        // Assert
        Assert.That(totpOutcome, Is.EqualTo(MfaOutcome.InvalidCode));
        Assert.That(backupOutcome, Is.EqualTo(MfaOutcome.InvalidCode));

        Assert.That(totpSession, Is.Null);
        Assert.That(backupSession, Is.Null);

        await AssertTotpStateAsync(data.UserId, 2);
        await AssertCodeStateAsync(data, false);

        Assert.That(
            await AuditTestData.RowsAsync(
                data.UserId,
                AuditEventTypes.AuthMfaBackupCodeRejected),
            Has.Count.EqualTo(1));

        Assert.That(
            await AuditTestData.RowsAsync(
                data.UserId,
                AuditEventTypes.AuthMfaBackupCodeRedeemed),
            Is.Empty);
    }

    [TestCase(AuditEventTypes.AuthMfaVerified)]
    [TestCase(AuditEventTypes.AuthMfaBackupCodeRedeemed)]
    public async Task VerifyAsync_UnavailableAudit_ShouldRollbackCodeAndSession(
        string failingEventType)
    {
        // Arrange
        VerificationData data =
            await CreateVerificationDataAsync();

        ITransactionalAuditWriter realWriter =
            new PostgresTransactionalAuditWriter(
                TimeProvider.System);

        Mock<ITransactionalAuditWriter> audit =
            new(MockBehavior.Strict);

        audit.Setup(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(),
                It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                AuditEventDraft draft,
                AuditContext context,
                DbTransaction transaction,
                CancellationToken cancellationToken) =>
                draft.EventType == failingEventType
                    ? ValueTask.FromResult(
                        AuditWriteResult.Unavailable())
                    : realWriter.WriteAsync(
                        draft,
                        context,
                        transaction,
                        cancellationToken));

        using WebApplicationFactory<Program> failing =
            HostWithTransactionalAudit(audit.Object);

        await using AsyncServiceScope scope =
            failing.Services.CreateAsyncScope();

        IBackupCodeMfaVerificationService service =
            scope.ServiceProvider
                .GetRequiredService<IBackupCodeMfaVerificationService>();

        // Act
        (MfaOutcome outcome, IssuedSession? issued) =
            await service.VerifyAsync(
                data.RawToken,
                BackupCode,
                Guid.NewGuid().ToString("D"),
                CancellationToken.None);

        // Assert
        Assert.That(outcome, Is.EqualTo(MfaOutcome.Unavailable));
        Assert.That(issued, Is.Null);

        await AssertCodeStateAsync(data, false);
        await AssertPendingSessionAsync(data.SessionId);
        await AssertTotpStateAsync(data.UserId, 0);

        PlatformIdentityDbContext db =
            GetService<PlatformIdentityDbContext>();

        int activeSessions =
            await db.Sessions
                .AsNoTracking()
                .CountAsync(session =>
                    session.UserId == data.UserId &&
                    session.AuthLevel == AuthLevel.Active);

        Assert.That(activeSessions, Is.Zero);

        Assert.That(
            await AuditTestData.RowsAsync(
                data.UserId,
                "auth.mfa.verified"),
            Is.Empty);

        Assert.That(
            await AuditTestData.RowsAsync(
                data.UserId,
                AuditEventTypes.AuthMfaBackupCodeRedeemed),
            Is.Empty);

        audit.Verify(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(),
                It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(),
                It.IsAny<CancellationToken>()),
            Times.Exactly(
                failingEventType == AuditEventTypes.AuthMfaVerified
                    ? 1
                    : 2));

        IBackupCodeMfaVerificationService retryService =
            GetService<IBackupCodeMfaVerificationService>();

        (MfaOutcome retryOutcome, IssuedSession? retrySession) =
            await retryService.VerifyAsync(
                data.RawToken,
                BackupCode,
                Guid.NewGuid().ToString("D"),
                CancellationToken.None);

        Assert.That(retryOutcome, Is.EqualTo(MfaOutcome.Success));
        Assert.That(retrySession, Is.Not.Null);

        await AssertCodeStateAsync(data, true);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task VerifyAsync_ConcurrentRequests_ShouldIssueExactlyOneActiveSession(
        bool useSameSession)
    {
        // Arrange
        VerificationData data =
            await CreateVerificationDataAsync();

        string secondToken = data.RawToken;

        if (!useSameSession)
        {
            (string rawToken, Session session) =
                await SessionTestData.CreateAsync(
                    Factory,
                    data.UserId,
                    AuthLevel.MfaPending);

            secondToken = rawToken;
        }

        using CancellationTokenSource timeout =
            new(TimeSpan.FromSeconds(30));

        IBackupCodeMfaVerificationService firstService =
            GetService<IBackupCodeMfaVerificationService>();

        IBackupCodeMfaVerificationService secondService =
            GetService<IBackupCodeMfaVerificationService>();

        // Act
        Task<(MfaOutcome Outcome, IssuedSession? Session)>
            firstRequest = firstService.VerifyAsync(
                data.RawToken,
                BackupCode,
                Guid.NewGuid().ToString("D"),
                timeout.Token);

        Task<(MfaOutcome Outcome, IssuedSession? Session)>
            secondRequest = secondService.VerifyAsync(
                secondToken,
                BackupCode,
                Guid.NewGuid().ToString("D"),
                timeout.Token);

        (MfaOutcome Outcome, IssuedSession? Session)[] results =
            await Task.WhenAll(
                firstRequest,
                secondRequest);

        // Assert
        Assert.That(
            results.Count(result =>
                result.Outcome == MfaOutcome.Success),
            Is.EqualTo(1));

        Assert.That(
            results.Count(result =>
                result.Session is not null),
            Is.EqualTo(1));

        MfaOutcome expectedRefusal =
            useSameSession
                ? MfaOutcome.SessionInvalid
                : MfaOutcome.InvalidCode;

        Assert.That(
            results.Count(result =>
                result.Outcome == expectedRefusal),
            Is.EqualTo(1));

        PlatformIdentityDbContext db =
            GetService<PlatformIdentityDbContext>();

        int activeSessions =
            await db.Sessions
                .AsNoTracking()
                .CountAsync(session =>
                    session.UserId == data.UserId &&
                    session.AuthLevel == AuthLevel.Active,
                    timeout.Token);

        Assert.That(activeSessions, Is.EqualTo(1));

        await AssertCodeStateAsync(data, true);

        await AssertTotpStateAsync(
            data.UserId,
            useSameSession ? 0 : 1);
    }

    [Test]
    public async Task VerifyAsync_FailedAttemptLimit_ShouldLockMfaAndRevokeSession()
    {
        // Arrange
        VerificationData data =
            await CreateVerificationDataAsync();

        MfaLockoutOptions options =
            GetService<IOptions<MfaLockoutOptions>>().Value;

        // Act
        for (int attempt = 0;
             attempt < options.MaxFailedAttempts;
             attempt++)
        {
            IBackupCodeMfaVerificationService service =
                GetService<IBackupCodeMfaVerificationService>();

            (MfaOutcome outcome, IssuedSession? issued) =
                await service.VerifyAsync(
                    data.RawToken,
                    WrongBackupCode,
                    Guid.NewGuid().ToString("D"),
                    CancellationToken.None);

            Assert.That(
                outcome,
                Is.EqualTo(MfaOutcome.InvalidCode));

            Assert.That(issued, Is.Null);
        }

        // Assert
        await AssertTotpStateAsync(
            data.UserId,
            options.MaxFailedAttempts);

        MfaCredentials? credentials =
            await GetAsync<MfaCredentials>(
                data.UserId);

        Assert.That(
            credentials?.MfaLockedUntil,
            Is.GreaterThan(DateTimeOffset.UtcNow));

        Session? revoked =
            await SessionTestData.GetAsync(
                Factory,
                data.SessionId);

        Assert.That(revoked, Is.Not.Null);
        Assert.That(revoked?.RevokedAt, Is.Not.Null);

        (string freshToken, Session freshSession) =
            await SessionTestData.CreateAsync(
                Factory,
                data.UserId,
                AuthLevel.MfaPending);

        IBackupCodeMfaVerificationService freshService =
            GetService<IBackupCodeMfaVerificationService>();

        (MfaOutcome lockedOutcome, IssuedSession? lockedSession) =
            await freshService.VerifyAsync(
                freshToken,
                BackupCode,
                Guid.NewGuid().ToString("D"),
                CancellationToken.None);

        Assert.That(
            lockedOutcome,
            Is.EqualTo(MfaOutcome.InvalidCode));

        Assert.That(lockedSession, Is.Null);

        Session? freshRevoked =
            await SessionTestData.GetAsync(
                Factory,
                freshSession.Id);

        Assert.That(freshRevoked?.RevokedAt, Is.Not.Null);

        await AssertCodeStateAsync(data, false);
    }

    [Test]
    public async Task VerifyAsync_PreviousFailedAttempt_ShouldResetCounterAfterSuccess()
    {
        // Arrange
        VerificationData data =
            await CreateVerificationDataAsync();

        IBackupCodeMfaVerificationService firstService =
            GetService<IBackupCodeMfaVerificationService>();

        (MfaOutcome failedOutcome, IssuedSession? failedSession) =
            await firstService.VerifyAsync(
                data.RawToken,
                WrongBackupCode,
                Guid.NewGuid().ToString("D"),
                CancellationToken.None);

        Assert.That(
            failedOutcome,
            Is.EqualTo(MfaOutcome.InvalidCode));

        Assert.That(failedSession, Is.Null);

        await AssertTotpStateAsync(data.UserId, 1);

        IBackupCodeMfaVerificationService secondService =
            GetService<IBackupCodeMfaVerificationService>();

        // Act
        (MfaOutcome outcome, IssuedSession? issued) =
            await secondService.VerifyAsync(
                data.RawToken,
                BackupCode,
                Guid.NewGuid().ToString("D"),
                CancellationToken.None);

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(MfaOutcome.Success));

        Assert.That(issued, Is.Not.Null);

        await AssertTotpStateAsync(data.UserId, 0);
        await AssertCodeStateAsync(data, true);

        MfaCredentials? credentials =
            await GetAsync<MfaCredentials>(
                data.UserId);

        Assert.That(credentials, Is.Not.Null);
        Assert.That(credentials?.MfaLockedUntil, Is.Null);
    }

    [Test]
    public async Task VerifyAsync_CancelledBeforeCommit_ShouldRollbackCodeAndSession()
    {
        // Arrange
        VerificationData data =
            await CreateVerificationDataAsync();

        using CancellationTokenSource cancellation =
            new();

        Mock<ITransactionalAuditWriter> audit =
            new(MockBehavior.Strict);

        audit.Setup(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(),
                It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(),
                It.IsAny<CancellationToken>()))
            .Callback(() => cancellation.Cancel())
            .ReturnsAsync(
                AuditWriteResult.Recorded(Guid.NewGuid()));

        using WebApplicationFactory<Program> host =
            HostWithTransactionalAudit(audit.Object);

        await using AsyncServiceScope scope =
            host.Services.CreateAsyncScope();

        IBackupCodeMfaVerificationService service =
            scope.ServiceProvider
                .GetRequiredService<IBackupCodeMfaVerificationService>();

        // Act
        bool cancelled = false;

        try
        {
            await service.VerifyAsync(
                data.RawToken,
                BackupCode,
                Guid.NewGuid().ToString("D"),
                cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        Assert.That(cancelled, Is.True);

        // Assert
        Assert.That(
            cancellation.IsCancellationRequested,
            Is.True);

        await AssertCodeStateAsync(data, false);
        await AssertPendingSessionAsync(data.SessionId);
        await AssertTotpStateAsync(data.UserId, 0);

        PlatformIdentityDbContext db =
            GetService<PlatformIdentityDbContext>();

        int activeSessions =
            await db.Sessions
                .AsNoTracking()
                .CountAsync(session =>
                    session.UserId == data.UserId &&
                    session.AuthLevel == AuthLevel.Active);

        Assert.That(activeSessions, Is.Zero);

        Assert.That(
            await AuditTestData.RowsAsync(
                data.UserId,
                "auth.mfa.verified"),
            Is.Empty);

        audit.Verify(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(),
                It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private static WebApplicationFactory<Program> HostWithRealTrustedAudit()
    {
        return Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ITrustedAuditWriter>();

                services.AddScoped<ITrustedAuditWriter>(
                    provider =>
                        provider.GetRequiredService<AuditWriter>());
            }));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task VerifyAsync_AuditRecord_ShouldNotExposeSecrets(
        bool validCode)
    {
        // Arrange
        VerificationData data =
            await CreateVerificationDataAsync();

        using WebApplicationFactory<Program> host =
            HostWithRealTrustedAudit();

        await using AsyncServiceScope scope =
            host.Services.CreateAsyncScope();

        IBackupCodeMfaVerificationService service =
            scope.ServiceProvider
                .GetRequiredService<IBackupCodeMfaVerificationService>();

        IBackupCodeGenerator generator =
            scope.ServiceProvider
                .GetRequiredService<IBackupCodeGenerator>();

        string submittedCode =
            validCode ? BackupCode : WrongBackupCode;

        bool computed = generator.TryComputeHash(
            submittedCode,
            out string codeHash);

        Assert.That(computed, Is.True);

        string correlationId =
            Guid.NewGuid().ToString("D");

        // Act
        var result = await service.VerifyAsync(
            data.RawToken,
            submittedCode,
            correlationId,
            CancellationToken.None);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                validCode
                    ? MfaOutcome.Success
                    : MfaOutcome.InvalidCode));

        string eventType =
            validCode
                ? AuditEventTypes.AuthMfaBackupCodeRedeemed
                : AuditEventTypes.AuthMfaBackupCodeRejected;

        List<AuditTestData.Row> rows =
            await AuditTestData.RowsAsync(
                correlationId,
                eventType);

        Assert.That(rows, Has.Count.EqualTo(1));

        AuditTestData.Row row = rows[0];

        Assert.Multiple(() =>
        {
            Assert.That(
                row.ActorId,
                Is.EqualTo(data.UserId));

            Assert.That(
                row.CorrelationId,
                Is.EqualTo(correlationId));

            Assert.That(
                row.Raw,
                Does.Not.Contain(BackupCode));

            Assert.That(
                row.Raw,
                Does.Not.Contain(WrongBackupCode));

            Assert.That(
                row.Raw,
                Does.Not.Contain(codeHash));

            Assert.That(
                row.Raw,
                Does.Not.Contain(data.CodeHash));

            Assert.That(
                row.Raw,
                Does.Not.Contain(data.RawToken));

            Assert.That(
                row.Raw,
                Does.Not.Contain(Password));

            Assert.That(
                row.Raw,
                Does.Not.Contain(Secret));
        });
    }
    [Test]
    public async Task VerifyAsync_RejectedAuditUnavailable_ShouldPreserveFailedAttempt()
    {
        // Arrange
        VerificationData data =
            await CreateVerificationDataAsync();

        Mock<ITrustedAuditWriter> audit =
            new(MockBehavior.Strict);

        audit.Setup(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(),
                It.IsAny<AuditContext>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                AuditEventDraft draft,
                AuditContext context,
                CancellationToken cancellationToken) =>
                ValueTask.FromResult(
                    draft.EventType ==
                        AuditEventTypes.AuthMfaBackupCodeRejected
                        ? AuditWriteResult.Unavailable()
                        : AuditWriteResult.Recorded(Guid.NewGuid())));

        using WebApplicationFactory<Program> host =
            Factory.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<ITrustedAuditWriter>();

                    services.AddSingleton<ITrustedAuditWriter>(
                        audit.Object);
                }));

        await using AsyncServiceScope scope =
            host.Services.CreateAsyncScope();

        IBackupCodeMfaVerificationService service =
            scope.ServiceProvider
                .GetRequiredService<IBackupCodeMfaVerificationService>();

        string correlationId =
            Guid.NewGuid().ToString("D");

        // Act
        var result = await service.VerifyAsync(
            data.RawToken,
            WrongBackupCode,
            correlationId,
            CancellationToken.None);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(MfaOutcome.InvalidCode));

        Assert.That(result.Session, Is.Null);

        await AssertCodeStateAsync(data, false);
        await AssertPendingSessionAsync(data.SessionId);
        await AssertTotpStateAsync(data.UserId, 1);

        Assert.That(
            await AuditTestData.RowsAsync(
                data.UserId,
                AuditEventTypes.AuthMfaBackupCodeRedeemed),
            Is.Empty);

        audit.Verify(writer => writer.WriteAsync(
                It.Is<AuditEventDraft>(draft =>
                    draft.EventType ==
                        AuditEventTypes.AuthMfaBackupCodeRejected &&
                    draft.Outcome == AuditOutcome.Denied),
                It.Is<AuditContext>(context =>
                    context.CorrelationId == correlationId),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private static async Task<VerificationData>
        CreateVerificationDataAsync(
            AuthLevel level = AuthLevel.MfaPending,
            bool enableMfa = true)
    {
        UserAccount account =
            await UserTestData.AddAsync(
                Factory,
                "backup-verification@example.com",
                Password);

        if (enableMfa)
        {
            await MfaTestData.AddEnabledAsync(
                Factory,
                account.Id,
                Secret,
                LastTotpStep);
        }

        IBackupCodeGenerator generator =
            GetService<IBackupCodeGenerator>();

        bool computed =
            generator.TryComputeHash(
                BackupCode,
                out string hash);

        Assert.That(computed, Is.True);

        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        bool saved =
            await store.TrySaveAsync(
                account.Id,
                hash,
                DateTimeOffset.UtcNow.AddMinutes(-1));

        Assert.That(saved, Is.True);

        (string rawToken, Session session) =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id,
                level);

        return new VerificationData(
            account.Id,
            rawToken,
            session.Id,
            hash);
    }

    private static async Task AssertCodeStateAsync(
        VerificationData data,
        bool used)
    {
        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        BackupCodeLookupResult record =
            await store.FindAsync(
                data.UserId,
                data.CodeHash);

        Assert.That(record.Exists, Is.True);
        Assert.That(record.IsUsed, Is.EqualTo(used));
        Assert.That(record.IsRevoked, Is.False);

        if (used)
        {
            Assert.That(
                record.UsedAt,
                Is.Not.EqualTo(default(DateTimeOffset)));
        }
        else
        {
            Assert.That(
                record.UsedAt,
                Is.EqualTo(default(DateTimeOffset)));
        }
    }

    private static async Task AssertPendingSessionAsync(
        Guid sessionId)
    {
        Session? session =
            await SessionTestData.GetAsync(
                Factory,
                sessionId);

        Assert.That(session, Is.Not.Null);
        Assert.That(session?.AuthLevel, Is.EqualTo(AuthLevel.MfaPending));
        Assert.That(session?.RevokedAt, Is.Null);
    }

    private static async Task AssertTotpStateAsync(
        Guid userId,
        int failedAttempts)
    {
        MfaCredentials? credentials =
            await GetAsync<MfaCredentials>(userId);

        Assert.That(credentials, Is.Not.Null);

        Assert.That(
            credentials?.LastTotpTimeStep,
            Is.EqualTo(LastTotpStep));

        Assert.That(
            credentials?.MfaFailedAttempts,
            Is.EqualTo(failedAttempts));
    }

    private sealed record VerificationData(
        Guid UserId,
        string RawToken,
        Guid SessionId,
        string CodeHash);
}
