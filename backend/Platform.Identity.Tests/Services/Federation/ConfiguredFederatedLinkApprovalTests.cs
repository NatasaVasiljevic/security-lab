using Microsoft.Extensions.Configuration;
using Platform.Identity.Enums;
using Platform.Identity.Options.Federation;
using Platform.Identity.Services.Federation;

namespace Platform.Identity.Tests.Services.Federation;

[TestFixture]
[Category("IDN-08")]
public sealed class ConfiguredFederatedLinkApprovalTests
{
    private const string Issuer = "https://idp.example.test/realms/security-lab";
    private const string Subject = "3f6c0a52-7d1e-4b8a-9c2f-000000000001";

    private static readonly Guid AccountId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    [Test]
    public void AllowsFirstLink_Student_WithoutApproval_IsAllowed()
    {
        // Arrange
        var approval = ApprovalWith();

        // Act
        var allowed = approval.AllowsFirstLink(AccountId, AccountRole.Student, Issuer, Subject);

        // Assert
        Assert.That(allowed, Is.True);
    }

    [TestCase(AccountRole.Teacher)]
    [TestCase(AccountRole.Administrator)]
    public void AllowsFirstLink_PrivilegedRole_WithoutApproval_IsRefused(AccountRole role)
    {
        // Arrange
        var approval = ApprovalWith();

        // Act
        var allowed = approval.AllowsFirstLink(AccountId, role, Issuer, Subject);

        // Assert
        Assert.That(allowed, Is.False);
    }

    [Test]
    public void AllowsFirstLink_UnknownFutureRole_WithoutApproval_IsRefused()
    {
        // Arrange: a role added to the enum later is privileged until the rule says otherwise (fail closed).
        var approval = ApprovalWith();
        var futureRole = (AccountRole)99;

        // Act
        var allowed = approval.AllowsFirstLink(AccountId, futureRole, Issuer, Subject);

        // Assert
        Assert.That(allowed, Is.False);
    }

    [TestCase(AccountRole.Teacher)]
    [TestCase(AccountRole.Administrator)]
    public void AllowsFirstLink_PrivilegedRole_WithExactApproval_IsAllowed(AccountRole role)
    {
        // Arrange
        var approval = ApprovalWith(Link(AccountId, Issuer, Subject));

        // Act
        var allowed = approval.AllowsFirstLink(AccountId, role, Issuer, Subject);

        // Assert
        Assert.That(allowed, Is.True);
    }

    [Test]
    public void AllowsFirstLink_ApprovalForAnotherAccount_IsRefused()
    {
        // Arrange
        var approval = ApprovalWith(Link(Guid.NewGuid(), Issuer, Subject));

        // Act
        var allowed = approval.AllowsFirstLink(AccountId, AccountRole.Teacher, Issuer, Subject);

        // Assert
        Assert.That(allowed, Is.False);
    }

    [TestCase("https://other-idp.example.test", Subject)]
    [TestCase(Issuer, "another-subject")]
    [TestCase(Issuer, "3F6C0A52-7D1E-4B8A-9C2F-000000000001")]
    public void AllowsFirstLink_DifferentOrMiscasedIssuerOrSubject_IsRefused(string issuer, string subject)
    {
        // Arrange
        var approval = ApprovalWith(Link(AccountId, Issuer, Subject));

        // Act
        var allowed = approval.AllowsFirstLink(AccountId, AccountRole.Administrator, issuer, subject);

        // Assert
        Assert.That(allowed, Is.False);
    }

    [Test]
    public void AllowsFirstLink_StudentListedInAdminAccountIds_WithoutApproval_IsRefused()
    {
        // Arrange: IDN-01 and Membership grant administrator rights from Identity:AdminAccountIds, not from the role.
        var approval = ApprovalWith(adminAccountIds: [AccountId.ToString("D")]);

        // Act
        var allowed = approval.AllowsFirstLink(AccountId, AccountRole.Student, Issuer, Subject);

        // Assert
        Assert.That(allowed, Is.False);
    }

    [Test]
    public void AllowsFirstLink_StudentListedInAdminAccountIds_WithExactApproval_IsAllowed()
    {
        // Arrange
        var approval = ApprovalWith(
            adminAccountIds: [AccountId.ToString("D")],
            links: [Link(AccountId, Issuer, Subject)]);

        // Act
        var allowed = approval.AllowsFirstLink(AccountId, AccountRole.Student, Issuer, Subject);

        // Assert
        Assert.That(allowed, Is.True);
    }

    [Test]
    public void AllowsFirstLink_StudentNotListedInAdminAccountIds_WithoutApproval_IsAllowed()
    {
        // Arrange
        var approval = ApprovalWith(adminAccountIds: [Guid.NewGuid().ToString("D"), "not-a-guid"]);

        // Act
        var allowed = approval.AllowsFirstLink(AccountId, AccountRole.Student, Issuer, Subject);

        // Assert
        Assert.That(allowed, Is.True);
    }

    private static ConfiguredFederatedLinkApproval ApprovalWith(params ApprovedExternalLink[] links) =>
        ApprovalWith(adminAccountIds: [], links: links);

    private static ConfiguredFederatedLinkApproval ApprovalWith(
        string[] adminAccountIds,
        params ApprovedExternalLink[] links)
    {
        var settings = adminAccountIds
            .Select((id, index) => new KeyValuePair<string, string?>($"Identity:AdminAccountIds:{index}", id));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        return new ConfiguredFederatedLinkApproval(
            Microsoft.Extensions.Options.Options.Create(
                new FederatedLinkApprovalOptions { ApprovedLinks = [.. links] }),
            configuration);
    }

    private static ApprovedExternalLink Link(Guid accountId, string issuer, string subject) =>
        new() { AccountId = accountId, Issuer = issuer, Subject = subject };
}