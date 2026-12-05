using Platform.Identity.Models.Credentials;

namespace Platform.Identity.Tests.Models.Credentials;

[TestFixture]
public class VerifiedCredentialStampTests
{
    private const string Hash = "$2a$11$verified-hash-value";

    [Test]
    public void Matches_SameAccountAndSameHash_ReturnsTrue()
    {
        Guid accountId = Guid.NewGuid();

        Assert.That(VerifiedCredentialStamp.From(accountId, Hash).Matches(accountId, Hash), Is.True);
    }

    [Test]
    public void Matches_ChangedHash_ReturnsFalse()
    {
        Guid accountId = Guid.NewGuid();

        Assert.That(
            VerifiedCredentialStamp.From(accountId, Hash).Matches(accountId, "$2a$11$another-hash-value"), Is.False);
    }

    [Test]
    public void Matches_StampOfAnotherAccount_ReturnsFalse()
    {
        Assert.That(VerifiedCredentialStamp.From(Guid.NewGuid(), Hash).Matches(Guid.NewGuid(), Hash), Is.False);
    }

    [Test]
    public void Matches_AccountWithoutPassword_ReturnsFalse()
    {
        Guid accountId = Guid.NewGuid();

        Assert.That(VerifiedCredentialStamp.From(accountId, Hash).Matches(accountId, null), Is.False);
    }

    [Test]
    public void ToString_DoesNotContainTheHashOrTheAccount()
    {
        Guid accountId = Guid.NewGuid();
        string text = VerifiedCredentialStamp.From(accountId, Hash).ToString();

        Assert.That(text, Does.Not.Contain(Hash));
        Assert.That(text, Does.Not.Contain(accountId.ToString()));
    }
}
