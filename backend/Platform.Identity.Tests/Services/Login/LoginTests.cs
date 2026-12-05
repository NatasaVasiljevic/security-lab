using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Moq;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Identity.Enums.Login;
using Platform.Identity.Services.Login;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Entities;
using Platform.Identity.Services.Credentials;
using Platform.Audit.Contracts;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;

using Platform.Identity.Services.Audit;

namespace Platform.Identity.Tests.Services.Login;

[TestFixture]
[Category("US-04")]
public class LoginTests
{
    private const string Email = "student@example.com";
    private const string Password = "S3cret-pass-for-tests";
    private const string Token = "opaque-session-token-value";

    // Passwords the login flow must handle the same way: ASCII, Cyrillic, mixed scripts, special characters.
    private static readonly string[] Passwords =
    [
        Password,
        "бурек је најјачи искрено",
        "thisIsAnotherPasswordTestWohooo",
        "Pisi kako читаш citaj kako пишеш",
        "p@$$w0rd!\"'<>&%\\"
    ];

    private Mock<ICredentialVerifier> _verifier = null!;
    private Mock<ISessionCreator> _sessions = null!;
    private Mock<ISessionManager> _sessionManager = null!;
    private Mock<IMfaCredentialsStore> _mfaCredentials = null!;
    private Mock<IMfaPolicy> _mfaPolicy = null!;
    private Mock<ITrustedAuditWriter> _audit = null!;
    private List<(AuditEventDraft Draft, AuditContext Context)> _events = null!;
    private LoginService _login = null!;

