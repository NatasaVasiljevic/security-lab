using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Enums.Accounts;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Models.Accounts;
using Platform.Identity.Persistence.Failures;
using Platform.Identity.Services.Accounts;

namespace Platform.Identity.Tests.Services.Accounts;

/// <summary>
/// IDN-01: the registration service works only with its ports (store, Audit writer, failure detector), so these
/// branches are checked without a database. The PostgreSQL behaviour is covered by AccountRegistrationIntegrationTests.
/// </summary>
[TestFixture]
[Category("IDN-01")]
public sealed class AccountRegistrationServiceTests
{
    private const string Email = "new.user@example.com";
    private const string StrongPassword = "Str0ng-Password!2026";

    private Mock<IAccountRegistrationStore> _store = null!;
    private Mock<IAccountRegistrationUnitOfWork> _work = null!;
    private Mock<ITransactionalAuditWriter> _audit = null!;
    private AccountRegistrationService _service = null!;

    [SetUp]
    public void SetUp()
    {
        var policy = new Mock<IPasswordPolicy>();
        policy.Setup(p => p.Check(It.IsAny<string?>())).Returns(Array.Empty<string>());

        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.Hash(It.IsAny<string>())).Returns("hashed");

        _work = new Mock<IAccountRegistrationUnitOfWork>();
        _store = new Mock<IAccountRegistrationStore>();
        _store.Setup(s => s.BeginAsync(It.IsAny<CancellationToken>())).ReturnsAsync(_work.Object);

        _audit = new Mock<ITransactionalAuditWriter>();
        _audit.Setup(a => a.WriteAsync(
                It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AuditWriteResult.Recorded(Guid.NewGuid()));

        _service = new AccountRegistrationService(
            policy.Object,
            hasher.Object,
            _store.Object,
            _audit.Object,
            Mock.Of<ICorrelationContext>(),
            new EfDatabaseFailureDetector(),
            NullLogger<AccountRegistrationService>.Instance);
    }

        [Test]
    public async Task Register_ValidInput_ShouldAddAuditAndCommitInOneUnitOfWork()
    {
        // Arrange
        _work.Setup(w => w.EmailExistsAsync(Email, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        _work.Setup(w => w.AddAsync(It.IsAny<UserAccount>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccountInsertOutcome.Added);

        // Act
        var result = await _service.RegisterAsync(new RegisterAccountCommand(Email, StrongPassword, Guid.NewGuid()));

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(RegistrationOutcome.Created));
        Assert.That(result.AccountId, Is.Not.Null);
        _audit.Verify(a => a.WriteAsync(
            It.Is<AuditEventDraft>(d => d.Outcome == AuditOutcome.Success), It.IsAny<AuditContext>(),
            It.IsAny<DbTransaction>(), It.IsAny<CancellationToken>()), Times.Once());
        _work.Verify(w => w.CommitAsync(It.IsAny<CancellationToken>()), Times.Once());
    }

    [Test]
    public async Task Register_EmailAlreadyExists_ShouldReturnIdentifierTaken_AndNotInsert()
    {
        // Arrange
        _work.Setup(w => w.EmailExistsAsync(Email, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        // Act
        var result = await _service.RegisterAsync(new RegisterAccountCommand(Email, StrongPassword, Guid.NewGuid()));

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(RegistrationOutcome.IdentifierTaken));
        _work.Verify(w => w.AddAsync(It.IsAny<UserAccount>(), It.IsAny<CancellationToken>()), Times.Never());
        _audit.Verify(a => a.WriteAsync(
            It.Is<AuditEventDraft>(d => d.Outcome == AuditOutcome.Success), It.IsAny<AuditContext>(),
            It.IsAny<DbTransaction>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Test]
    public async Task Register_StoreReportsEmailTaken_ShouldReturnIdentifierTaken_AndWriteNoSuccessAudit()
    {
        // Arrange: a concurrent registration won the unique index.
        _work.Setup(w => w.EmailExistsAsync(Email, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        _work.Setup(w => w.AddAsync(It.IsAny<UserAccount>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccountInsertOutcome.EmailTaken);

        // Act
        var result = await _service.RegisterAsync(new RegisterAccountCommand(Email, StrongPassword, Guid.NewGuid()));

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(RegistrationOutcome.IdentifierTaken));
        _audit.Verify(a => a.WriteAsync(
            It.Is<AuditEventDraft>(d => d.Outcome == AuditOutcome.Success), It.IsAny<AuditContext>(),
            It.IsAny<DbTransaction>(), It.IsAny<CancellationToken>()), Times.Never());
        _audit.Verify(a => a.WriteAsync(
            It.Is<AuditEventDraft>(d => d.Outcome == AuditOutcome.Failure), It.IsAny<AuditContext>(),
            It.IsAny<DbTransaction>(), It.IsAny<CancellationToken>()), Times.Once());
    }

    [Test]
    public async Task Register_StoreThrowsDatabaseFailure_ShouldReturnUnavailable_AndWriteNoAudit()
    {
        // Arrange
        _store.Setup(s => s.BeginAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateException("Database unavailable"));

        // Act
        var result = await _service.RegisterAsync(new RegisterAccountCommand(Email, StrongPassword, Guid.NewGuid()));

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(RegistrationOutcome.Unavailable));
        _audit.Verify(a => a.WriteAsync(
            It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(),
            It.IsAny<DbTransaction>(), It.IsAny<CancellationToken>()), Times.Never());
    }
}