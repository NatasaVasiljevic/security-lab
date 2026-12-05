using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Platform.Identity.Enums.Login;
using Platform.Identity.Models.Login;
using Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Federation;
using Platform.Identity.Interfaces.Federation;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Federation;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Audit;
using Platform.Identity.Persistence.Failures;
using Platform.Identity.Services.Federation;

namespace Platform.Identity.Tests.Services.Federation;

/// <summary>
/// IDN-08: validated OIDC principal -> one account ->
/// the same session and audit as password login.
/// </summary>
[TestFixture]
[Category("IDN-08")]
public sealed class FederatedLoginServiceTests
{
    private const string Issuer =
        "http://localhost:8081/realms/security-lab";

    private const string Subject =
        "3f6c0a52-7d1e-4b8a-9c2f-000000000001";

    private const string Email = "student@example.com";

    private const string Token = "opaque-session-token-value";

    private static readonly Guid AccountId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");

    private Mock<IExternalIdentityLinker> _linker = null!;
    private Mock<IMfaCredentialsStore> _mfaCredentials = null!;
    private Mock<ISessionCreator> _sessions = null!;
    private Mock<ISessionManager> _sessionManager = null!;
    private Mock<ITrustedAuditWriter> _audit = null!;
    private Mock<IMfaPolicy> _mfaPolicy = null!;

    private List<(AuditEventDraft Draft, AuditContext Context)>
        _events = null!;

    private ExternalIdentity? _seenIdentity;
    private FederatedLoginService _login = null!;

