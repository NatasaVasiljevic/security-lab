using System.Security.Cryptography;
using System.Text;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Services.PasswordReset;

namespace Platform.Identity.Tests.Services.PasswordReset;

[TestFixture]
[Category("IDN-04")]
public sealed class ResetTokenGeneratorTests
{
    private const string Base64UrlAlphabet =
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

    private readonly ResetTokenGenerator _generator = new();

    [Test]
    public void GenerateToken_DefaultCall_ReturnsCorrectLength()
    {
        // Act
        string token = _generator.GenerateToken();

        // Assert
        Assert.That(token, Has.Length.EqualTo(43));
    }

    [Test]
    public void GenerateToken_DefaultCall_UsesBase64UrlFormat()
    {
        // Act
        string token = _generator.GenerateToken();

        // Assert
        foreach (char character in token)
        {
            Assert.That(
                Base64UrlAlphabet.Contains(character),
                Is.True);
        }
    }

    [Test]
    public void GenerateToken_RepeatedCalls_ProducesDifferentValues()
    {
        // Arrange
        HashSet<string> tokens = new();

        // Act
        for (int i = 0; i < 1000; i++)
        {
            tokens.Add(_generator.GenerateToken());
        }

        // Assert
        Assert.That(tokens.Count, Is.EqualTo(1000));
    }

    [Test]
    public void GenerateToken_RepeatedCalls_ProducesCanonicalBase64Url()
    {
        // Act
        for (int i = 0; i < 100; i++)
        {
            string token = _generator.GenerateToken();

            int finalValue =
                Base64UrlAlphabet.IndexOf(token[^1]);

            // Assert
            Assert.That(
                finalValue,
                Is.GreaterThanOrEqualTo(0));

            Assert.That(finalValue % 4, Is.Zero);
        }
    }

    [Test]
    public void TryComputeHash_ValidToken_ReturnsSha256Hash()
    {
        // Arrange
        string token = new('A', 43);

        string expectedHash = Convert.ToHexString(
            SHA256.HashData(Encoding.ASCII.GetBytes(token)));

        // Act
        bool result = _generator.TryComputeHash(
            token,
            out string tokenHash);

        // Assert
        Assert.That(result, Is.True);
        Assert.That(tokenHash, Is.EqualTo(expectedHash));
        Assert.That(tokenHash, Has.Length.EqualTo(64));
        Assert.That(tokenHash, Is.Not.EqualTo(token));
    }

    [Test]
    public void TryComputeHash_SameToken_ProducesSameHash()
    {
        // Arrange
        string token = _generator.GenerateToken();

        // Act
        bool firstResult = _generator.TryComputeHash(
            token,
            out string firstHash);

        bool secondResult = _generator.TryComputeHash(
            token,
            out string secondHash);

        // Assert
        Assert.That(firstResult, Is.True);
        Assert.That(secondResult, Is.True);
        Assert.That(firstHash, Is.EqualTo(secondHash));
    }

    [Test]
    public void TryComputeHash_DifferentTokens_ProducesDifferentHashes()
    {
        // Arrange
        string firstToken = new('A', 43);
        string secondToken = new string('A', 42) + "E";

        // Act
        bool firstResult = _generator.TryComputeHash(
            firstToken,
            out string firstHash);

        bool secondResult = _generator.TryComputeHash(
            secondToken,
            out string secondHash);

        // Assert
        Assert.That(firstResult, Is.True);
        Assert.That(secondResult, Is.True);
        Assert.That(firstHash, Is.Not.EqualTo(secondHash));
    }

    [Test]
    public void TryComputeHash_HasherInterface_ReturnsExpectedHash()
    {
        // Arrange
        IPasswordResetTokenHasher hasher = _generator;
        string token = new('A', 43);

        string expectedHash = Convert.ToHexString(
            SHA256.HashData(Encoding.ASCII.GetBytes(token)));

        // Act
        bool result = hasher.TryComputeHash(
            token,
            out string tokenHash);

        // Assert
        Assert.That(result, Is.True);
        Assert.That(tokenHash, Is.EqualTo(expectedHash));
    }

    [Test]
    public void VerifyHash_MatchingToken_ReturnsTrue()
    {
        // Arrange
        string token = _generator.GenerateToken();

        bool created = _generator.TryComputeHash(
            token,
            out string tokenHash);

        Assert.That(created, Is.True);

        // Act
        bool verified = _generator.VerifyHash(
            token,
            tokenHash);

        // Assert
        Assert.That(verified, Is.True);
    }

    [Test]
    public void VerifyHash_DifferentToken_ReturnsFalse()
    {
        // Arrange
        string token = _generator.GenerateToken();

        bool created = _generator.TryComputeHash(
            token,
            out string tokenHash);

        Assert.That(created, Is.True);

        char replacement = token[0] == 'A' ? 'B' : 'A';
        string changedToken = replacement + token[1..];

        // Act
        bool verified = _generator.VerifyHash(
            changedToken,
            tokenHash);

        // Assert
        Assert.That(verified, Is.False);
    }

