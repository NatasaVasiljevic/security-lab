using Platform.Api.Modules.RevisionReviews;

namespace Laboratories.Tests;

public sealed class ReviewCommandTests
{
    private const string Hash = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

    [TestCase("return", " ")]
    [TestCase("return", null)]
    [TestCase("submit", "unexpected")]
    [TestCase("submit", " ")]
    [TestCase("archive", null)]
    public void Parse_RejectsInvalidActionOrComment(string action, string? comment) =>
        Assert.That(ReviewCommand.Parse(action, new ReviewBody("2", Hash, comment), "request-1"), Is.Null);

    [TestCase("0")]
    [TestCase("-1")]
    [TestCase("9223372036854775808")]
    public void Parse_RejectsInvalidVersion(string version) =>
        Assert.That(ReviewCommand.Parse("submit", new ReviewBody(version, Hash, null), "request-1"), Is.Null);

    [Test]
    public void Parse_NormalizesReturnCommentWithoutLosingVersionPrecision()
    {
        var command = ReviewCommand.Parse("return", new ReviewBody("9007199254740993", Hash, "  Popravi šemu  "), "request-1");

        Assert.That(command, Is.EqualTo(new ReviewCommand("return", 9007199254740993L, Hash, "request-1", "Popravi šemu")));
    }

    [Test]
    public void Parse_KeepsOptionalApproveJustification()
    {
        var command = ReviewCommand.Parse("approve", new ReviewBody("2", Hash, "  Sve je u redu  "), "request-1");

        Assert.That(command, Is.EqualTo(new ReviewCommand("approve", 2, Hash, "request-1", "Sve je u redu")));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void Parse_TreatsMissingOrBlankApproveJustificationAsNone(string? comment) =>
        Assert.That(ReviewCommand.Parse("approve", new ReviewBody("2", Hash, comment), "request-1"),
            Is.EqualTo(new ReviewCommand("approve", 2, Hash, "request-1", null)));

    [TestCase("approve")]
    [TestCase("return")]
    public void Parse_LimitsCommentTo1000Characters(string action)
    {
        Assert.That(ReviewCommand.Parse(action, new ReviewBody("2", Hash, new string('a', 1000)), "request-1"), Is.Not.Null);
        Assert.That(ReviewCommand.Parse(action, new ReviewBody("2", Hash, new string('a', 1001)), "request-1"), Is.Null);
    }
}
