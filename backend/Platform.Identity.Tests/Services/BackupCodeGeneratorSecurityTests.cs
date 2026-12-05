using NUnit.Framework;
using Platform.Identity.Services;

namespace Platform.Identity.Tests.Services;

[TestFixture]
[Category("IDN-09")]
public sealed class BackupCodeGeneratorSecurityTests
{
    private readonly BackupCodeGenerator _generator = new();

    private const string ValidCode =
        "01234567-89ABCDEF-01234567-89ABCDEF";

    private const string ExpectedHash =
        "322E41ED2D5B6FC8F208B085EBBDFDC8F7623717DFFE603DADC058D00E84D027";

    [TestCase("01234567-89ABCDEF-01234567-89ABCDEF")]
    [TestCase("01234567-89abcdef-01234567-89abcdef")]
    [TestCase("01234567-89AbCdEf-01234567-89aBcDeF")]
    public void TryComputeHash_KnownVector_ShouldMatchExpectedHash(
        string code)
    {
        bool result = _generator.TryComputeHash(
            code,
            out string codeHash);

        Assert.That(result, Is.True);
        Assert.That(codeHash, Is.EqualTo(ExpectedHash));
    }

    [TestCase('\u0000')]
    [TestCase('\u0009')]
    [TestCase('\u000A')]
    [TestCase('\u000D')]
    [TestCase('\u0020')]
    [TestCase('\u007F')]
    [TestCase('\u00A0')]
    [TestCase('\u0301')]
    [TestCase('\u0660')]
    [TestCase('\u200B')]
    [TestCase('\u202E')]
    [TestCase('\uFF10')]
    [TestCase('\uFF21')]
    [TestCase('\uFEFF')]
    public void TryComputeHash_NonAsciiHexCharacter_ShouldRejectCode(
        char invalidCharacter)
    {
        char[] characters = ValidCode.ToCharArray();

        characters[0] = invalidCharacter;

        string invalidCode = new(characters);

        bool result = _generator.TryComputeHash(
            invalidCode,
            out string codeHash);

        Assert.That(result, Is.False);
        Assert.That(codeHash, Is.Empty);
    }

    [TestCase(8)]
    [TestCase(17)]
    [TestCase(26)]
    public void TryComputeHash_UnicodeSeparator_ShouldRejectCode(
        int position)
    {
        char[] characters = ValidCode.ToCharArray();

        characters[position] = '\u2010';

        string invalidCode = new(characters);

        bool result = _generator.TryComputeHash(
            invalidCode,
            out string codeHash);

        Assert.That(result, Is.False);
        Assert.That(codeHash, Is.Empty);
    }

    [Test]
    public void TryComputeHash_EachPositionCorrupted_ShouldRejectCode()
    {
        for (int index = 0; index < ValidCode.Length; index++)
        {
            char[] characters = ValidCode.ToCharArray();

            characters[index] = 'G';

            string invalidCode = new(characters);

            bool result = _generator.TryComputeHash(
                invalidCode,
                out string codeHash);

            Assert.That(
                result,
                Is.False,
                $"Unexpected acceptance at position {index}.");

            Assert.That(codeHash, Is.Empty);
        }
    }

    [Test]
    public void VerifyHash_EachHexPositionModified_ShouldRejectCode()
    {
        for (int index = 0; index < ValidCode.Length; index++)
        {
            if (ValidCode[index] == '-')
            {
                continue;
            }

            char[] characters = ValidCode.ToCharArray();

            characters[index] =
                characters[index] == '0' ? '1' : '0';

            string modifiedCode = new(characters);

            bool result = _generator.VerifyHash(
                modifiedCode,
                ExpectedHash);

            Assert.That(
                result,
                Is.False,
                $"Unexpected verification at position {index}.");
        }
    }

    [Test]
    public void VerifyHash_EachHashPositionModified_ShouldRejectHash()
    {
        for (int index = 0; index < ExpectedHash.Length; index++)
        {
            char[] characters = ExpectedHash.ToCharArray();

            characters[index] =
                characters[index] == '0' ? '1' : '0';

            string modifiedHash = new(characters);

            bool result = _generator.VerifyHash(
                ValidCode,
                modifiedHash);

            Assert.That(
                result,
                Is.False,
                $"Unexpected hash acceptance at position {index}.");
        }
    }

    [TestCase('\u0000')]
    [TestCase('\u0020')]
    [TestCase('\u200B')]
    [TestCase('\uFF10')]
    [TestCase('\uFF21')]
    public void VerifyHash_InvalidHashCharacter_ShouldRejectHash(
        char invalidCharacter)
    {
        char[] characters = ExpectedHash.ToCharArray();

        characters[0] = invalidCharacter;

        string invalidHash = new(characters);

        bool result = _generator.VerifyHash(
            ValidCode,
            invalidHash);

        Assert.That(result, Is.False);
    }

    [TestCase("01234567-89ABCDEF-01234567-89ABCDEF")]
    [TestCase("01234567-89abcdef-01234567-89abcdef")]
    [TestCase("01234567-89AbCdEf-01234567-89aBcDeF")]
    public void VerifyHash_EquivalentLetterCase_ShouldAcceptCode(
        string code)
    {
        bool result = _generator.VerifyHash(
            code,
            ExpectedHash);

        Assert.That(result, Is.True);
    }

    [Test]
    public void TryComputeHash_InvalidCodeAfterSuccess_ShouldClearOutput()
    {
        bool firstResult = _generator.TryComputeHash(
            ValidCode,
            out string codeHash);

        Assert.That(firstResult, Is.True);
        Assert.That(codeHash, Is.EqualTo(ExpectedHash));

        bool secondResult = _generator.TryComputeHash(
            "invalid",
            out codeHash);

        Assert.That(secondResult, Is.False);
        Assert.That(codeHash, Is.Empty);
    }

    [Test]
    public void GenerateCode_GeneratedValues_ShouldSupportHashVerification()
    {
        for (int index = 0; index < 100; index++)
        {
            string code = _generator.GenerateCode();

            bool computed = _generator.TryComputeHash(
                code,
                out string codeHash);

            Assert.That(computed, Is.True);
            Assert.That(codeHash, Has.Length.EqualTo(64));

            bool verified = _generator.VerifyHash(
                code,
                codeHash);

            Assert.That(verified, Is.True);
        }
    }
}