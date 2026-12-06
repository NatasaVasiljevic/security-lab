using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;

namespace Laboratories.Tests;

[TestFixture]
public sealed class LabTitleSearchTests
{
    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("\t")]
    public void TryCreateKey_WhenQueryIsMissingOrBlank_Rejects(string? query)
    {
        Assert.That(LabTitleSearch.TryCreateKey(query, out string? key), Is.False);
        Assert.That(key, Is.Null);
    }

    [TestCase("a\nb")]
    [TestCase("a\rb")]
    [TestCase("a\0b")]
    [TestCase("a\u001bb")]
    [TestCase("rbac\t")]
    public void TryCreateKey_WhenQueryContainsControlCharacters_Rejects(string query)
    {
        Assert.That(LabTitleSearch.TryCreateKey(query, out _), Is.False);
    }

    [Test]
    public void TryCreateKey_WhenQueryIsLongerThanLongestTitle_Rejects()
    {
        string query = new('a', Laboratory.MaxTitleLength + 1);

        Assert.That(LabTitleSearch.TryCreateKey(query, out _), Is.False);
    }

    [Test]
    public void TryCreateKey_AtMaximumLengthAfterTrim_Accepts()
    {
        string query = "  " + new string('a', LabTitleSearch.MaxQueryLength) + "  ";

        Assert.That(LabTitleSearch.TryCreateKey(query, out string? key), Is.True);
        Assert.That(key, Has.Length.EqualTo(LabTitleSearch.MaxQueryLength));
    }

    [TestCase("RBAC", "rbac")]
    [TestCase("  Kontrola   pristupa  ", "kontrola pristupa")]
    [TestCase("Šifrovanje", "sifrovanje")]
    [TestCase("ČĆŽŠĐ čćžšđ", "cczsd cczsd")]
    [TestCase("' OR '1'='1", "' or '1'='1")]
    public void TryCreateKey_NormalizesCaseDiacriticsAndSpaces(string query, string expectedKey)
    {
        Assert.That(LabTitleSearch.TryCreateKey(query, out string? key), Is.True);
        Assert.That(key, Is.EqualTo(expectedKey));
    }

    [Test]
    public void TryFold_TreatsQueryAndTitleTheSameWay()
    {
        Assert.That(LabTitleSearch.TryFold("Ključevi i šifre", out var title), Is.True);
        Assert.That(LabTitleSearch.TryFold("KLJUCEVI I SIFRE", out var query), Is.True);
        Assert.That(title, Is.EqualTo(query));
    }

    [Test]
    public void TryFoldAndTryCreateKey_ReturnFailureForInvalidText()
    {
        foreach (string? text in new[] { null, new string((char)0xD800, 1), "\uFFFE" })
        {
            Assert.That(LabTitleSearch.TryFold(text, out _), Is.False);
            Assert.That(LabTitleSearch.TryCreateKey(text, out _), Is.False);
        }
    }
}
