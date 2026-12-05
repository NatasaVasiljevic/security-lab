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
    // locked. The one exception is a correct password while the account locks during the hash: it also runs
    // TryClearFailuresAsync, which returns false. That needs the correct password, so it reveals nothing about
    // existence; PasswordAndCredentialTests.Verifier_RefusesACorrectPassword_WhenTheAccountLockedDuringTheCheck
    // covers it.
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
}
