using Moq;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Options.Login;
using Platform.Identity.Services.Credentials;

namespace Platform.Identity.Tests.Services.Credentials;

[TestFixture]
[Category("IDN-05")]
public sealed class CredentialVerifierTests
{
    private const string Email = "  Student@Example.COM ";
    private const string NormalizedEmail = "student@example.com";
    private const string Password = "correct horse battery staple";
    private const string StoredHash = "stored-password-hash";

    private static readonly IdentityLockoutOptions Lockout = new();
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
    // What the verifier passes as the new lockout end. The clock is fixed, so both GetUtcNow calls return Now.
    private static readonly DateTimeOffset NewLockoutEnd = Now + TimeSpan.FromMinutes(Lockout.LockoutMinutes);

    // Every login that fails before a correct password is accepted, whatever the reason, costs one hash check and
    // the same store calls, so the response time does not reveal whether the e-mail exists, has a password or is
    // locked. There are two exceptions, both with a correct password: the account locks during the hash, or the
    // password hash changes during the hash (#524). Both also run TryClearFailuresAsync, which returns false. Both
    // need the correct password, so they reveal nothing about existence.
    // PasswordAndCredentialTests.Verifier_RefusesACorrectPassword_WhenTheAccountLockedDuringTheCheck covers the
    // first, VerifyAsync_HashChangedDuringCheck_ShouldReturnInvalid_AndRunLockCheck below covers the second.
    // Arguments: stored record, whether the attempt is charged, what the hasher answers, what
    // LockIfLimitReachedAsync answers (like EfCredentialStore: the stored lockout end), whether the result is a lockout.
    private static IEnumerable<TestCaseData> FailurePaths()
    {
        yield return new TestCaseData(null, false, false, null, false)
            .SetArgDisplayNames("UnknownEmail");
        yield return new TestCaseData(Account(passwordHash: null), true, false, null, false)
            .SetArgDisplayNames("AccountWithoutHash");
        yield return new TestCaseData(Account(StoredHash), true, false, null, false)
            .SetArgDisplayNames("WrongPassword");
        yield return new TestCaseData(Account(StoredHash), true, false, NewLockoutEnd, true)
            .SetArgDisplayNames("WrongPasswordReachesTheLimit");
        // The correct password is still refused.
        var lockedUntil = Now.AddMinutes(5);
        yield return new TestCaseData(Account(StoredHash, lockedUntil), false, true, lockedUntil, true)
            .SetArgDisplayNames("LockedAccount");
        // The attempt was not charged, and an administrator unlock committed before the account was read: refused.
        yield return new TestCaseData(Account(StoredHash), false, true, null, true)
            .SetArgDisplayNames("AttemptNotCharged");
    }

