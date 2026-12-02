using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Npgsql;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Accounts;
using Platform.Identity.Enums.Federation;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Federation;
using Platform.Identity.Models.Accounts;
using Platform.Identity.Models.Federation;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Accounts;

/// <summary>
/// IDN-01 against a real PostgreSQL through the real host. The account must land in identity.accounts, the store that
/// login (IDN-02) and the OIDC linker (IDN-08) read, so two of the tests prove that a created account can be used.
/// ADM-01 / AUD-01: every creation and every refusal leaves an account.created record in audit.audit_events,
/// and a creation whose record cannot be written stores nothing.
/// </summary>
[TestFixture, NonParallelizable, Category("IDN-01")]
public sealed class AccountRegistrationIntegrationTests : IntegrationTestBase
{
    private const string StrongPassword = "Str0ng-Password!2026";

    // The Audit actor of every registration in this class. A fresh id per test keeps the audit rows of tests apart.
    private Guid _administratorId;

    [OneTimeSetUp]
    public async Task MigrateAuditSchema() =>
        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(TestDatabaseFixture.ConnectionString);

    [SetUp]
    public void NewAdministrator() => _administratorId = Guid.NewGuid();

    // ---------- Created account ----------

    [Test]
    public async Task Register_ValidInput_ShouldCreateActiveStudentAccountWithHashedPassword()
    {
        // Arrange
        var email = $"Mixed.{Guid.NewGuid():N}@Example.com";

        // Act
        var result = await RegisterAsync(email, StrongPassword);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(RegistrationOutcome.Created));
        Assert.That(result.AccountId, Is.Not.Null);

