using Platform.Api.Modules.SessionSecurity.LoginHistory;
using Platform.SessionSecurity.Domain;

// IDN-22 TIM 09
namespace Platform.Tests.SessionSecurity.Api;

// `query!` and `FromUtc!` are safe where they are used: each such test checks that TryParse returned true, TryParse
// always sets the query when it does (NotNullWhen(true)), and the test passed a time for the value it reads.
[TestFixture]
public sealed class LoginHistoryRequestParserTests
{
    [Test]
    public void TryParse_WhenAllValuesAreEmpty_ReturnsQueryWithoutValues()
    {
        var parsed = LoginHistoryRequestParser.TryParse(null, "", null, "", null, out var query);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True);
            Assert.That(query!.FromUtc, Is.Null);
            Assert.That(query.ToUtc, Is.Null);
            Assert.That(query.Outcome, Is.Null);
            Assert.That(query.Page, Is.Null);
            Assert.That(query.PageSize, Is.Null);
        });
    }

    [Test]
    public void TryParse_WhenTimeHasZSuffix_ReturnsUtcTime()
    {
        var parsed = LoginHistoryRequestParser.TryParse(
            "2026-11-01T08:30:00Z", "2026-11-10T09:00:00.123Z", null, null, null, out var query);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True);
            Assert.That(query!.FromUtc, Is.EqualTo(new DateTimeOffset(2026, 11, 1, 8, 30, 0, TimeSpan.Zero)));
            Assert.That(query.FromUtc!.Value.Offset, Is.EqualTo(TimeSpan.Zero));
            Assert.That(query.ToUtc, Is.EqualTo(new DateTimeOffset(2026, 11, 10, 9, 0, 0, 123, TimeSpan.Zero)));
        });
    }

    [Test]
    public void TryParse_WhenTimeHasOffset_AdjustsToUtc()
    {
        var parsed = LoginHistoryRequestParser.TryParse(
            "2026-11-10T10:00:00+01:00", null, null, null, null, out var query);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True);
            Assert.That(query!.FromUtc, Is.EqualTo(new DateTimeOffset(2026, 11, 10, 9, 0, 0, TimeSpan.Zero)));
            Assert.That(query.FromUtc!.Value.Offset, Is.EqualTo(TimeSpan.Zero));
        });
    }

    [Test]
    public void TryParse_WhenTimeHasNoOffset_AssumesUtc()
    {
        var parsed = LoginHistoryRequestParser.TryParse("2026-11-10T09:00:00", null, null, null, null, out var query);

        Assert.That(parsed, Is.True);
        Assert.That(query!.FromUtc, Is.EqualTo(new DateTimeOffset(2026, 11, 10, 9, 0, 0, TimeSpan.Zero)));
    }

    [TestCase("succeeded", LoginOutcomeFilter.Succeeded)]
    [TestCase("failed", LoginOutcomeFilter.Failed)]
    public void TryParse_WhenOutcomeIsKnown_ReturnsFilter(string outcome, LoginOutcomeFilter expected)
    {
        var parsed = LoginHistoryRequestParser.TryParse(null, null, outcome, null, null, out var query);

        Assert.That(parsed, Is.True);
        Assert.That(query!.Outcome, Is.EqualTo(expected));
    }

    [Test]
    public void TryParse_WhenPagingHasDigitsOnly_ReturnsNumbers()
    {
        var parsed = LoginHistoryRequestParser.TryParse(null, null, null, "999999", "050", out var query);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True);
            Assert.That(query!.Page, Is.EqualTo(999999));
            Assert.That(query.PageSize, Is.EqualTo(50));
        });
    }

    [TestCase("SUCCEEDED")]
    [TestCase("Succeeded")]
    [TestCase("Failed")]
    [TestCase("success")]
    [TestCase("0")]
    [TestCase(" failed")]
    public void TryParse_WhenOutcomeIsUnknown_Fails(string outcome)
    {
        var parsed = LoginHistoryRequestParser.TryParse(null, null, outcome, null, null, out var query);

        Assert.That(parsed, Is.False);
        Assert.That(query, Is.Null);
    }

    [TestCase("1e3")]
    [TestCase("-1")]
    [TestCase("+1")]
    [TestCase("1000000")]
    [TestCase("1.5")]
    [TestCase("1,000")]
    [TestCase(" 1")]
    [TestCase("abc")]
    [TestCase("0x10")]
    public void TryParse_WhenPageIsNotDigitsOnly_Fails(string page)
    {
        var parsedPage = LoginHistoryRequestParser.TryParse(null, null, null, page, null, out _);
        var parsedPageSize = LoginHistoryRequestParser.TryParse(null, null, null, null, page, out _);

        Assert.That(parsedPage, Is.False);
        Assert.That(parsedPageSize, Is.False);
    }

    [TestCase("yesterday")]
    [TestCase("2026-13-01T00:00:00Z")]
    [TestCase("2026-11-10T25:00:00Z")]
    [TestCase("not a date")]
    public void TryParse_WhenTimeIsText_Fails(string value)
    {
        var parsedFrom = LoginHistoryRequestParser.TryParse(value, null, null, null, null, out _);
        var parsedTo = LoginHistoryRequestParser.TryParse(null, value, null, null, null, out _);

        Assert.That(parsedFrom, Is.False);
        Assert.That(parsedTo, Is.False);
    }

    // Forms a lenient parser would accept, but that are not the documented ISO 8601 date and time.
    [TestCase("00:00")]
    [TestCase("2026-11")]
    [TestCase("2026-11-10")]
    [TestCase("11/10/2026")]
    [TestCase("10.11.2026.")]
    [TestCase("Nov 10")]
    [TestCase("10 Nov 2026 09:00:00Z")]
    [TestCase("2026-11-10 09:00:00Z")]
    [TestCase("2026-11-10T09:00Z")]
    [TestCase("2026-11-10T9:00:00Z")]
    [TestCase("2026-11-10T09:00:00.12345678Z")]
    [TestCase(" 2026-11-10T09:00:00Z")]
    [TestCase("2026-11-10T09:00:00Z ")]
    public void TryParse_WhenTimeIsNotIso8601_Fails(string value)
    {
        var parsedFrom = LoginHistoryRequestParser.TryParse(value, null, null, null, null, out _);
        var parsedTo = LoginHistoryRequestParser.TryParse(null, value, null, null, null, out _);

        Assert.That(parsedFrom, Is.False);
        Assert.That(parsedTo, Is.False);
    }

    [Test]
    public void TryParse_WhenTimeHasSevenFractionalDigitsAndOffset_AdjustsToUtc()
    {
        // The longest accepted form.
        var parsed = LoginHistoryRequestParser.TryParse(
            "2026-11-10T10:00:00.1234567+01:00", null, null, null, null, out var query);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True);
            Assert.That(query!.FromUtc,
                Is.EqualTo(new DateTimeOffset(2026, 11, 10, 9, 0, 0, TimeSpan.Zero).AddTicks(1_234_567)));
            Assert.That(query.FromUtc!.Value.Offset, Is.EqualTo(TimeSpan.Zero));
        });
    }

    [Test]
    public void TryParse_WhenTimeIsLongerThan40Characters_Fails()
    {
        // Refused by length before it is parsed.
        var value = "2026-11-10T09:00:00.123456700000000+00:00";
        Assert.That(value, Has.Length.EqualTo(LoginHistoryRequestParser.MaxTimestampLength + 1));

        var parsed = LoginHistoryRequestParser.TryParse(value, null, null, null, null, out _);

        Assert.That(parsed, Is.False);
    }
}
