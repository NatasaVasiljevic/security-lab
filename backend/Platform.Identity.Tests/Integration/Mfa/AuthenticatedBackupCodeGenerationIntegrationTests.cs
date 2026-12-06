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
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Models.Mfa;
using Platform.Identity.Persistence;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Mfa;

[TestFixture]
[NonParallelizable]
[Category("IDN-09")]
public sealed class AuthenticatedBackupCodeGenerationIntegrationTests
    : IntegrationTestBase
{
    private const string Password =
        "BackupGeneration123!";

    private const string WrongPassword =
        "WrongPassword456!";

    private const string Secret =
        "JBSWY3DPEHPK3PXP";

    private const string PreviousCode =
        "01234567-89ABCDEF-01234567-89ABCDEF";

    [TestCase(true)]
    [TestCase(false)]
    public async Task GenerateAsync_ValidCredentials_ShouldPersistNewCodesAndAudit(
        bool seedExisting)
    {
        // Arrange
        GenerationData data =
            await CreateDataAsync(
                seedExisting: seedExisting);

        IAuthenticatedBackupCodeGenerationService service =
            GetService<IAuthenticatedBackupCodeGenerationService>();

        // Act
        BackupCodeGenerationResult result =
            await service.GenerateAsync(
                data.RawToken,
                Password,
                Guid.NewGuid().ToString("D"));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(BackupCodeGenerationOutcome.Generated));

        Assert.That(result.IsSuccessful, Is.True);
        Assert.That(result.Codes, Has.Count.EqualTo(10));

        Assert.That(result.Session, Is.Not.Null);

        if (result.Session is not { } rotated)
        {
            Assert.Fail("Expected a rotated active session.");
            return;
        }

        Assert.That(
            rotated.Token,
            Is.Not.EqualTo(data.RawToken));

        Session? previousSession =
            await SessionTestData.FindByTokenAsync(
                Factory,
                data.RawToken);

        Assert.That(previousSession, Is.Null);

        Session? currentSession =
            await SessionTestData.FindByTokenAsync(
                Factory,
                rotated.Token);

        Assert.That(currentSession, Is.Not.Null);

        Assert.That(
            currentSession?.UserId,
            Is.EqualTo(data.UserId));

        Assert.That(
            currentSession?.AuthLevel,
            Is.EqualTo(AuthLevel.Active));

        Assert.That(
            currentSession?.ExpiresAt,
            Is.EqualTo(rotated.ExpiresAt));

        Assert.That(
            await AuditTestData.RowsAsync(
                data.UserId,
                "session.rotated"),
            Has.Count.EqualTo(1));

        Assert.That(
            result.ToString(),
            Does.Not.Contain(rotated.Token));

        Assert.That(
            result.Codes.Distinct(StringComparer.Ordinal).Count(),
            Is.EqualTo(10));

        IBackupCodeGenerator generator =
            GetService<IBackupCodeGenerator>();

        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        foreach (string code in result.Codes)
        {
            Assert.That(
                generator.TryComputeHash(code, out string hash),
                Is.True);

            BackupCodeLookupResult record =
                await store.FindAsync(
                    data.UserId,
                    hash);

            Assert.That(record.Exists, Is.True);
            Assert.That(record.IsUsed, Is.False);
            Assert.That(record.IsRevoked, Is.False);
        }

        if (seedExisting)
        {
            BackupCodeLookupResult previous =
                await store.FindAsync(
                    data.UserId,
                    data.PreviousHash);

            Assert.That(previous.Exists, Is.True);
            Assert.That(previous.IsRevoked, Is.True);
            Assert.That(previous.IsUsed, Is.False);

            Assert.That(
                previous.RevokedAt,
                Is.Not.EqualTo(default(DateTimeOffset)));
        }

        Assert.That(
            await CountAvailableCodesAsync(data.UserId),
            Is.EqualTo(10));

        Assert.That(
            await AuditTestData.RowsAsync(
                data.UserId,
                AuditEventTypes.AuthMfaBackupCodesGenerated),
            Has.Count.EqualTo(1));

        Assert.That(
            await AuditTestData.RowsAsync(
                data.UserId,
                AuditEventTypes.AuthMfaBackupCodesRevoked),
            Has.Count.EqualTo(seedExisting ? 1 : 0));

        foreach (string code in result.Codes)
        {
            Assert.That(
                result.ToString(),
                Does.Not.Contain(code));
        }
    }

    [TestCase(AuthLevel.Active, true, WrongPassword)]
    [TestCase(AuthLevel.Active, true, "")]
    [TestCase(AuthLevel.MfaPending, true, Password)]
    [TestCase(AuthLevel.Active, false, Password)]
    public async Task GenerateAsync_InvalidAuthorization_ShouldPreservePreviousCodes(
        AuthLevel level,
        bool enableMfa,
        string password)
    {
        // Arrange
        GenerationData data =
            await CreateDataAsync(
                level,
                enableMfa);

        IAuthenticatedBackupCodeGenerationService service =
            GetService<IAuthenticatedBackupCodeGenerationService>();

        // Act
        BackupCodeGenerationResult result =
            await service.GenerateAsync(
                data.RawToken,
                password,
                Guid.NewGuid().ToString("D"));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(BackupCodeGenerationOutcome.Rejected));

        Assert.That(result.IsSuccessful, Is.False);
        Assert.That(result.Codes, Is.Empty);

        await AssertPreviousCodesPreservedAsync(data);
    }

    [Test]
    public async Task GenerateAsync_LockedMfa_ShouldPreservePreviousCodes()
    {
        // Arrange
        GenerationData data =
            await CreateDataAsync();

        await MfaTestData.LockAsync(
            Factory,
            data.UserId,
            10,
            TimeSpan.FromMinutes(10));

        IAuthenticatedBackupCodeGenerationService service =
            GetService<IAuthenticatedBackupCodeGenerationService>();

        // Act
        BackupCodeGenerationResult result =
            await service.GenerateAsync(
                data.RawToken,
                Password,
                Guid.NewGuid().ToString("D"));

        // Assert
        Assert.That(result.IsSuccessful, Is.False);
        Assert.That(result.Codes, Is.Empty);

        await AssertPreviousCodesPreservedAsync(data);
    }

    [Test]
    public async Task GenerateForVerifiedSessionAsync_RevokedSession_ShouldRejectGeneration()
    {
        // Arrange
        GenerationData data =
            await CreateDataAsync();

        ISessionStore sessionStore =
            GetService<ISessionStore>();

        Session? session =
            await sessionStore.FindByTokenAsync(
                data.RawToken,
                CancellationToken.None);

        ICredentialVerifier verifier =
            GetService<ICredentialVerifier>();

        CredentialResult verified =
            await verifier.VerifyAsync(
                data.Email,
                Password);

        Assert.That(verified.IsValid, Is.True);

        if (session is not { } active ||
            verified.CredentialStamp is not { } stamp)
        {
            Assert.Fail("Expected verified credentials and an active session.");
            return;
        }

        Session? revoked =
            await GetService<ISessionStore>()
                .RevokeByTokenAsync(
                    data.RawToken,
                    CancellationToken.None);

        Assert.That(revoked, Is.Not.Null);

        IBackupCodeGenerationService service =
            GetService<IBackupCodeGenerationService>();

        // Act
        BackupCodeGenerationResult result =
            await service.GenerateForVerifiedSessionAsync(
                data.RawToken,
                active,
                stamp,
                Guid.NewGuid().ToString("D"));

        // Assert
        Assert.That(result.IsSuccessful, Is.False);
        Assert.That(result.Codes, Is.Empty);

        await AssertPreviousCodesPreservedAsync(data);
    }

    [Test]
    public async Task GenerateForVerifiedSessionAsync_ChangedPasswordHash_ShouldRejectStaleCredentials()
    {
        // Arrange
        GenerationData data =
            await CreateDataAsync();

        ISessionStore sessionStore =
            GetService<ISessionStore>();

        Session? session =
            await sessionStore.FindByTokenAsync(
                data.RawToken,
                CancellationToken.None);

        ICredentialVerifier verifier =
            GetService<ICredentialVerifier>();

        CredentialResult verified =
            await verifier.VerifyAsync(
                data.Email,
                Password);

        Assert.That(verified.IsValid, Is.True);

        if (session is not { } active ||
            verified.CredentialStamp is not { } stamp)
        {
            Assert.Fail("Expected verified credentials and an active session.");
            return;
        }

        UserAccount anotherAccount =
            await UserTestData.AddAsync(
                Factory,
                "backup-password-change@example.com",
                WrongPassword);

        PlatformIdentityDbContext db =
            GetService<PlatformIdentityDbContext>();

        UserAccount replacement =
            await db.Accounts
                .AsNoTracking()
                .SingleAsync(account =>
                    account.Id == anotherAccount.Id);

        if (replacement.PasswordHash is not { } newHash)
        {
            Assert.Fail("Expected a valid replacement password hash.");
            return;
        }

        UserAccount account =
            await db.Accounts
                .SingleAsync(entry =>
                    entry.Id == data.UserId);

        account.SetPasswordHash(newHash);

        await db.SaveChangesAsync();

        Assert.That(
            stamp.Matches(data.UserId, newHash),
            Is.False);

        IBackupCodeGenerationService service =
            GetService<IBackupCodeGenerationService>();

        // Act
        BackupCodeGenerationResult result =
            await service.GenerateForVerifiedSessionAsync(
                data.RawToken,
                active,
                stamp,
                Guid.NewGuid().ToString("D"));

        // Assert
        Assert.That(result.IsSuccessful, Is.False);
        Assert.That(result.Codes, Is.Empty);

        await AssertPreviousCodesPreservedAsync(data);
    }

    [TestCase(AuditEventTypes.AuthMfaBackupCodesRevoked)]
    [TestCase(AuditEventTypes.AuthMfaBackupCodesGenerated)]
    [TestCase("session.rotated")]
    public async Task GenerateAsync_UnavailableAudit_ShouldRollbackReplacement(
        string failingEvent)
    {
        // Arrange
        GenerationData data =
            await CreateDataAsync();

        Mock<ITransactionalAuditWriter> audit =
            new(MockBehavior.Strict);

        audit.Setup(writer => writer.WriteAsync(
                It.Is<AuditEventDraft>(draft =>
                    draft.EventType == failingEvent),
                It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                AuditWriteResult.Unavailable());

        audit.Setup(writer => writer.WriteAsync(
                It.Is<AuditEventDraft>(draft =>
                    draft.EventType != failingEvent),
                It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                AuditWriteResult.Recorded(Guid.NewGuid()));

        using WebApplicationFactory<Program> host =
            HostWithTransactionalAudit(audit.Object);

        await using AsyncServiceScope scope =
            host.Services.CreateAsyncScope();

        IAuthenticatedBackupCodeGenerationService service =
            scope.ServiceProvider.GetRequiredService<
                IAuthenticatedBackupCodeGenerationService>();

        // Act
        BackupCodeGenerationResult result =
            await service.GenerateAsync(
                data.RawToken,
                Password,
                Guid.NewGuid().ToString("D"));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(BackupCodeGenerationOutcome.Unavailable));

        Assert.That(result.IsSuccessful, Is.False);
        Assert.That(result.Codes, Is.Empty);

        await AssertPreviousCodesPreservedAsync(data);

        Assert.That(result.Session, Is.Null);

        Session? previousSession =
            await SessionTestData.FindByTokenAsync(
                Factory,
                data.RawToken);

        Assert.That(previousSession, Is.Not.Null);
        Assert.That(previousSession?.RevokedAt, Is.Null);

        audit.Verify(writer => writer.WriteAsync(
                It.Is<AuditEventDraft>(draft =>
                    draft.EventType == failingEvent),
                It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        int expectedCalls = failingEvent switch
        {
            AuditEventTypes.AuthMfaBackupCodesRevoked => 1,
            AuditEventTypes.AuthMfaBackupCodesGenerated => 2,
            _ => 3
        };

        audit.Verify(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(),
                It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(),
                It.IsAny<CancellationToken>()),
            Times.Exactly(expectedCalls));
    }

    [Test]
    public async Task GenerateForVerifiedSessionAsync_ForeignCredentialStamp_ShouldRejectGeneration()
    {
        // Arrange
        GenerationData data = await CreateDataAsync();

        UserAccount otherAccount =
            await UserTestData.AddAsync(
                Factory,
                "backup-other-account@example.com",
                Password);

        Session? session =
            await GetService<ISessionStore>()
                .FindByTokenAsync(
                    data.RawToken,
                    CancellationToken.None);

        CredentialResult verified =
            await GetService<ICredentialVerifier>()
                .VerifyAsync(
                    otherAccount.Email,
                    Password);

        Assert.That(verified.IsValid, Is.True);

        if (session is not { } active ||
            verified.CredentialStamp is not { } stamp)
        {
            Assert.Fail("Expected verified credentials and session.");
            return;
        }

        IBackupCodeGenerationService service =
            GetService<IBackupCodeGenerationService>();

        // Act
        BackupCodeGenerationResult result =
            await service.GenerateForVerifiedSessionAsync(
                data.RawToken,
                active,
                stamp,
                Guid.NewGuid().ToString("D"));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(BackupCodeGenerationOutcome.Rejected));

        Assert.That(result.Codes, Is.Empty);

        await AssertPreviousCodesPreservedAsync(data);

        Assert.That(
            await CountAvailableCodesAsync(otherAccount.Id),
            Is.Zero);
    }

    [Test]
    public async Task GenerateAsync_CancelledBeforeCommit_ShouldPreservePreviousCodes()
    {
        // Arrange
        GenerationData data = await CreateDataAsync();

        using CancellationTokenSource cancellation = new();

        Mock<ITransactionalAuditWriter> audit =
            new(MockBehavior.Strict);

        audit.Setup(writer => writer.WriteAsync(
                It.Is<AuditEventDraft>(draft =>
                    draft.EventType ==
                    AuditEventTypes.AuthMfaBackupCodesRevoked),
                It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                AuditWriteResult.Recorded(Guid.NewGuid()));

        audit.Setup(writer => writer.WriteAsync(
                It.Is<AuditEventDraft>(draft =>
                    draft.EventType ==
                    AuditEventTypes.AuthMfaBackupCodesGenerated),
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

        IAuthenticatedBackupCodeGenerationService service =
            scope.ServiceProvider.GetRequiredService<
                IAuthenticatedBackupCodeGenerationService>();

        // Act
        bool cancelled = false;

        try
        {
            await service.GenerateAsync(
                data.RawToken,
                Password,
                Guid.NewGuid().ToString("D"),
                cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        // Assert
        Assert.That(cancelled, Is.True);

        await AssertPreviousCodesPreservedAsync(data);

        audit.Verify(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(),
                It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(),
                It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    private static async Task<GenerationData> CreateDataAsync(
        AuthLevel level = AuthLevel.Active,
        bool enableMfa = true,
        bool seedExisting = true)
    {
        UserAccount account =
            await UserTestData.AddAsync(
                Factory,
                "backup-generation@example.com",
                Password);

        if (enableMfa)
        {
            await MfaTestData.AddEnabledAsync(
                Factory,
                account.Id,
                Secret,
                12345);
        }

        IBackupCodeGenerator generator =
            GetService<IBackupCodeGenerator>();

        Assert.That(
            generator.TryComputeHash(
                PreviousCode,
                out string hash),
            Is.True);

        if (seedExisting)
        {
            IBackupCodeStore store =
                GetService<IBackupCodeStore>();

            bool saved =
                await store.TrySaveAsync(
                    account.Id,
                    hash,
                    DateTimeOffset.UtcNow.AddMinutes(-1));

            Assert.That(saved, Is.True);
        }

        (string rawToken, Session _) =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id,
                level);

        return new GenerationData(
            account.Id,
            account.Email,
            rawToken,
            hash);
    }

    private static async Task<int> CountAvailableCodesAsync(
        Guid userId)
    {
        PlatformIdentityDbContext db =
            GetService<PlatformIdentityDbContext>();

        return await db.Set<BackupCodeStorageEntry>()
            .AsNoTracking()
            .CountAsync(entry =>
                entry.UserId == userId &&
                !entry.IsUsed &&
                !entry.IsRevoked);
    }

    private static async Task AssertPreviousCodesPreservedAsync(
        GenerationData data)
    {
        IBackupCodeStore store =
            GetService<IBackupCodeStore>();

        BackupCodeLookupResult previous =
            await store.FindAsync(
                data.UserId,
                data.PreviousHash);

        Assert.That(previous.Exists, Is.True);
        Assert.That(previous.IsUsed, Is.False);
        Assert.That(previous.IsRevoked, Is.False);

        Assert.That(
            previous.RevokedAt,
            Is.EqualTo(default(DateTimeOffset)));

        Assert.That(
            await CountAvailableCodesAsync(data.UserId),
            Is.EqualTo(1));

        Assert.That(
            await AuditTestData.RowsAsync(
                data.UserId,
                AuditEventTypes.AuthMfaBackupCodesGenerated),
            Is.Empty);

        Assert.That(
            await AuditTestData.RowsAsync(
                data.UserId,
                AuditEventTypes.AuthMfaBackupCodesRevoked),
            Is.Empty);
    }

    private sealed record GenerationData(
        Guid UserId,
        string Email,
        string RawToken,
        string PreviousHash)
    {
        public override string ToString() =>
            nameof(GenerationData);
    }
}