    [SetUp]
    public void SetUp()
    {
        _linker = new Mock<IExternalIdentityLinker>();
        _mfaCredentials = new Mock<IMfaCredentialsStore>();
        _sessions = new Mock<ISessionCreator>();
        _sessionManager = new Mock<ISessionManager>();
        _mfaPolicy = new Mock<IMfaPolicy>();

        _sessionManager
            .Setup(m => m.RevokeSession(
                It.IsAny<Guid>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _events = [];
        _audit = new Mock<ITrustedAuditWriter>();

        GivenAudit(AuditWriteResult.Recorded(Guid.NewGuid()));

        _seenIdentity = null;

        GivenLink(
            FederatedLoginResult.Existing(
                AccountId,
                AccountRole.Student));

        GivenSession(
            new IssuedSession(
                Token,
                Guid.NewGuid(),
                DateTimeOffset.UtcNow.AddHours(8)));

        _login = new FederatedLoginService(
            _linker.Object,
            _mfaCredentials.Object,
            _sessions.Object,
            _sessionManager.Object,
            new IdentityAuditProducer(
                _audit.Object,
                Mock.Of<ITransactionalAuditWriter>(),
                NullLogger<IdentityAuditProducer>.Instance),
            _mfaPolicy.Object,
            new EfDatabaseFailureDetector(),
            NullLogger<FederatedLoginService>.Instance);
    }

    // ---------- Success ----------

    [TestCase(FederatedLoginOutcome.Linked)]
    [TestCase(FederatedLoginOutcome.NewlyLinked)]
    public async Task LinkedIdentity_CreatesActiveSession_AndAuditsSuccess(
        FederatedLoginOutcome outcome)
    {
        // Arrange
        GivenLink(
            new FederatedLoginResult(
                outcome,
                AccountId,
                AccountRole.Student));

        // Act
        var result = await _login.ExecuteAsync(
            Principal(),
            "corr-1");

        // Assert
        Assert.That(result.Outcome,
            Is.EqualTo(LoginOutcome.Success));

        Assert.That(result.UserId,
            Is.EqualTo(AccountId));

        Assert.That(result.Session!.Token,
            Is.EqualTo(Token));

        _sessions.Verify(
            s => s.CreateAsync(
                AccountId,
                AuthLevel.Active,
                It.IsAny<CancellationToken>()),
            Times.Once());

        var e = _events.Single();

        Assert.Multiple(() =>
        {
            Assert.That(e.Draft.EventType,
                Is.EqualTo(AuditEventTypes.AuthLogin));

            Assert.That(e.Draft.Outcome,
                Is.EqualTo(AuditOutcome.Success));

            Assert.That(e.Context.Actor.Id,
                Is.EqualTo(AccountId));

            Assert.That(e.Context.CorrelationId,
                Is.EqualTo("corr-1"));
        });
    }

    // ---------- MFA ----------

    [Test]
    public async Task Login_LinkedIdentityWithRoleRequiringMfa_CreatesMfaPendingSession()
    {
        // Arrange
        GivenLink(
            new FederatedLoginResult(
                FederatedLoginOutcome.Linked,
                AccountId,
                AccountRole.Teacher));

        _mfaPolicy
            .Setup(policy =>
                policy.IsRequiredFor(AccountRole.Teacher))
            .Returns(true);

        // Act
        var result = await _login.ExecuteAsync(
            Principal(),
            "corr-oidc-mfa");

        // Assert
        Assert.That(result.Outcome,
            Is.EqualTo(LoginOutcome.Success));

        // OidcLoginEvents picks /login?mfa=enroll from these flags.
        Assert.That(result.MfaRequired, Is.True);

        Assert.That(result.MfaEnrollmentRequired, Is.True);

        _sessions.Verify(
            store => store.CreateAsync(
                AccountId,
                AuthLevel.MfaPending,
                It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Test]
    public async Task Login_LinkedIdentityWithRoleNotRequiringMfa_CreatesActiveSession()
    {
        // Arrange
        GivenLink(
            new FederatedLoginResult(
                FederatedLoginOutcome.Linked,
                AccountId,
                AccountRole.Student));

        _mfaPolicy
            .Setup(policy =>
                policy.IsRequiredFor(AccountRole.Student))
            .Returns(false);

        // Act
        var result = await _login.ExecuteAsync(
            Principal(),
            "corr-oidc-mfa");

        // Assert
        Assert.That(result.Outcome,
            Is.EqualTo(LoginOutcome.Success));

        _sessions.Verify(
            store => store.CreateAsync(
                AccountId,
                AuthLevel.Active,
                It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Test]
    public async Task Login_LinkedIdentityWithMfaEnabledAndRoleNotRequiringMfa_CreatesMfaPendingSession()
    {
        // Arrange
        GivenLink(
            FederatedLoginResult.Existing(
                AccountId,
                AccountRole.Student));

        _mfaPolicy
            .Setup(policy =>
                policy.IsRequiredFor(AccountRole.Student))
            .Returns(false);

        _mfaCredentials
            .Setup(store => store.GetAsync(
                AccountId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new MfaCredentials(AccountId)
                {
                    MfaEnabled = true
                });

        // Act
        var result = await _login.ExecuteAsync(
            Principal(),
            "corr-oidc-mfa-enabled");

        // Assert
        Assert.That(result.Outcome,
            Is.EqualTo(LoginOutcome.Success));

        Assert.That(result.MfaRequired, Is.True);

        Assert.That(result.MfaEnrollmentRequired, Is.False);

        _sessions.Verify(
            store => store.CreateAsync(
                AccountId,
                AuthLevel.MfaPending,
                It.IsAny<CancellationToken>()),
            Times.Once());
    }

    // ---------- Reading the validated token ----------

    [Test]
    public async Task IssuerComesFromTheValidatedClaim_AndClaimsArePassedToTheLinker()
    {
        // Arrange
        var principal = Principal();

        // Act
        await _login.ExecuteAsync(
            principal,
            "corr-2");

        // Assert
        Assert.That(
            _seenIdentity,
            Is.EqualTo(
                new ExternalIdentity(
                    Issuer,
                    Subject,
                    Email,
                    EmailVerified: true)));
    }

    [TestCase(null)]
    [TestCase("false")]
    [TestCase("yes")]
    public async Task EmailIsVerifiedOnlyWhenTheClaimIsTrue(
        string? emailVerified)
    {
        // Arrange
        var principal = Principal(
            emailVerified: emailVerified);

        // Act
        await _login.ExecuteAsync(
            principal,
            "corr-3");

        // Assert
        Assert.That(
            _seenIdentity!.EmailVerified,
            Is.False);
    }

    [Test]
    public async Task MissingSubject_IsRefused_WithoutCallingTheLinker()
    {
        // Arrange
        var principal = Principal(subject: null);

        // Act
        var result = await _login.ExecuteAsync(
            principal,
            "corr-4");

        // Assert
        AssertGenericRefusal(result);

        _linker.Verify(
            l => l.ResolveAsync(
                It.IsAny<ExternalIdentity>(),
                It.IsAny<CancellationToken>()),
            Times.Never());

        AssertFailureAudit(
            "oidc_invalid_identity",
            expectedActor: null);
    }

    [Test]
    public async Task SubjectWithoutTokenIssuer_IsRefused()
    {
        // Arrange
        // A claim created by the application itself
        // has the default issuer, not one from a validated id_token.
        var principal = Principal(
            issuer: ClaimsIdentity.DefaultIssuer);

        // Act
        var result = await _login.ExecuteAsync(
            principal,
            "corr-5");

        // Assert
        AssertGenericRefusal(result);

        _linker.Verify(
            l => l.ResolveAsync(
                It.IsAny<ExternalIdentity>(),
                It.IsAny<CancellationToken>()),
            Times.Never());
    }

    // ---------- Refusals ----------

    [TestCase(
        FederatedLoginOutcome.InvalidIdentity,
        "oidc_invalid_identity")]

    [TestCase(
        FederatedLoginOutcome.EmailNotVerified,
        "oidc_email_not_verified")]

    [TestCase(
        FederatedLoginOutcome.NoMatchingAccount,
        "oidc_no_account")]

    [TestCase(
        FederatedLoginOutcome.AccountAlreadyLinked,
        "oidc_account_already_linked")]

    [TestCase(
        FederatedLoginOutcome.AccountInactive,
        "oidc_account_inactive")]

    [TestCase(
        FederatedLoginOutcome.PrivilegedLinkRequiresApproval,
        "oidc_privileged_link")]

    public async Task RefusedIdentity_GetsTheGenericAnswer_AndNoSession(
        FederatedLoginOutcome outcome,
        string reasonCode)
    {
        // Arrange
        GivenLink(FederatedLoginResult.Refused(outcome));

        // Act
        var result = await _login.ExecuteAsync(
            Principal(),
            "corr-6");

        // Assert
        AssertGenericRefusal(result);

        AssertFailureAudit(
            reasonCode,
            expectedActor: null);
    }

    [Test]
    public async Task BlockedAccount_GetsNoSession_AndTheAuditNamesTheConfirmedAccount()
    {
        // Arrange
        _sessions
            .Setup(s => s.CreateAsync(
                AccountId,
                It.IsAny<AuthLevel>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(SessionCreationResult.AccountNotActive);

        // Act
        var result = await _login.ExecuteAsync(
            Principal(),
            "corr-7");

        // Assert
        Assert.That(result.Outcome,
            Is.EqualTo(LoginOutcome.InvalidCredentials));

        Assert.That(result.Session, Is.Null);

        AssertFailureAudit(
            "account_inactive",
            expectedActor: AccountId);
    }

    // ---------- Fail closed ----------

    [TestCase(false)]
    [TestCase(true)]
    public async Task Login_LinkerDatabaseUnavailable_ReturnsUnavailable_AndCreatesNoSession(bool wrapped)
    {
        // Arrange
        _linker
            .Setup(l => l.ResolveAsync(
                It.IsAny<ExternalIdentity>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                DatabaseFailure(wrapped));

        // Act
        var result = await _login.ExecuteAsync(
            Principal(),
            "corr-oidc-link-down");

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Outcome,
                Is.EqualTo(LoginOutcome.Unavailable));

            Assert.That(result.UserId, Is.Null);

            Assert.That(result.Session, Is.Null);
        });

        _mfaCredentials.Verify(
            store => store.GetAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never());

        _sessions.Verify(
            store => store.CreateAsync(
                It.IsAny<Guid>(),
                It.IsAny<AuthLevel>(),
                It.IsAny<CancellationToken>()),
            Times.Never());

        AssertFailureAudit(
            "oidc_link_unavailable",
            expectedActor: null);
    }

    [Test]
    public void Login_CancelledLinking_PropagatesCancellation_AndCreatesNoSession()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();

        cancellation.Cancel();

        _linker
            .Setup(l => l.ResolveAsync(
                It.IsAny<ExternalIdentity>(),
                cancellation.Token))
            .ThrowsAsync(
                new OperationCanceledException(
                    cancellation.Token));

        // Act & Assert
        Assert.That(
            async () => await _login.ExecuteAsync(
                Principal(),
                "corr-oidc-cancelled",
                cancellation.Token),
            Throws.InstanceOf<OperationCanceledException>());

        _sessions.Verify(
            store => store.CreateAsync(
                It.IsAny<Guid>(),
                It.IsAny<AuthLevel>(),
                It.IsAny<CancellationToken>()),
            Times.Never());

        Assert.That(_events, Is.Empty);
    }

    [Test]
    public async Task SessionStoreUnavailable_ReturnsUnavailable()
    {
        // Arrange
        GivenSession(null);

        // Act
        var result = await _login.ExecuteAsync(
            Principal(),
            "corr-8");

        // Assert
        Assert.That(result.Outcome,
            Is.EqualTo(LoginOutcome.Unavailable));

        Assert.That(result.Session, Is.Null);

        AssertFailureAudit(
            "session_unavailable",
            expectedActor: AccountId);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Login_SessionCreationDatabaseUnavailable_ReturnsUnavailable_AndExposesNoSession(bool wrapped)
    {
        // Arrange
        _sessions
            .Setup(store => store.CreateAsync(
                AccountId,
                It.IsAny<AuthLevel>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                DatabaseFailure(wrapped));

        // Act
        var result = await _login.ExecuteAsync(
            Principal(),
            "corr-oidc-session-down");

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Outcome,
                Is.EqualTo(LoginOutcome.Unavailable));

            Assert.That(result.UserId, Is.Null);

            Assert.That(result.Session, Is.Null);
        });

        AssertFailureAudit(
            "session_unavailable",
            expectedActor: AccountId);
    }

    [TestCase(false)]
    [TestCase(true)]
    [Category("US-19")]
    public async Task Login_MfaStateUnreadable_ReturnsUnavailable_AndCreatesNoSession(bool wrapped)
    {
        // Arrange
        GivenLink(
            FederatedLoginResult.Existing(
                AccountId,
                AccountRole.Student));

        _mfaCredentials
            .Setup(store => store.GetAsync(
                AccountId,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                DatabaseFailure(wrapped));

        // Act
        var result = await _login.ExecuteAsync(
            Principal(),
            "corr-oidc-mfa-down");

        // Assert
        Assert.That(result.Outcome,
            Is.EqualTo(LoginOutcome.Unavailable));

        Assert.That(result.Session, Is.Null);

        _sessions.Verify(
            store => store.CreateAsync(
                It.IsAny<Guid>(),
                It.IsAny<AuthLevel>(),
                It.IsAny<CancellationToken>()),
            Times.Never());

        AssertFailureAudit(
            "mfa_unavailable",
            expectedActor: AccountId);
    }

    // ---------- Audit and session revocation ----------

    [Test]
    public async Task SuccessThatCannotBeAudited_RevokesTheNewSession()
    {
        // Arrange
        var session = new IssuedSession(
            Token,
            Guid.NewGuid(),
            DateTimeOffset.UtcNow.AddHours(8));

        GivenSession(session);

        GivenAudit(AuditWriteResult.Unavailable());

        // Act
        var result = await _login.ExecuteAsync(
            Principal(),
            "corr-9");

        // Assert
        Assert.That(result.Outcome,
            Is.EqualTo(LoginOutcome.Unavailable));

        Assert.That(result.Session, Is.Null);

        _sessionManager.Verify(
            m => m.RevokeSession(
                AccountId,
                session.Handle,
                It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Test]
    public async Task Login_AuditAndRevocationFail_ReturnsUnavailable_AndExposesNoSession()
    {
        // Arrange
        var session = new IssuedSession(
            Token,
            Guid.NewGuid(),
            DateTimeOffset.UtcNow.AddHours(8));

        GivenSession(session);

        GivenAudit(AuditWriteResult.Unavailable());

        _sessionManager
            .Setup(manager => manager.RevokeSession(
                AccountId,
                session.Handle,
                CancellationToken.None))
            .ReturnsAsync(false);

        // Act
        var result = await _login.ExecuteAsync(
            Principal(),
            "corr-oidc-revoke-false");

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Outcome,
                Is.EqualTo(LoginOutcome.Unavailable));

            Assert.That(result.UserId, Is.Null);

            Assert.That(result.Session, Is.Null);
        });

        _sessionManager.Verify(
            manager => manager.RevokeSession(
                AccountId,
                session.Handle,
                CancellationToken.None),
            Times.Once());
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Login_RevocationDatabaseUnavailable_ReturnsUnavailable_AndExposesNoSession(bool wrapped)
    {
        // Arrange
        var session = new IssuedSession(
            Token,
            Guid.NewGuid(),
            DateTimeOffset.UtcNow.AddHours(8));

        GivenSession(session);

        GivenAudit(AuditWriteResult.Unavailable());

        _sessionManager
            .Setup(manager => manager.RevokeSession(
                AccountId,
                session.Handle,
                CancellationToken.None))
            .ThrowsAsync(
                DatabaseFailure(wrapped));

        // Act
        var result = await _login.ExecuteAsync(
            Principal(),
            "corr-oidc-revoke-down");

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Outcome,
                Is.EqualTo(LoginOutcome.Unavailable));

            Assert.That(result.UserId, Is.Null);

            Assert.That(result.Session, Is.Null);
        });

        _sessionManager.Verify(
            manager => manager.RevokeSession(
                AccountId,
                session.Handle,
                CancellationToken.None),
            Times.Once());
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Login_LinkedIdentityWithoutAccountId_ReturnsUnavailable_AndCreatesNoSession(bool emptyId)
    {
        // Arrange
        GivenLink(new FederatedLoginResult(
            FederatedLoginOutcome.Linked,
            emptyId ? Guid.Empty : (Guid?)null,
            AccountRole.Student));

        // Act
        var result = await _login.ExecuteAsync(Principal(), "corr-oidc-invalid-link");

        // Assert
        AssertUnavailable(result);
        VerifyNoSessionCreation();
        _mfaCredentials.Verify(store => store.GetAsync(
            It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never());
        AssertFailureAudit("oidc_invalid_link_result", expectedActor: null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Login_SuccessAuditWriterThrows_ReturnsUnavailable_AndAttemptsRevocation(bool wrapped)
    {
        // Arrange
        var session = new IssuedSession(Token, Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(8));
        GivenSession(session);
        _audit.Setup(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(DatabaseFailure(wrapped));

        // Act
        var result = await _login.ExecuteAsync(Principal(), "corr-audit-down");

        // Assert
        AssertUnavailable(result);
        _audit.Verify(writer => writer.WriteAsync(
            It.Is<AuditEventDraft>(draft => draft.EventType == AuditEventTypes.AuthLogin &&
                draft.Outcome == AuditOutcome.Success),
            It.IsAny<AuditContext>(), CancellationToken.None), Times.Once());
        _sessionManager.Verify(manager => manager.RevokeSession(
            AccountId, session.Handle, CancellationToken.None), Times.Once());
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Login_FailureAuditWriterThrows_StillRefuses_AndCreatesNoSession(bool wrapped)
    {
        // Arrange
        GivenLink(FederatedLoginResult.Refused(FederatedLoginOutcome.NoMatchingAccount));
        _audit.Setup(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(DatabaseFailure(wrapped));

        // Act
        var result = await _login.ExecuteAsync(Principal(), "corr-refusal-audit-down");

        // Assert
        // IdentityAuditProducer converts writer exceptions to an Unavailable audit result.
        // FederatedLoginService preserves the original refusal for this returned result.
        AssertGenericRefusal(result);
        _audit.Verify(writer => writer.WriteAsync(
            It.Is<AuditEventDraft>(draft => draft.EventType == AuditEventTypes.AuthLogin &&
                draft.Outcome == AuditOutcome.Failure),
            It.IsAny<AuditContext>(), It.IsAny<CancellationToken>()), Times.Once());
    }

    [Test]
    public void Login_UnrelatedInvalidOperationException_IsNotSuppressed()
    {
        // Arrange
        _linker.Setup(linker => linker.ResolveAsync(
                It.IsAny<ExternalIdentity>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Unexpected programming error"));

        // Act & Assert
        Assert.That(async () => await _login.ExecuteAsync(Principal(), "corr-unexpected"),
            Throws.TypeOf<InvalidOperationException>());
        VerifyNoSessionCreation();
        Assert.That(_events, Is.Empty);
    }

    [Test]
    public async Task Login_NullPrincipal_RefusesWithoutCallingLinker()
    {
        // Arrange
        ClaimsPrincipal principal = null!;

        // Act
        var result = await _login.ExecuteAsync(principal, "corr-null-principal");

        // Assert
        AssertGenericRefusal(result);
        _linker.Verify(linker => linker.ResolveAsync(
            It.IsAny<ExternalIdentity>(), It.IsAny<CancellationToken>()), Times.Never());
        AssertFailureAudit("oidc_invalid_identity", expectedActor: null);
    }

    private static Exception DatabaseFailure(bool wrapped) => wrapped
        ? new InvalidOperationException("Database operation failed", new NpgsqlException("Connection interrupted"))
        : new DbUpdateException("Database unavailable");

    private static void AssertUnavailable(LoginResult result)
    {
        Assert.Multiple(() =>
        {
            Assert.That(result.Outcome, Is.EqualTo(LoginOutcome.Unavailable));
            Assert.That(result.UserId, Is.Null);
            Assert.That(result.Session, Is.Null);
        });
    }

    private void VerifyNoSessionCreation() =>
        _sessions.Verify(store => store.CreateAsync(
            It.IsAny<Guid>(), It.IsAny<AuthLevel>(), It.IsAny<CancellationToken>()), Times.Never());

    // ---------- Helpers ----------

    private static ClaimsPrincipal Principal(
        string? subject = Subject,
        string issuer = Issuer,
        string? email = Email,
        string? emailVerified = "true")
    {
        var claims = new List<Claim>();

        if (subject is not null)
        {
            claims.Add(
                new Claim(
                    "sub",
                    subject,
                    ClaimValueTypes.String,
                    issuer));
        }

        if (email is not null)
        {
            claims.Add(
                new Claim(
                    "email",
                    email,
                    ClaimValueTypes.String,
                    issuer));
        }

        if (emailVerified is not null)
        {
            claims.Add(
                new Claim(
                    "email_verified",
                    emailVerified,
                    ClaimValueTypes.Boolean,
                    issuer));
        }

        return new ClaimsPrincipal(
            new ClaimsIdentity(
                claims,
                authenticationType: "oidc-test"));
    }

    private void GivenLink(FederatedLoginResult result) =>
        _linker
            .Setup(l => l.ResolveAsync(
                It.IsAny<ExternalIdentity>(),
                It.IsAny<CancellationToken>()))
            .Callback<ExternalIdentity, CancellationToken>(
                (identity, _) => _seenIdentity = identity)
            .ReturnsAsync(result);

    private void GivenSession(IssuedSession? session) =>
        GivenSessionCreation(session is null
            ? SessionCreationResult.Unavailable
            : SessionCreationResult.Issued(session));

    private void GivenSessionCreation(SessionCreationResult result) =>
        _sessions
            .Setup(s => s.CreateAsync(
                It.IsAny<Guid>(),
                It.IsAny<AuthLevel>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    private void GivenAudit(AuditWriteResult result) =>
        _audit
            .Setup(a => a.WriteAsync(
                It.IsAny<AuditEventDraft>(),
                It.IsAny<AuditContext>(),
                It.IsAny<CancellationToken>()))
            .Callback<AuditEventDraft, AuditContext, CancellationToken>(
                (draft, context, _) =>
                    _events.Add((draft, context)))
            .ReturnsAsync(result);

    private void AssertGenericRefusal(LoginResult result)
    {
        Assert.Multiple(() =>
        {
            Assert.That(result.Outcome,
                Is.EqualTo(LoginOutcome.InvalidCredentials));

            Assert.That(result.UserId, Is.Null);

            Assert.That(result.Session, Is.Null);
        });

        _sessions.Verify(
            s => s.CreateAsync(
                It.IsAny<Guid>(),
                It.IsAny<AuthLevel>(),
                It.IsAny<CancellationToken>()),
            Times.Never());
    }
    private void AssertFailureAudit(
        string reasonCode,
        Guid? expectedActor)
    {
        var e = _events.Single();

        Assert.Multiple(() =>
        {
            Assert.That(e.Draft.EventType,
                Is.EqualTo(AuditEventTypes.AuthLogin));

            Assert.That(e.Draft.Outcome,
                Is.EqualTo(AuditOutcome.Failure));

            Assert.That(
                e.Draft.Details,
                Is.EquivalentTo(
                    new Dictionary<string, string>
                    {
                        ["reasonCode"] = reasonCode
                    }));

            Assert.That(e.Context.Actor.Id,
                Is.EqualTo(expectedActor));
        });
    }
}