    [SetUp]
    public void SetUp()
    {
        _verifier = new Mock<ICredentialVerifier>();
        _sessions = new Mock<ISessionCreator>();
        _sessionManager = new Mock<ISessionManager>();
        _mfaCredentials = new Mock<IMfaCredentialsStore>();
        _mfaPolicy = new Mock<IMfaPolicy>();
        _sessionManager.Setup(manager => manager.RevokeSession(
                It.IsAny<Guid>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _audit = new Mock<ITrustedAuditWriter>();
        _events = [];
        _audit.Setup(a => a.WriteAsync(
                It.IsAny<AuditEventDraft>(),
                It.IsAny<AuditContext>(),
                It.IsAny<CancellationToken>()))
            .Callback<AuditEventDraft, AuditContext, CancellationToken>(
                (draft, context, _) => _events.Add((draft, context)))
            .ReturnsAsync(AuditWriteResult.Recorded(Guid.NewGuid()));

        // Same defaults the old fakes had: wrong credentials, and a session store that issues a session.
        GivenCredentials(CredentialResult.Invalid);
        GivenSession(new IssuedSession(Token, Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(8)));

             _login = new LoginService(
            _verifier.Object,
            _sessions.Object,
            _sessionManager.Object,
            _mfaCredentials.Object,
            new IdentityAuditProducer(_audit.Object, Mock.Of<ITransactionalAuditWriter>(), NullLogger<IdentityAuditProducer>.Instance),
            _mfaPolicy.Object);
    }

    private void GivenCredentials(CredentialResult result) =>
        _verifier.Setup(v => v.VerifyAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result.IsValid && result.CredentialStamp is null
                ? result with { CredentialStamp = VerifiedCredentialStamp.From(result.AccountId, "synthetic-password-hash") }
                : result);

    private void GivenSession(IssuedSession? session) =>
        GivenSessionCreation(session is null
            ? SessionCreationResult.Unavailable
            : SessionCreationResult.Issued(session));

    private void GivenSessionCreation(SessionCreationResult result) =>
        _sessions.Setup(s => s.CreateForVerifiedCredentialsAsync(It.IsAny<VerifiedCredentialStamp>(), It.IsAny<AuthLevel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    private void VerifyNothingChecked() =>
        _verifier.Verify(v => v.VerifyAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never());

    private void VerifyNoSessionCreated() =>
        _sessions.Verify(s => s.CreateForVerifiedCredentialsAsync(It.IsAny<VerifiedCredentialStamp>(), It.IsAny<AuthLevel>(), It.IsAny<CancellationToken>()), Times.Never());

    [TestCaseSource(nameof(Passwords))]
    public async Task ValidCredentials_ActiveAccount_CreatesActiveSession_AndAuditsSuccess(string password)
    {
        var id = Guid.NewGuid();
        GivenCredentials(new CredentialResult(true, AccountRole.Student, id, AccountStatus.Active));

        var result = await _login.ExecuteAsync(Email, password, "corr-1");

        Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.Success));
        Assert.That(result.UserId, Is.EqualTo(id));
        Assert.That(result.Session!.Token, Is.EqualTo(Token));
        _verifier.Verify(v => v.VerifyAsync(Email, password, It.IsAny<CancellationToken>()), Times.Once());
        _sessions.Verify(s => s.CreateForVerifiedCredentialsAsync(It.Is<VerifiedCredentialStamp>(st => st.AccountId == id), AuthLevel.Active, It.IsAny<CancellationToken>()), Times.Once());
        _sessionManager.Verify(manager => manager.RevokeSession(
            It.IsAny<Guid>(),
            It.IsAny<Guid>(),
            It.IsAny<CancellationToken>()), Times.Never);
        var e = _events.Single();
        Assert.That(e.Draft.Outcome, Is.EqualTo(AuditOutcome.Success));
        Assert.That(e.Context.Actor.Id, Is.EqualTo(id));
    }

    [Test]
    public async Task ValidCredentials_WithMfaEnabled_CreatesMfaPendingSession()
    {
        var id = Guid.NewGuid();
        GivenCredentials(new CredentialResult(true, AccountRole.Student, id, AccountStatus.Active));
        _mfaCredentials.Setup(store => store.GetAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MfaCredentials(id) { MfaEnabled = true });

        var result = await _login.ExecuteAsync(Email, Password, "corr-mfa-pending");

        Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.Success));
        _sessions.Verify(store => store.CreateForVerifiedCredentialsAsync(
            It.Is<VerifiedCredentialStamp>(st => st.AccountId == id), AuthLevel.MfaPending, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task Login_RoleRequiringMfa_CreatesMfaPendingSession()
    {
        // Arrange
        var id = Guid.NewGuid();
        GivenCredentials(new CredentialResult(true, AccountRole.Teacher, id, AccountStatus.Active));
        _mfaPolicy.Setup(policy => policy.IsRequiredFor(AccountRole.Teacher)).Returns(true);

        // Act
        var result = await _login.ExecuteAsync(Email, Password, "corr-mfa-pending");

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.Success));
        _sessions.Verify(store => store.CreateForVerifiedCredentialsAsync(
            It.Is<VerifiedCredentialStamp>(st => st.AccountId == id), AuthLevel.MfaPending, It.IsAny<CancellationToken>()), Times.Once);
        Assert.That(result.MfaEnrollmentRequired, Is.True);
    }

    [Test]
    public async Task Login_RoleRequiringMfaAndMfaEnabled_DoesNotRequireEnrollment()
    {
        // Arrange
        var id = Guid.NewGuid();
        GivenCredentials(new CredentialResult(true, AccountRole.Teacher, id, AccountStatus.Active));
        _mfaPolicy.Setup(policy => policy.IsRequiredFor(AccountRole.Teacher)).Returns(true);
        _mfaCredentials.Setup(store => store.GetAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MfaCredentials(id) { MfaEnabled = true });

        // Act
        var result = await _login.ExecuteAsync(Email, Password, "corr-role-mfa-enabled");

        // Assert
        Assert.That(result.MfaRequired, Is.True);
        Assert.That(result.MfaEnrollmentRequired, Is.False);
    }

    [Test]
    public async Task Login_RoleNotRequiringMfa_CreatesActiveSession()
    {
        // Arrange
        var id = Guid.NewGuid();
        GivenCredentials(new CredentialResult(true, AccountRole.Student, id, AccountStatus.Active));
        _mfaPolicy.Setup(policy => policy.IsRequiredFor(AccountRole.Student)).Returns(false);

        // Act
        var result = await _login.ExecuteAsync(Email, Password, "corr-mfa-pending");

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.Success));
        _sessions.Verify(store => store.CreateForVerifiedCredentialsAsync(
            It.Is<VerifiedCredentialStamp>(st => st.AccountId == id), AuthLevel.Active, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task ValidCredentials_WithoutMfaCredentials_CreatesActiveSession()
    {
        var id = Guid.NewGuid();
        GivenCredentials(new CredentialResult(true, AccountRole.Student, id, AccountStatus.Active));
        _mfaCredentials.Setup(store => store.GetAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((MfaCredentials?)null);

        var result = await _login.ExecuteAsync(Email, Password, "corr-active");

        Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.Success));
        _sessions.Verify(store => store.CreateForVerifiedCredentialsAsync(
            It.Is<VerifiedCredentialStamp>(st => st.AccountId == id), AuthLevel.Active, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task ValidCredentials_WithMfaEnabled_ReturnsMfaRequired()
    {
        // Arrange
        var id = Guid.NewGuid();
        GivenCredentials(new CredentialResult(true, AccountRole.Student, id, AccountStatus.Active));
        _mfaCredentials.Setup(store => store.GetAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MfaCredentials(id) { MfaEnabled = true });

        // Act
        var result = await _login.ExecuteAsync(Email, Password, "corr-mfa-required");

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.Success));
        Assert.That(result.MfaRequired, Is.True);
    }

    [Test]
    public async Task ValidCredentials_WithoutMfa_DoesNotReturnMfaRequired()
    {
        // Arrange
        var id = Guid.NewGuid();
        GivenCredentials(new CredentialResult(true, AccountRole.Student, id, AccountStatus.Active));
        _mfaCredentials.Setup(store => store.GetAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((MfaCredentials?)null);

        // Act
        var result = await _login.ExecuteAsync(Email, Password, "corr-no-mfa");

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.Success));
        Assert.That(result.MfaRequired, Is.False);
    }

    [Test]
    public async Task ValidCredentials_WhenTheMfaStateCannotBeRead_IsUnavailable_AndCreatesNoSession()
    {
        // Arrange
        var id = Guid.NewGuid();
        GivenCredentials(new CredentialResult(true, AccountRole.Student, id, AccountStatus.Active));
        _mfaCredentials.Setup(store => store.GetAsync(id, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateException("database unavailable"));

        // Act
        var result = await _login.ExecuteAsync(Email, Password, "corr-mfa-down");

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.Unavailable));
        Assert.That(result.Session, Is.Null);
        _sessions.Verify(store => store.CreateAsync(
            It.IsAny<Guid>(), It.IsAny<AuthLevel>(), It.IsAny<CancellationToken>()), Times.Never);
        var e = _events.Single();
        Assert.That(e.Draft.Outcome, Is.EqualTo(AuditOutcome.Failure));
        Assert.That(e.Draft.Details!["reasonCode"], Is.EqualTo("mfa_unavailable"));
    }