    [TestCaseSource(nameof(FailurePaths))]
    public async Task VerifyAsync_FailurePath_ShouldCheckOneHash_AndRunTheSameStatements(
        CredentialRecord? record,
        bool charged,
        bool passwordMatches,
        DateTimeOffset? storedLockoutEnd,
        bool expectedLockedOut)
    {
        // Arrange
        var verifier = CreateVerifier(record, charged, passwordMatches, storedLockoutEnd, out var store, out var hasher);
        var expectedHash = record?.PasswordHash;
        var expectedResult = expectedLockedOut
            ? CredentialResult.LockedOut(record!.AccountId)
            : CredentialResult.Invalid;

        // Act
        var result = await verifier.VerifyAsync(Email, Password);

        // Assert
        Assert.That(result, Is.EqualTo(expectedResult));

        hasher.Verify(h => h.Verify(Password, expectedHash), Times.Once());
        hasher.VerifyNoOtherCalls();

        store.Verify(s => s.FindByEmailAsync(NormalizedEmail, It.IsAny<CancellationToken>()), Times.Once());
        store.Verify(s => s.ReserveAttemptAsync(
            NormalizedEmail, Lockout.MaxFailedAccessAttempts, Now, NewLockoutEnd,
            It.IsAny<CancellationToken>()), Times.Once());
        store.Verify(s => s.LockIfLimitReachedAsync(
            NormalizedEmail, Lockout.MaxFailedAccessAttempts, Now, NewLockoutEnd,
            It.IsAny<CancellationToken>()), Times.Once());
        store.Verify(s => s.TryClearFailuresAsync(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Never());
        store.VerifyNoOtherCalls();
    }

    [Test]
    public async Task VerifyAsync_CorrectPassword_ShouldClearFailuresWithTheVerifiedHash()
    {
        // Arrange
        CredentialRecord record = Account(StoredHash);
        CredentialVerifier verifier = CreateVerifier(
            record, charged: true, passwordMatches: true, storedLockoutEnd: null,
            out Mock<ICredentialStore> store, out Mock<IPasswordHasher> hasher);
        SetupClearFailures(store, record.AccountId, cleared: true);

        // Act
        CredentialResult result = await verifier.VerifyAsync(Email, Password);

        // Assert
        Assert.That(result.IsValid, Is.True);
        Assert.That(result.AccountId, Is.EqualTo(record.AccountId));

        hasher.Verify(h => h.Verify(Password, StoredHash), Times.Once());
        hasher.VerifyNoOtherCalls();

        store.Verify(s => s.FindByEmailAsync(NormalizedEmail, It.IsAny<CancellationToken>()), Times.Once());
        store.Verify(s => s.ReserveAttemptAsync(
            NormalizedEmail, Lockout.MaxFailedAccessAttempts, Now, NewLockoutEnd,
            It.IsAny<CancellationToken>()), Times.Once());
        store.Verify(s => s.TryClearFailuresAsync(
            record.AccountId, StoredHash, Now, It.IsAny<CancellationToken>()), Times.Once());
        store.Verify(s => s.LockIfLimitReachedAsync(
            It.IsAny<string>(), It.IsAny<int>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(),
            It.IsAny<CancellationToken>()), Times.Never());
        store.VerifyNoOtherCalls();
    }

    // #524: a password change or reset committed during the hash, so the store no longer has the verified hash and
    // refuses the clear. The attempt stays charged and runs the lockout check like any other failure.
    [Test]
    public async Task VerifyAsync_HashChangedDuringCheck_ShouldReturnInvalid_AndRunLockCheck()
    {
        // Arrange
        CredentialRecord record = Account(StoredHash);
        CredentialVerifier verifier = CreateVerifier(
            record, charged: true, passwordMatches: true, storedLockoutEnd: null,
            out Mock<ICredentialStore> store, out Mock<IPasswordHasher> hasher);
        SetupClearFailures(store, record.AccountId, cleared: false);

        // Act
        CredentialResult result = await verifier.VerifyAsync(Email, Password);

        // Assert
        Assert.That(result, Is.EqualTo(CredentialResult.Invalid));

        hasher.Verify(h => h.Verify(Password, StoredHash), Times.Once());
        hasher.VerifyNoOtherCalls();

        store.Verify(s => s.FindByEmailAsync(NormalizedEmail, It.IsAny<CancellationToken>()), Times.Once());
        store.Verify(s => s.ReserveAttemptAsync(
            NormalizedEmail, Lockout.MaxFailedAccessAttempts, Now, NewLockoutEnd,
            It.IsAny<CancellationToken>()), Times.Once());
        store.Verify(s => s.TryClearFailuresAsync(
            record.AccountId, StoredHash, Now, It.IsAny<CancellationToken>()), Times.Once());
        store.Verify(s => s.LockIfLimitReachedAsync(
            NormalizedEmail, Lockout.MaxFailedAccessAttempts, Now, NewLockoutEnd,
            It.IsAny<CancellationToken>()), Times.Once());
        store.VerifyNoOtherCalls();
    }

    private static CredentialRecord Account(string? passwordHash, DateTimeOffset? lockoutEnd = null) =>
        new(Guid.NewGuid(), AccountStatus.Active, passwordHash, AccountRole.Student, LockoutEnd: lockoutEnd);

    // The store answers only for the normalized e-mail; the exact arguments are checked in the test. The hasher is
    // strict: Hash or a Verify with other arguments fails.
    private static CredentialVerifier CreateVerifier(
        CredentialRecord? record,
        bool charged,
        bool passwordMatches,
        DateTimeOffset? storedLockoutEnd,
        out Mock<ICredentialStore> store,
        out Mock<IPasswordHasher> hasher)
    {
        store = new Mock<ICredentialStore>(MockBehavior.Strict);
        store.Setup(s => s.FindByEmailAsync(NormalizedEmail, It.IsAny<CancellationToken>()))
            .ReturnsAsync(record);
        store.Setup(s => s.ReserveAttemptAsync(
                NormalizedEmail, It.IsAny<int>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(charged);
        store.Setup(s => s.LockIfLimitReachedAsync(
                NormalizedEmail, It.IsAny<int>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(storedLockoutEnd);

        var storedHash = record?.PasswordHash;
        hasher = new Mock<IPasswordHasher>(MockBehavior.Strict);
        hasher.Setup(h => h.Verify(Password, storedHash)).Returns(passwordMatches);

        var clock = new Mock<TimeProvider>();
        clock.Setup(t => t.GetUtcNow()).Returns(Now);

        return new CredentialVerifier(
            store.Object,
            hasher.Object,
            Microsoft.Extensions.Options.Options.Create(new IdentityLockoutOptions()),
            clock.Object);
    }

    // The store answers the clear only for this account and the stored hash; the exact arguments are checked in the
    // test.
    private static void SetupClearFailures(Mock<ICredentialStore> store, Guid accountId, bool cleared) =>
        store.Setup(s => s.TryClearFailuresAsync(
                accountId, StoredHash, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(cleared);
}
