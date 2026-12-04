using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using Platform.Identity.Composition;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Federation;
using Platform.Identity.Options.Federation;
using Platform.Identity.Services.Federation;

namespace Platform.Identity.Tests.Options;

// IDN-08: AddIdentityModule registers the approval rule, binds Identity:Federation:ApprovedLinks and stops the
// start on an invalid list. Same pattern as SessionOptionsTests and MfaLockoutOptionsTests; no database needed.
[TestFixture]
[Category("IDN-08")]
public sealed class FederatedLinkApprovalRegistrationTests
{
    private const string Issuer = "https://idp.example.test/realms/security-lab";
    private const string Subject = "3f6c0a52-7d1e-4b8a-9c2f-000000000001";
    private const string AccountId = "44444444-4444-4444-4444-444444444444";

    [Test]
    public void AddIdentityModule_WithoutApprovedLinks_StartsAndRegistersTheConfiguredRule()
    {
        // Arrange
        using var provider = Build(new Dictionary<string, string?>());

        // Act
        var validate = () => provider.GetRequiredService<IStartupValidator>().Validate();
        var approval = provider.GetRequiredService<IFederatedLinkApproval>();

        // Assert
        Assert.That(validate, Throws.Nothing);
        Assert.That(approval, Is.InstanceOf<ConfiguredFederatedLinkApproval>());
    }

    [Test]
    public void AddIdentityModule_WithApprovedLink_BindsItAndAllowsTheFirstLink()
    {
        // Arrange
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Identity:Federation:ApprovedLinks:0:AccountId"] = AccountId,
            ["Identity:Federation:ApprovedLinks:0:Issuer"] = Issuer,
            ["Identity:Federation:ApprovedLinks:0:Subject"] = Subject
        });

        // Act
        var link = provider.GetRequiredService<IOptions<FederatedLinkApprovalOptions>>().Value.ApprovedLinks.Single();
        var allowed = provider.GetRequiredService<IFederatedLinkApproval>()
            .AllowsFirstLink(Guid.Parse(AccountId), AccountRole.Teacher, Issuer, Subject);

        // Assert
        Assert.That(link.AccountId, Is.EqualTo(Guid.Parse(AccountId)));
        Assert.That(link.Issuer, Is.EqualTo(Issuer));
        Assert.That(link.Subject, Is.EqualTo(Subject));
        Assert.That(allowed, Is.True);
    }

    [Test]
    public void AddIdentityModule_AccountInAdminAccountIds_RefusesItsFirstLinkEvenAsStudent()
    {
        // Arrange
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Identity:AdminAccountIds:0"] = AccountId
        });

        // Act
        var allowed = provider.GetRequiredService<IFederatedLinkApproval>()
            .AllowsFirstLink(Guid.Parse(AccountId), AccountRole.Student, Issuer, Subject);

        // Assert
        Assert.That(allowed, Is.False);
    }

    [TestCase("00000000-0000-0000-0000-000000000000", Issuer, Subject)]
    [TestCase(AccountId, "", Subject)]
    [TestCase(AccountId, Issuer, "")]
    public void AddIdentityModule_WithInvalidApprovedLink_FailsStartupValidation(
        string accountId,
        string issuer,
        string subject)
    {
        // Arrange
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Identity:Federation:ApprovedLinks:0:AccountId"] = accountId,
            ["Identity:Federation:ApprovedLinks:0:Issuer"] = issuer,
            ["Identity:Federation:ApprovedLinks:0:Subject"] = subject
        });

        // Act
        var validate = () => provider.GetRequiredService<IStartupValidator>().Validate();

        // Assert
        Assert.That(validate, Throws.TypeOf<OptionsValidationException>()
            .With.Message.Contains(FederatedLinkApprovalOptions.Section));
    }

    [Test]
    public void AddIdentityModule_WithTheSameIdentityApprovedTwice_FailsStartupValidation()
    {
        // Arrange
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Identity:Federation:ApprovedLinks:0:AccountId"] = AccountId,
            ["Identity:Federation:ApprovedLinks:0:Issuer"] = Issuer,
            ["Identity:Federation:ApprovedLinks:0:Subject"] = Subject,
            ["Identity:Federation:ApprovedLinks:1:AccountId"] = "55555555-5555-5555-5555-555555555555",
            ["Identity:Federation:ApprovedLinks:1:Issuer"] = Issuer,
            ["Identity:Federation:ApprovedLinks:1:Subject"] = Subject
        });

        // Act
        var validate = () => provider.GetRequiredService<IStartupValidator>().Validate();

        // Assert
        Assert.That(validate, Throws.TypeOf<OptionsValidationException>()
            .With.Message.Contains(FederatedLinkApprovalOptions.Section));
    }

    private static ServiceProvider Build(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(value => value.EnvironmentName).Returns(Environments.Development);
        services.AddSingleton(environment.Object);
        services.AddIdentityModule(configuration);
        return services.BuildServiceProvider();
    }
}