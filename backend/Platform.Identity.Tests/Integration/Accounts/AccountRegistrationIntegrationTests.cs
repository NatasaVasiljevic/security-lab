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
/// </summary>
[TestFixture, NonParallelizable, Category("IDN-01")]
public sealed class AccountRegistrationIntegrationTests : IntegrationTestBase
{
    private const string StrongPassword = "Str0ng-Password!2026";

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
    }

    // ---------- Sensitive data ----------

    [Test]
    public void RegisterAccountCommand_ToString_ShouldNotContainThePassword()
    {
        // Arrange
        var command = new RegisterAccountCommand("someone@example.com", StrongPassword);

        // Act
        var text = command.ToString();

        // Assert
        Assert.That(text, Does.Not.Contain(StrongPassword));
    }

    // ---------- Helpers ----------

    private static string NewEmail() => $"user-{Guid.NewGuid():N}@example.com";

    // Every call gets its own scope (and DbContext), like a separate HTTP request.
    private static async Task<RegisterAccountResult> RegisterAsync(string email, string password)
    {
        var service = GetService<IAccountRegistration>();
        return await service.RegisterAsync(new RegisterAccountCommand(email, password));
    }

    private static Task<int> CountByEmailAsync(string email)
    {
        return UserTestData.CountByEmailAsync(Factory, email);
    }
}