        var account = await GetAsync<UserAccount>(result.AccountId!.Value);
        Assert.That(account, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(account!.Email, Is.EqualTo(email.ToLowerInvariant()));
            Assert.That(account.Status, Is.EqualTo(AccountStatus.Active));
            Assert.That(account.Role, Is.EqualTo(AccountRole.Student));
            Assert.That(account.PasswordHash, Is.Not.Null.And.Not.EqualTo(StrongPassword));
            Assert.That(GetService<IPasswordHasher>().Verify(StrongPassword, account.PasswordHash), Is.True);
        });
    }

    [Test]
    public async Task Register_ValidInput_ShouldCreateAccountThatCanLogIn()
    {
        // Arrange
        var email = NewEmail();
        var created = await RegisterAsync(email, StrongPassword);
        var verifier = GetService<ICredentialVerifier>();

        // Act
        var right = await verifier.VerifyAsync(email, StrongPassword);
        var wrong = await verifier.VerifyAsync(email, "Wrong-Password!2026");

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(right.IsValid, Is.True);
            Assert.That(right.AccountId, Is.EqualTo(created.AccountId));
            Assert.That(right.Status, Is.EqualTo(AccountStatus.Active));
            Assert.That(wrong.IsValid, Is.False);
        });
    }

    [Test]
    public async Task Register_ValidInput_ShouldCreateAccountThatTheFirstOidcLoginLinks_AndRepeatLoginReturnsSameAccount()
    {
        // Arrange
        var email = NewEmail();
        var created = await RegisterAsync(email, StrongPassword);
        var identity = new ExternalIdentity(
            "https://idp.example.test/realms/security-lab", Guid.NewGuid().ToString("D"), email, EmailVerified: true);
        var linker = GetService<IExternalIdentityLinker>();

        // Act
        var first = await linker.ResolveAsync(identity);
        var second = await linker.ResolveAsync(identity);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(first.Outcome, Is.EqualTo(FederatedLoginOutcome.NewlyLinked));
            Assert.That(first.AccountId, Is.EqualTo(created.AccountId));
            Assert.That(second.Outcome, Is.EqualTo(FederatedLoginOutcome.Linked));
            Assert.That(second.AccountId, Is.EqualTo(created.AccountId));
        });
    }

    // ---------- Invalid input ----------

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("not-an-email")]
    [TestCase("a@")]
    [TestCase("@example.com")]
    [TestCase("two@@example.com")]
    [TestCase("Name <named@example.com>")]
    [TestCase("named\u200B@example.com")]
    public async Task Register_InvalidEmail_ShouldReturnInvalidInput_AndCreateNoAccount(string email)
    {
        // Arrange (nothing to prepare, the e-mail is the case)

        // Act
        var result = await RegisterAsync(email, StrongPassword);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(RegistrationOutcome.InvalidInput));
        Assert.That(result.AccountId, Is.Null);
        Assert.That(await CountByEmailAsync(email), Is.EqualTo(0));
    }

    [Test]
    public async Task Register_EmailLongerThan254Characters_ShouldReturnInvalidInput_AndCreateNoAccount()
    {
        // Arrange
        var email = new string('a', 64)
            + "@"
            + new string('b', 63)
            + "."
            + new string('c', 63)
            + "."
            + new string('d', 58)
            + ".com";

        Assert.That(email.Length, Is.EqualTo(255));

        // Act
        var result = await RegisterAsync(email, StrongPassword);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(RegistrationOutcome.InvalidInput));
        Assert.That(result.AccountId, Is.Null);
        Assert.That(await CountByEmailAsync(email), Is.EqualTo(0));
    }

    [TestCase("")]
    [TestCase("short1!A")]
    [TestCase("alllowercase-password-123")]
    [TestCase("NO-LOWERCASE-PASS-1!")]
    [TestCase("NoDigits-Password!!")]
    [TestCase("NoSpecialCharacter2026")]
    public async Task Register_WeakPassword_ShouldReturnInvalidInput_AndCreateNoAccount(string password)
    {
        // Arrange
        var email = NewEmail();

        // Act
        var result = await RegisterAsync(email, password);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(RegistrationOutcome.InvalidInput));
        Assert.That(await CountByEmailAsync(email), Is.EqualTo(0));
    }

    [Test]
    public async Task Register_PasswordLongerThan128Characters_ShouldReturnInvalidInput_AndCreateNoAccount()
    {
        // Arrange
        var email = NewEmail();
        var tooLong = "Aa1!" + new string('x', 125); // 129 characters, every other rule is met

        // Act
        var result = await RegisterAsync(email, tooLong);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(RegistrationOutcome.InvalidInput));
        Assert.That(await CountByEmailAsync(email), Is.EqualTo(0));
    }

    // ---------- The identifier is never reused ----------

    [Test]
    public async Task Register_SameEmailTwice_ShouldReturnIdentifierTakenTheSecondTime()
    {
        // Arrange
        var email = NewEmail();
        var first = await RegisterAsync(email, StrongPassword);

        // Act
        var second = await RegisterAsync(email, StrongPassword);

        // Assert
        Assert.That(first.Outcome, Is.EqualTo(RegistrationOutcome.Created));
        Assert.That(second.Outcome, Is.EqualTo(RegistrationOutcome.IdentifierTaken));
        Assert.That(await CountByEmailAsync(email), Is.EqualTo(1));
    }

    [Test]
    public async Task Register_EmailDifferingOnlyInCaseAndWhitespace_ShouldReturnIdentifierTaken()
    {
        // Arrange
        var email = NewEmail();
        await RegisterAsync(email, StrongPassword);

        // Act
        var second = await RegisterAsync($"  {email.ToUpperInvariant()}  ", StrongPassword);

        // Assert
        Assert.That(second.Outcome, Is.EqualTo(RegistrationOutcome.IdentifierTaken));
        Assert.That(await CountByEmailAsync(email), Is.EqualTo(1));
    }

    [TestCase(AccountStatus.Active)]
    [TestCase(AccountStatus.Blocked)]
    [TestCase(AccountStatus.Archived)]
    public async Task Register_EmailOfExistingAccount_ShouldReturnIdentifierTaken_WhateverItsStatus(AccountStatus status)
    {
        // Arrange (an account created outside the registration, for example a seeded development account)
        var email = NewEmail();
        await UserTestData.AddAsync(Factory, email, StrongPassword, status);

        // Act
        var result = await RegisterAsync(email, StrongPassword);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(RegistrationOutcome.IdentifierTaken));
        Assert.That(await CountByEmailAsync(email), Is.EqualTo(1));
    }

    [Test]
    public async Task Register_ConcurrentRequestsWithSameEmail_ShouldCreateExactlyOneAccount()
    {
        // Arrange
        var email = NewEmail();

        // Act
        var results = await Task.WhenAll(
            Enumerable.Range(0, 5).Select(_ => Task.Run(() => RegisterAsync(email, StrongPassword))));

        // Assert
        Assert.That(results.Count(r => r.Outcome == RegistrationOutcome.Created), Is.EqualTo(1));
        Assert.That(results.Count(r => r.Outcome == RegistrationOutcome.IdentifierTaken), Is.EqualTo(4));
        Assert.That(await CountByEmailAsync(email), Is.EqualTo(1));

        var rows = await AuditRowsAsync();
        var created = results.Single(r => r.Outcome == RegistrationOutcome.Created);
        var success = rows.Single(row => row.Outcome == "Success");
        var failures = rows.Where(row => row.Outcome == "Failure").ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Count.EqualTo(5));
            Assert.That(success.ResourceId, Is.EqualTo(created.AccountId!.Value.ToString("D")));
            Assert.That(failures, Has.Length.EqualTo(4));
            Assert.That(failures.All(row => ReasonCode(row) == "identifier_taken" && row.ResourceId is null), Is.True);
            Assert.That(rows.All(row => row.ActorId == _administratorId), Is.True);
        });
    }

    // ---------- Audit (ADM-01, AUD-01, AUD-03) ----------

    [Test]
    public async Task Register_ValidInput_ShouldWriteOneSuccessAuditRecord_WithAdministratorAndNewAccount()
    {
        // Arrange
        var email = NewEmail();

        // Act
        var result = await RegisterAsync(email, StrongPassword);

        // Assert
        var row = (await AuditRowsAsync()).Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.Outcome, Is.EqualTo("Success"));
            Assert.That(row.ActorId, Is.EqualTo(_administratorId));
            Assert.That(row.ResourceId, Is.EqualTo(result.AccountId!.Value.ToString("D")));
            // AUD-03: neither the e-mail nor the password (nor its hash) is in the record.
            Assert.That(row.Details, Does.Not.Contain(email));
            Assert.That(row.Details, Does.Not.Contain(StrongPassword));
        });
    }

    [Test]
    public async Task Register_SameEmailTwice_ShouldWriteFailureAuditRecord_WithIdentifierTaken()
    {
        // Arrange
        var email = NewEmail();
        await RegisterAsync(email, StrongPassword);

        // Act
        await RegisterAsync(email, StrongPassword);

        // Assert
        var failure = (await AuditRowsAsync()).Single(row => row.Outcome == "Failure");
        Assert.Multiple(() =>
        {
            Assert.That(ReasonCode(failure), Is.EqualTo("identifier_taken"));
            Assert.That(failure.ResourceId, Is.Null);
            Assert.That(failure.Details, Does.Not.Contain(email));
        });
    }

    [TestCase("not-an-email", StrongPassword, "invalid_email")]
    [TestCase("valid@example.com", "short1!A", "weak_password")]
    public async Task Register_InvalidInput_ShouldWriteFailureAuditRecord_WithReasonCode(
        string email, string password, string expectedReason)
    {
        // Arrange (nothing to prepare, the input is the case)

        // Act
        await RegisterAsync(email, password);

        // Assert
        var row = (await AuditRowsAsync()).Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.Outcome, Is.EqualTo("Failure"));
            Assert.That(ReasonCode(row), Is.EqualTo(expectedReason));
            Assert.That(row.Details, Does.Not.Contain(password));
        });
    }

    [Test]
    public async Task Register_AuditUnavailable_ShouldReturnUnavailable_AndCreateNoAccount()
    {
        // Arrange: the transactional Audit writer cannot record anything.
        var audit = new Mock<ITransactionalAuditWriter>();
        audit
            .Setup(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(),
                It.IsAny<System.Data.Common.DbTransaction>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AuditWriteResult.Unavailable());
            using var host = HostWithTransactionalAudit(audit.Object);
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountRegistration>();
        var email = NewEmail();

        // Act
        var result = await service.RegisterAsync(new RegisterAccountCommand(email, StrongPassword, _administratorId));

        // Assert: no record, no account (the insert was rolled back).
        Assert.That(result.Outcome, Is.EqualTo(RegistrationOutcome.Unavailable));
        Assert.That(result.AccountId, Is.Null);
        Assert.That(await CountByEmailAsync(email), Is.EqualTo(0));
        Assert.That(await AuditRowsAsync(), Is.Empty);
    }

    [Test]
    public async Task Register_WithoutAdministrator_ShouldReturnUnavailable_AndCreateNoAccount()
    {
        // Arrange: an account must never be created without an Audit actor.
        var email = NewEmail();
        var service = GetService<IAccountRegistration>();

        // Act
        var result = await service.RegisterAsync(new RegisterAccountCommand(email, StrongPassword, Guid.Empty));

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(RegistrationOutcome.Unavailable));
        Assert.That(await CountByEmailAsync(email), Is.EqualTo(0));
    }

    // ---------- Transaction failure and cancellation ----------

    [Test]
    public async Task Register_CancelledAfterAuditWrite_RollsBackAccountAndAudit()
    {
        // Arrange: perform a real transactional Audit write, then cancel before commit.
        var email = NewEmail();
        using var cancellation = new CancellationTokenSource();
        var realAudit = GetService<ITransactionalAuditWriter>();
        var audit = new Mock<ITransactionalAuditWriter>();
        var auditRecorded = false;

        audit.Setup(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(), It.IsAny<CancellationToken>()))
            .Returns(async (AuditEventDraft draft, AuditContext actor, DbTransaction transaction, CancellationToken ct) =>
            {
                var recorded = await realAudit.WriteAsync(draft, actor, transaction, ct);
                auditRecorded = recorded.IsRecorded;
                cancellation.Cancel();
                return recorded;
            });

            using var host = HostWithTransactionalAudit(audit.Object);
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountRegistration>();

        // Act
        Assert.That(async () => await service.RegisterAsync(
            new RegisterAccountCommand(email, StrongPassword, _administratorId), cancellation.Token),
            Throws.InstanceOf<OperationCanceledException>());

        // Assert
        Assert.That(auditRecorded, Is.True, "The real Audit write must succeed before cancellation.");
        Assert.That(await CountByEmailAsync(email), Is.Zero);
        Assert.That(await AuditRowsAsync(), Is.Empty);
    }

    [Test]
    public async Task Register_PostgresConnectionTerminatedBeforeInsert_ReturnsUnavailableAndStoresNothing()
    {
        // Arrange: terminate the actual PostgreSQL backend on the registration connection.
        var email = NewEmail();
        var terminated = false;
        var interceptor = new Mock<SaveChangesInterceptor> { CallBase = true };
        interceptor.Setup(i => i.SavingChangesAsync(
                It.IsAny<DbContextEventData>(), It.IsAny<InterceptionResult<int>>(), It.IsAny<CancellationToken>()))
            .Returns((DbContextEventData data, InterceptionResult<int> result, CancellationToken ct) =>
                TerminateAsync(data, result, ct));

        async ValueTask<InterceptionResult<int>> TerminateAsync(
            DbContextEventData data, InterceptionResult<int> result, CancellationToken ct)
        {
            if (data.Context is not { } db || !db.ChangeTracker.Entries<UserAccount>().Any(entry =>
                    entry.State == EntityState.Added && entry.Entity.Email == email))
                return result;

            var target = (NpgsqlConnection)db.Database.GetDbConnection();
            await using var control = new NpgsqlConnection(TestDatabaseFixture.ConnectionString);
            await control.OpenAsync(ct);
            await using var command = new NpgsqlCommand("SELECT pg_terminate_backend(@pid)", control);
            command.Parameters.AddWithValue("pid", target.ProcessID);
            terminated = (bool)(await command.ExecuteScalarAsync(ct))!;
            return result;
        }

        using var host = HostWithIdentityInterceptor(interceptor.Object);
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountRegistration>();

        // Act
        var result = await service.RegisterAsync(new RegisterAccountCommand(email, StrongPassword, _administratorId));

        // Assert
        Assert.That(terminated, Is.True, "The PostgreSQL connection must actually be terminated.");
        Assert.That(result.Outcome, Is.EqualTo(RegistrationOutcome.Unavailable));
        Assert.That(result.AccountId, Is.Null);
        Assert.That(await CountByEmailAsync(email), Is.Zero);
        Assert.That(await AuditRowsAsync(), Is.Empty);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public async Task Register_AuditDatabaseFailure_ReturnsUnavailableAndRollsBack(int failureKind)
    {
        // Arrange
        var email = NewEmail();
        var audit = new Mock<ITransactionalAuditWriter>();
        audit.Setup(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(DatabaseFailure(failureKind));
            using var host = HostWithTransactionalAudit(audit.Object);
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountRegistration>();

        // Act
        var result = await service.RegisterAsync(new RegisterAccountCommand(email, StrongPassword, _administratorId));

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(RegistrationOutcome.Unavailable));
        Assert.That(result.AccountId, Is.Null);
        Assert.That(await CountByEmailAsync(email), Is.Zero);
        Assert.That(await AuditRowsAsync(), Is.Empty);
        audit.Verify(writer => writer.WriteAsync(It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(),
            It.IsAny<DbTransaction>(), It.IsAny<CancellationToken>()), Times.Once());
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public async Task Register_RefusalAuditDatabaseFailure_PreservesInvalidInput(int failureKind)
    {
        // Arrange
        var email = NewEmail();
        var audit = new Mock<ITransactionalAuditWriter>();
        audit.Setup(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(DatabaseFailure(failureKind));
            using var host = HostWithTransactionalAudit(audit.Object);
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountRegistration>();

        // Act
        var result = await service.RegisterAsync(new RegisterAccountCommand(email, "short1!A", _administratorId));

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(RegistrationOutcome.InvalidInput));
        Assert.That(result.AccountId, Is.Null);
        Assert.That(await CountByEmailAsync(email), Is.Zero);
        Assert.That(await AuditRowsAsync(), Is.Empty);
        audit.Verify(writer => writer.WriteAsync(It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(),
            It.IsAny<DbTransaction>(), It.IsAny<CancellationToken>()), Times.Once());
    }

    
    [Test]
    public async Task Register_AuditThrowsInvalidOperationWithoutDatabaseCause_PropagatesAndStoresNothing()
    {
        // Arrange: a programming error from the Audit writer, not a database failure.
        var email = NewEmail();
        var audit = new Mock<ITransactionalAuditWriter>();
        audit.Setup(writer => writer.WriteAsync(
                It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Not a database failure"));
        using var host = HostWithTransactionalAudit(audit.Object);
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountRegistration>();

        // Act
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await service.RegisterAsync(new RegisterAccountCommand(email, StrongPassword, _administratorId)));

        // Assert: the error is not hidden as Unavailable, and the uncommitted insert is rolled back.
        Assert.That(thrown!.InnerException, Is.Null);
        Assert.That(await CountByEmailAsync(email), Is.Zero);
        Assert.That(await AuditRowsAsync(), Is.Empty);
    }

    [TestCase("ux_accounts_email", RegistrationOutcome.IdentifierTaken)]
    [TestCase("pk_accounts", RegistrationOutcome.Unavailable)]
    public async Task Register_UniqueViolation_OnlyEmailIndexMeansIdentifierTaken(
        string constraintName, RegistrationOutcome expected)
    {
        // Arrange: inject the PostgreSQL error shape at the actual save boundary.
        var email = NewEmail();
        var injected = false;
        var interceptor = new Mock<SaveChangesInterceptor> { CallBase = true };
        interceptor.Setup(i => i.SavingChangesAsync(
                It.IsAny<DbContextEventData>(), It.IsAny<InterceptionResult<int>>(), It.IsAny<CancellationToken>()))
            .Returns((DbContextEventData data, InterceptionResult<int> result, CancellationToken ct) =>
            {
                if (data.Context!.ChangeTracker.Entries<UserAccount>().Any(entry =>
                    entry.State == EntityState.Added && entry.Entity.Email == email))
                {
                    injected = true;
                    return ValueTask.FromException<InterceptionResult<int>>(new DbUpdateException(
                        "Simulated unique violation", new PostgresException("duplicate key", "ERROR", "ERROR",
                            PostgresErrorCodes.UniqueViolation, constraintName: constraintName)));
                }
                return ValueTask.FromResult(result);
            });
        using var host = HostWithIdentityInterceptor(interceptor.Object);
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IAccountRegistration>();

        // Act
        var result = await service.RegisterAsync(new RegisterAccountCommand(email, StrongPassword, _administratorId));

        // Assert
        Assert.That(injected, Is.True);
        Assert.That(result.Outcome, Is.EqualTo(expected));
        Assert.That(result.AccountId, Is.Null);
        Assert.That(await CountByEmailAsync(email), Is.Zero);
        var rows = await AuditRowsAsync();
        if (expected == RegistrationOutcome.IdentifierTaken)
        {
            var failure = rows.Single();
            Assert.That(failure.Outcome, Is.EqualTo("Failure"));
            Assert.That(ReasonCode(failure), Is.EqualTo("identifier_taken"));
        }
        else
            Assert.That(rows, Is.Empty);
    }

    private static Exception DatabaseFailure(int kind) => kind switch
    {
        0 => new DbUpdateException("Database unavailable"),
        1 => new NpgsqlException("Connection interrupted"),
        2 => new InvalidOperationException("Database operation failed", new NpgsqlException("Connection interrupted")),
        _ => new InvalidOperationException("Database operation failed", new DbUpdateException("Database unavailable"))
    };

    // ---------- Sensitive data ----------

    [Test]
    public void RegisterAccountCommand_ToString_ShouldNotContainThePassword()
    {
        // Arrange
        var command = new RegisterAccountCommand("someone@example.com", StrongPassword, Guid.NewGuid());

        // Act
        var text = command.ToString();

        // Assert
        Assert.That(text, Does.Not.Contain(StrongPassword));
    }

    // ---------- Helpers ----------

    private static string NewEmail() => $"user-{Guid.NewGuid():N}@example.com";

    // Every call gets its own scope (and DbContext), like a separate HTTP request.
    private async Task<RegisterAccountResult> RegisterAsync(string email, string password)
    {
        var service = GetService<IAccountRegistration>();
        return await service.RegisterAsync(new RegisterAccountCommand(email, password, _administratorId));
    }

    private sealed record AuditRow(string Outcome, Guid? ActorId, string? ResourceId, string Details);

    private async Task<List<AuditRow>> AuditRowsAsync()
    {
        await using var connection = new NpgsqlConnection(TestDatabaseFixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT outcome, actor_id, resource_id, details::text FROM audit.audit_events
            WHERE event_type = 'account.created' AND actor_id = @actor
            """, connection);
        command.Parameters.AddWithValue("actor", _administratorId);

        var rows = new List<AuditRow>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new AuditRow(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetGuid(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3)));
        }

        return rows;
    }

    private static string? ReasonCode(AuditRow row)
    {
        using var details = JsonDocument.Parse(row.Details);
        return details.RootElement.TryGetProperty("reasonCode", out var code) ? code.GetString() : null;
    }

    private static Task<int> CountByEmailAsync(string email)
    {
        return UserTestData.CountByEmailAsync(Factory, email);
    }
}