    [Test]
    public async Task InvalidCredentials_NoSession_GenericOutcome_AuditedAsFailure()
    {
        var result = await _login.ExecuteAsync(Email, Password, "corr-2");

        Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.InvalidCredentials));
        Assert.That(result.Session, Is.Null);
        VerifyNoSessionCreated();
        Assert.That(_events.Single().Draft.Outcome, Is.EqualTo(AuditOutcome.Failure));
    }

    [Test]
    [Category("IDN-05")]
    public async Task LockedAccount_IsRefused_LikeAWrongPassword_AndOnlyTheAuditDiffers()
    {
        var id = Guid.NewGuid();
        GivenCredentials(CredentialResult.LockedOut(id));

        var result = await _login.ExecuteAsync(Email, Password, "corr-locked");

        Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.InvalidCredentials));
        Assert.That(result.Session, Is.Null);
        VerifyNoSessionCreated();
        var e = _events.Single();
        Assert.Multiple(() =>
        {
            Assert.That(e.Draft.Outcome, Is.EqualTo(AuditOutcome.Failure));
            Assert.That(e.Draft.Resource, Is.EqualTo(
                new AuditResourceRef(AuditResourceTypes.Account, id.ToString())));
            Assert.That(e.Draft.Details, Is.EquivalentTo(
                new Dictionary<string, string> { ["reasonCode"] = "account_locked" }));
            Assert.That(e.Context.Actor, Is.EqualTo(AuditActor.Anonymous),
                "the caller is not proven to own the account");
        });
    }

    [TestCase(AccountStatus.Blocked)]
    [TestCase(AccountStatus.Archived)]
    public async Task BlockedOrArchived_WithCorrectPassword_IsRefused_LikeAWrongPassword(AccountStatus status)
    {
        var id = Guid.NewGuid();
        GivenCredentials(new CredentialResult(true, AccountRole.Student, id, status));

        var result = await _login.ExecuteAsync(Email, Password, "corr-3");

        Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.InvalidCredentials));
        Assert.That(result.Session, Is.Null);
        VerifyNoSessionCreated();
        var e = _events.Single();
        Assert.That(e.Draft.Outcome, Is.EqualTo(AuditOutcome.Failure));
        Assert.That(e.Context.Actor.Id, Is.EqualTo(id));
    }

    [TestCase(null, Password)]
    [TestCase("", Password)]
    [TestCase("   ", Password)]
    [TestCase(Email, null)]
    [TestCase(Email, "")]
    public async Task MissingInput_IsInvalidRequest_AndNothingIsChecked(string? email, string? password)
    {
        var result = await _login.ExecuteAsync(email, password, "corr-4");

        Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.InvalidRequest));
        VerifyNothingChecked();
        VerifyNoSessionCreated();
    }

    [Test]
    public async Task OversizedEmail_IsInvalidRequest_AndNothingIsChecked()
    {
        var longEmail = new string('a', CredentialVerifier.MaxEmailLength) + "@example.com";

        var result = await _login.ExecuteAsync(longEmail, Password, "corr-5");

        Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.InvalidRequest));
        VerifyNothingChecked();
    }

    [Test]
    public async Task OversizedPassword_IsInvalidRequest_AndNothingIsChecked()
    {
        var longPassword = new string('p', CredentialVerifier.MaxPasswordLength + 1);

        var result = await _login.ExecuteAsync(Email, longPassword, "corr-6");

        Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.InvalidRequest));
        VerifyNothingChecked();
    }

    [Test]
    public async Task SessionStoreUnavailable_IsReported_AndNoSuccessIsAudited()
    {
        GivenCredentials(new CredentialResult(true, AccountRole.Student, Guid.NewGuid(), AccountStatus.Active));
        GivenSession(null);

        var result = await _login.ExecuteAsync(Email, Password, "corr-7");

        Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.Unavailable));
        Assert.That(_events.Single().Draft.Outcome, Is.EqualTo(AuditOutcome.Failure));
    }

    [Test]
    public async Task SuccessfulCredentials_WhenAuditIsUnavailable_DoesNotReturnSession()
    {
        var id = Guid.NewGuid();
        var handle = Guid.NewGuid();
        GivenCredentials(new CredentialResult(true, AccountRole.Student, id, AccountStatus.Active));
        GivenSession(new IssuedSession(Token, handle, DateTimeOffset.UtcNow.AddHours(8)));
        _audit.Setup(a => a.WriteAsync(
                It.IsAny<AuditEventDraft>(),
                It.IsAny<AuditContext>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(AuditWriteResult.Unavailable());

        var result = await _login.ExecuteAsync(Email, Password, "corr-audit-down");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.Unavailable));
            Assert.That(result.Session, Is.Null);
        }
        _sessionManager.Verify(manager => manager.RevokeSession(
            id,
            handle,
            CancellationToken.None), Times.Once);
    }

    [Test]
    [Category("IDN-03")]
    public async Task AccountBlockedAfterTheStatusCheck_IsRefused_LikeAnyBlockedLogin_AndNoSuccessIsAudited()
    {
        var id = Guid.NewGuid();
        GivenCredentials(new CredentialResult(true, AccountRole.Student, id, AccountStatus.Active));
        _sessions
            .Setup(s => s.CreateForVerifiedCredentialsAsync(It.Is<VerifiedCredentialStamp>(st => st.AccountId == id), AuthLevel.Active, It.IsAny<CancellationToken>()))
            .ReturnsAsync(SessionCreationResult.AccountNotActive);

        var result = await _login.ExecuteAsync(Email, Password, "corr-raced");

        Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.InvalidCredentials));
        Assert.That(result.Session, Is.Null);
        var e = _events.Single();
        Assert.That(e.Draft.Outcome, Is.EqualTo(AuditOutcome.Failure));
        Assert.That(e.Draft.Details!["reasonCode"], Is.EqualTo("account_inactive"));
        Assert.That(e.Context.Actor, Is.EqualTo(AuditActor.ForUser(id)));
    }

    [TestCaseSource(nameof(Passwords))]
    public async Task AuditEvents_NeverContainEmailPasswordOrToken(string password)
    {
        GivenCredentials(new CredentialResult(true, AccountRole.Student, Guid.NewGuid(), AccountStatus.Active));
        await _login.ExecuteAsync(Email, password, "corr-8");
        GivenCredentials(CredentialResult.Invalid);
        await _login.ExecuteAsync(Email, password, "corr-9");

        Assert.That(_events, Has.Count.EqualTo(2));
        foreach (var e in _events)
        {
            var text = string.Join('|',
                e.Draft.EventType,
                e.Draft.Resource?.Id,
                e.Draft.Outcome,
                e.Draft.Details is null ? null : string.Join(',', e.Draft.Details),
                e.Context.Actor.Id,
                e.Context.CorrelationId);
            Assert.That(text, Does.Not.Contain(password).And.Not.Contain(Email).And.Not.Contain(Token));
        }
    }
}