    [TestCase("")]
    [TestCase("short")]
    [TestCase("   ")]
    public void TryComputeHash_InvalidToken_ReturnsFalse(string token)
    {
        // Act
        bool result = _generator.TryComputeHash(
            token,
            out string tokenHash);

        // Assert
        Assert.That(result, Is.False);
        Assert.That(tokenHash, Is.Empty);
    }

    [TestCase(0)]
    [TestCase(42)]
    [TestCase(44)]
    [TestCase(128)]
    public void TryComputeHash_InvalidLength_ReturnsFalse(int length)
    {
        // Arrange
        string token = new('A', length);

        // Act
        bool result = _generator.TryComputeHash(
            token,
            out string tokenHash);

        // Assert
        Assert.That(result, Is.False);
        Assert.That(tokenHash, Is.Empty);
    }

    [TestCase('+')]
    [TestCase('/')]
    [TestCase('=')]
    [TestCase(' ')]
    [TestCase('\t')]
    [TestCase('\n')]
    [TestCase('\uFF21')]
    public void TryComputeHash_InvalidCharacter_ReturnsFalse(
        char character)
    {
        // Arrange
        string token = character + new string('A', 42);

        // Act
        bool result = _generator.TryComputeHash(
            token,
            out string tokenHash);

        // Assert
        Assert.That(result, Is.False);
        Assert.That(tokenHash, Is.Empty);
    }

    [Test]
    public void TryComputeHash_AllFinalCharacters_EnforcesCanonicalFormat()
    {
        // Arrange
        string prefix = new('A', 42);

        for (int i = 0; i < Base64UrlAlphabet.Length; i++)
        {
            string token = prefix + Base64UrlAlphabet[i];
            bool expected = i % 4 == 0;

            // Act
            bool result = _generator.TryComputeHash(
                token,
                out string tokenHash);

            // Assert
            Assert.That(
                result,
                Is.EqualTo(expected),
                $"Unexpected result for final character '{Base64UrlAlphabet[i]}'");

            if (expected)
            {
                Assert.That(tokenHash, Has.Length.EqualTo(64));
            }
            else
            {
                Assert.That(tokenHash, Is.Empty);
            }
        }
    }

    [TestCase("")]
    [TestCase("invalid")]
    [TestCase("   ")]
    public void VerifyHash_InvalidStoredHash_ReturnsFalse(string hash)
    {
        // Arrange
        string token = _generator.GenerateToken();

        // Act
        bool verified = _generator.VerifyHash(token, hash);

        // Assert
        Assert.That(verified, Is.False);
    }

    [TestCase(63)]
    [TestCase(65)]
    [TestCase(128)]
    public void VerifyHash_InvalidHashLength_ReturnsFalse(int length)
    {
        // Arrange
        string token = _generator.GenerateToken();
        string hash = new('A', length);

        // Act
        bool verified = _generator.VerifyHash(token, hash);

        // Assert
        Assert.That(verified, Is.False);
    }

    [TestCase('G')]
    [TestCase('Z')]
    [TestCase('a')]
    [TestCase('f')]
    [TestCase(' ')]
    [TestCase('\uFF21')]
    public void VerifyHash_InvalidHashCharacter_ReturnsFalse(
        char character)
    {
        // Arrange
        string token = _generator.GenerateToken();
        string hash = new string('A', 63) + character;

        // Act
        bool verified = _generator.VerifyHash(token, hash);

        // Assert
        Assert.That(verified, Is.False);
    }

    [Test]
    public void VerifyHash_InvalidToken_ReturnsFalse()
    {
        // Arrange
        string token = _generator.GenerateToken();

        bool created = _generator.TryComputeHash(
            token,
            out string tokenHash);

        Assert.That(created, Is.True);

        // Act
        bool verified = _generator.VerifyHash(
            "invalid",
            tokenHash);

        // Assert
        Assert.That(verified, Is.False);
    }

    [Test]
    public void VerifyHash_NoncanonicalToken_ReturnsFalse()
    {
        // Arrange
        string noncanonicalToken = new string('A', 42) + "B";

        string matchingHash = Convert.ToHexString(
            SHA256.HashData(
                Encoding.ASCII.GetBytes(noncanonicalToken)));

        // Act
        bool verified = _generator.VerifyHash(
            noncanonicalToken,
            matchingHash);

        // Assert
        Assert.That(verified, Is.False);
    }

    [Test]
    public void VerifyHash_LowercaseMatchingHash_ReturnsFalse()
    {
        // Arrange
        string token = new('A', 43);

        bool created = _generator.TryComputeHash(
            token,
            out string tokenHash);

        Assert.That(created, Is.True);

        string lowercaseHash = tokenHash.ToLowerInvariant();

        // Act
        bool verified = _generator.VerifyHash(
            token,
            lowercaseHash);

        // Assert
        Assert.That(verified, Is.False);
    }
}
