using Microsoft.EntityFrameworkCore;
using Npgsql;
using NUnit.Framework;
using Platform.Audit.Application;
using Platform.Audit.Contracts;
using Platform.Audit.Domain;
using Platform.Audit.Infrastructure.Persistence;
using static Platform.Audit.Tests.AuditDraftExamples;

// IDN-22 TIM 09
namespace Platform.Audit.Tests;

// IDN-22 against PostgreSQL: account isolation, inclusive bounds, outcome filter, stable order, paging
// without repetition and the SQL account predicate. Synthetic identifiers and documentation addresses only.
[TestFixture]
[Category("AuditPostgres")]
public sealed class PostgresAccountLoginEventReaderTests
{
    private static readonly Guid AccountA = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000001");
    private static readonly Guid AccountB = Guid.Parse("b2b2b2b2-0000-0000-0000-000000000002");
    private static readonly Guid EmptyAccount = Guid.Parse("c3c3c3c3-0000-0000-0000-000000000003");
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SameTime = Now.AddHours(-1);
    private static readonly DateTimeOffset From = Now.AddDays(-30);
    private const string SourceAddress = "203.0.113.42";

    private readonly string databaseName = "audit_login_test_" + Guid.NewGuid().ToString("N");
    private string? adminConnectionString;
    private DbContextOptions<AuditDbContext> options = null!;
    private bool databaseCreated;

    // Events of A that share one timestamp, written out of id order. Each carries its own documentation
    // address, so the order of a page can be read back: id DESC gives a3, a2, a1.
    private readonly (Guid Id, string SourceAddress)[] sameTimeEvents =
    [
        (Guid.Parse("00000000-0000-0000-0000-0000000000a1"), "203.0.113.1"),
        (Guid.Parse("00000000-0000-0000-0000-0000000000a3"), "203.0.113.3"),
        (Guid.Parse("00000000-0000-0000-0000-0000000000a2"), "203.0.113.2")
    ];

    private readonly List<AuditEvent> accountAEvents = [];
    private Guid eventWithAddress;

    [OneTimeSetUp]
    public async Task CreateDatabaseWithEvents()
    {
        var configured = Environment.GetEnvironmentVariable("AUDIT_TEST_ADMIN_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(configured))
        {
            Assert.Ignore("Set AUDIT_TEST_ADMIN_CONNECTION_STRING to run isolated PostgreSQL tests.");
            return;
        }

        var builder = new NpgsqlConnectionStringBuilder(configured) { Pooling = false };
        adminConnectionString = builder.ConnectionString;
        await using (var connection = new NpgsqlConnection(adminConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", connection);
            await command.ExecuteNonQueryAsync();
            databaseCreated = true;
        }

        builder.Database = databaseName;
        options = new DbContextOptionsBuilder<AuditDbContext>()
            .UseNpgsql(builder.ConnectionString, postgres =>
                postgres.MigrationsHistoryTable("__EFMigrationsHistory", "audit"))
            .Options;
        await using var context = OpenContext();
        await context.Database.MigrateAsync();

        // A: 3 successes at the same time, 6 more one minute apart, one failure with the account,
        // one exactly at the lower bound and one outside the range.
        foreach (var (id, sourceAddress) in sameTimeEvents)
            accountAEvents.Add(LoginWithSourceAddress(id, AccountA, SameTime, sourceAddress));
        for (var minute = 1; minute <= 6; minute++)
            accountAEvents.Add(Login(Guid.NewGuid(), AccountA, SameTime.AddMinutes(-minute)));
        accountAEvents.Add(Login(Guid.NewGuid(), AccountA, Now.AddDays(-2), AuditOutcome.Failure));
        accountAEvents.Add(Login(Guid.NewGuid(), AccountA, From));
        accountAEvents.Add(Login(Guid.NewGuid(), AccountA, From.AddTicks(-10)));

        var store = new PostgresAuditEventStore(context);
        foreach (var record in accountAEvents)
            Assert.That(await store.AppendAsync(record), Is.EqualTo(AuditAppendStatus.Appended));

        // B: same times and outcomes as A, so only the account separates them.
        await store.AppendAsync(Login(Guid.NewGuid(), AccountB, SameTime));
        await store.AppendAsync(Login(Guid.NewGuid(), AccountB, Now.AddDays(-2), AuditOutcome.Failure));

        // A failed login of an unknown account has no resource and belongs to nobody.
        await store.AppendAsync(AuditEventExamples.ValidEvent(Guid.NewGuid(), SameTime,
            new AuditEventDraft(AuditEventTypes.AuthLogin, AuditOutcome.Failure,
                Details: Details(("reasonCode", "invalid_credentials"))),
            AnonymousContext));

        // Another event type on account A is not a login.
        await store.AppendAsync(AuditEventExamples.ValidEvent(Guid.NewGuid(), SameTime,
            new AuditEventDraft(AuditEventTypes.AuthMfaBackupCodesGenerated, AuditOutcome.Success,
                Resource: Account(AccountA)),
            new AuditContext(AuditActor.ForUser(AccountA), CorrelationId)));

        // One success of A carries the client address, as the login writer stores it.
        eventWithAddress = Guid.NewGuid();
        var addressed = LoginWithSourceAddress(eventWithAddress, AccountA, Now.AddDays(-3));
        Assert.That(await store.AppendAsync(addressed), Is.EqualTo(AuditAppendStatus.Appended));
        accountAEvents.Add(addressed);
    }

    [OneTimeTearDown]
    public async Task DropDatabase()
    {
        if (!databaseCreated)
            return;

        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP DATABASE \"{databaseName}\" WITH (FORCE)", connection);
        await command.ExecuteNonQueryAsync();
    }

    [Test]
    public async Task ReadAsync_AccountA_ReturnsOnlyLoginEventsOfA()
    {
        var events = await ReadAsync(AccountA, take: 100);

        var expected = accountAEvents.Where(e => e.OccurredAt >= From && e.OccurredAt <= Now);
        Assert.That(events.Select(e => (e.OccurredAt, e.Outcome)),
            Is.EquivalentTo(expected.Select(e => (e.OccurredAt, e.Outcome))));
    }

    [Test]
    public async Task ReadAsync_AccountB_DoesNotSeeEventsOfAAtTheSameTime()
    {
        var events = await ReadAsync(AccountB, take: 100);

        Assert.That(events, Has.Count.EqualTo(2));
        Assert.That(events.Count(e => e.OccurredAt == SameTime), Is.EqualTo(1));
    }

    [Test]
    public async Task ReadAsync_AccountWithoutEvents_ReturnsEmptyList()
    {
        // #323: a valid read without events is Ok with an empty page, never Invalid.
        var result = await ReadResultAsync(EmptyAccount, From, Now, skip: 0, take: 100);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(AccountLoginEventReadStatus.Ok));
            Assert.That(result.Events, Is.Empty);
        });
    }

    [Test]
    public async Task ReadAsync_FailureWithoutAccount_IsNeverReturned()
    {
        var failures = await ReadAsync(AccountA, AuditOutcome.Failure, take: 100);

        Assert.That(failures, Has.Count.EqualTo(1));
        Assert.That(failures.Single().OccurredAt, Is.EqualTo(Now.AddDays(-2)));
    }

    [Test]
    public async Task ReadAsync_WithSuccessFilter_ReturnsOnlySuccesses()
    {
        var events = await ReadAsync(AccountA, AuditOutcome.Success, take: 100);

        Assert.That(events, Is.Not.Empty);
        Assert.That(events.Select(e => e.Outcome), Is.All.EqualTo(AuditOutcome.Success));
        Assert.That(events.Select(e => e.OccurredAt), Has.No.Member(Now.AddDays(-2)));
    }

    [Test]
    public async Task ReadAsync_BothBoundsAreInclusive()
    {
        var atLowerBound = await ReadAsync(AccountA, from: From, to: From.AddMinutes(1), take: 100);
        var atUpperBound = await ReadAsync(AccountA, from: SameTime.AddMinutes(-1), to: SameTime, take: 100);

        Assert.Multiple(() =>
        {
            Assert.That(atLowerBound.Select(e => e.OccurredAt), Is.EqualTo(new[] { From }));
            Assert.That(atUpperBound.Count(e => e.OccurredAt == SameTime), Is.EqualTo(sameTimeEvents.Length));
        });
    }

    [Test]
    public async Task ReadAsync_WhenRangeHasNonUtcOffset_ReadsTheSameInstants()
    {
        var plusOne = TimeSpan.FromHours(1);

        var utc = await ReadAsync(AccountA, take: 100);
        var withOffset = await ReadAsync(AccountA, from: From.ToOffset(plusOne), to: Now.ToOffset(plusOne), take: 100);

        Assert.That(withOffset.Select(e => e.OccurredAt), Is.EqualTo(utc.Select(e => e.OccurredAt)));
    }

    [Test]
    public async Task ReadAsync_SortsByTimeDescending()
    {
        var events = await ReadAsync(AccountA, take: 100);

        Assert.That(events.Select(e => e.OccurredAt), Is.Ordered.Descending);
        Assert.That(events.Select(e => e.OccurredAt.Offset), Is.All.EqualTo(TimeSpan.Zero));
    }

    [Test]
    public async Task ReadAsync_PagesHaveNoGapOrOverlap()
    {
        var all = await ReadAsync(AccountA, take: 100);
        var seen = new List<AccountLoginEvent>();

        // A page of 2 splits the three events that share one timestamp; whole events are compared, so the
        // address tells them apart.
        for (var skip = 0; skip < all.Count; skip += 2)
            seen.AddRange(await ReadAsync(AccountA, skip: skip, take: 2));

        Assert.That(seen, Is.EqualTo(all));
        Assert.That(await ReadAsync(AccountA, skip: all.Count, take: 2), Is.Empty);
    }

    [Test]
    public async Task ReadAsync_SameTime_PagesByIdDescending()
    {
        var firstPage = await ReadAsync(AccountA, from: SameTime, to: SameTime, skip: 0, take: 2);
        var secondPage = await ReadAsync(AccountA, from: SameTime, to: SameTime, skip: 2, take: 2);

        Assert.Multiple(() =>
        {
            Assert.That(firstPage.Select(e => e.SourceAddress), Is.EqualTo(new[] { "203.0.113.3", "203.0.113.2" }));
            Assert.That(secondPage.Select(e => e.SourceAddress), Is.EqualTo(new[] { "203.0.113.1" }));
        });
    }

    [Test]
    public async Task ReadAsync_WhenEventHasSourceAddress_ReturnsIt()
    {
        var events = await ReadAsync(AccountA, from: Now.AddDays(-3), to: Now.AddDays(-3), take: 10);

        Assert.That(events.Single().SourceAddress, Is.EqualTo(SourceAddress));
    }

    [Test]
    public async Task ReadAsync_WhenEventHasNoSourceAddress_ReturnsNull()
    {
        var oneMinuteEarlier = SameTime.AddMinutes(-1);
        var events = await ReadAsync(AccountA, from: oneMinuteEarlier, to: oneMinuteEarlier, take: 10);

        Assert.That(events.Single().SourceAddress, Is.Null);
    }

    [Test]
    public void ToString_DoesNotContainSourceAddress()
    {
        var loginEvent = new AccountLoginEvent(Now, AuditOutcome.Success, SourceAddress);

        Assert.That(loginEvent.ToString(), Does.Not.Contain(SourceAddress));
    }

    [Test]
    public async Task Sql_AlwaysFiltersByAccountTypeAndTimeBeforePaging()
    {
        await using var context = OpenContext();

        var sql = PostgresAccountLoginEventReader
            .BuildQuery(context, AccountA, From, Now, AuditOutcome.Failure, 20, 10)
            .ToQueryString();

        Assert.Multiple(() =>
        {
            Assert.That(sql, Does.Contain("a.event_type = 'auth.login'"));
            Assert.That(sql, Does.Contain("a.resource_type = 'Account'"));
            Assert.That(sql, Does.Contain("a.resource_id = @"));
            Assert.That(sql, Does.Contain("a.occurred_at >= @").And.Contain("a.occurred_at <= @"));
            Assert.That(sql, Does.Contain("a.outcome = @"));
            Assert.That(sql, Does.Contain("ORDER BY a.occurred_at DESC, a.id DESC"));
            Assert.That(sql, Does.Contain("LIMIT @").And.Contain("OFFSET @"));
            Assert.That(sql.IndexOf("resource_id", StringComparison.Ordinal),
                Is.LessThan(sql.IndexOf("ORDER BY", StringComparison.Ordinal)));
        });
    }

    [Test]
    public async Task ReadAsync_WithEmptyAccount_ReturnsInvalid()
    {
        var result = await ReadResultAsync(Guid.Empty, From, Now, skip: 0, take: 10);

        AssertInvalid(result);
    }

    [TestCase(0, 0)]
    [TestCase(0, -1)]
    [TestCase(-1, 10)]
    [TestCase(0, IAccountLoginEventReader.MaxTake + 1)]
    public async Task ReadAsync_WithInvalidPaging_ReturnsInvalid(int skip, int take)
    {
        var result = await ReadResultAsync(AccountA, From, Now, skip, take);

        AssertInvalid(result);
    }

    // #326: the largest allowed page is still a valid read.
    [Test]
    public async Task ReadAsync_WithMaxTake_ReturnsOk()
    {
        var result = await ReadResultAsync(AccountA, From, Now, 0, IAccountLoginEventReader.MaxTake);

        Assert.That(result.Status, Is.EqualTo(AccountLoginEventReadStatus.Ok));
    }

    [Test]
    public async Task ReadAsync_WhenFromIsAfterTo_ReturnsInvalid()
    {
        var result = await ReadResultAsync(AccountA, Now, From, skip: 0, take: 10);

        AssertInvalid(result);
    }

    [Test]
    public void ReadResult_OkWithoutEvents_IsInvalid()
    {
        AssertInvalid(AccountLoginEventReadResult.Ok(null));
    }

    // The database keeps details as a JSON object (ck_audit_events_details_object), so a broken row cannot be
    // stored; the mapping is checked directly.
    [TestCase("null")]
    [TestCase("[]")]
    [TestCase("\"text\"")]
    [TestCase("42")]
    public void ToEvents_WhenDetailsAreNotJsonObject_SkipsThatRecord(string brokenDetails)
    {
        var rows = new[]
        {
            new PostgresAccountLoginEventReader.LoginEventRow(SameTime, AuditOutcome.Success, "{}"),
            new PostgresAccountLoginEventReader.LoginEventRow(SameTime.AddMinutes(-1), AuditOutcome.Failure, brokenDetails),
            new PostgresAccountLoginEventReader.LoginEventRow(SameTime.AddMinutes(-2), AuditOutcome.Success,
                $"{{\"sourceAddress\":\"{SourceAddress}\"}}")
        };

        var events = PostgresAccountLoginEventReader.ToEvents(rows);

        Assert.That(events, Is.EqualTo(new[]
        {
            new AccountLoginEvent(SameTime, AuditOutcome.Success, null),
            new AccountLoginEvent(SameTime.AddMinutes(-2), AuditOutcome.Success, SourceAddress)
        }));
    }

    [Test]
    public void ToEvents_WhenSourceAddressIsNotText_ReturnsNull()
    {
        var rows = new[]
        {
            new PostgresAccountLoginEventReader.LoginEventRow(SameTime, AuditOutcome.Success, "{\"sourceAddress\":42}")
        };

        var events = PostgresAccountLoginEventReader.ToEvents(rows);

        Assert.That(events.Single().SourceAddress, Is.Null);
    }

    private async Task<IReadOnlyList<AccountLoginEvent>> ReadAsync(
        Guid accountId, AuditOutcome? outcome = null, DateTimeOffset? from = null, DateTimeOffset? to = null,
        int skip = 0, int take = 10)
    {
        var result = await ReadResultAsync(accountId, from ?? From, to ?? Now, skip, take, outcome);

        Assert.That(result.Status, Is.EqualTo(AccountLoginEventReadStatus.Ok));
        return result.Events;
    }

    private async Task<AccountLoginEventReadResult> ReadResultAsync(
        Guid accountId, DateTimeOffset from, DateTimeOffset to, int skip, int take, AuditOutcome? outcome = null)
    {
        await using var context = OpenContext();
        return await new PostgresAccountLoginEventReader(context)
            .ReadAsync(accountId, from, to, outcome, skip, take);
    }

    private static void AssertInvalid(AccountLoginEventReadResult result) =>
        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(AccountLoginEventReadStatus.Invalid));
            Assert.That(result.Events, Is.Empty);
        });

    private static AuditEvent Login(Guid id, Guid accountId, DateTimeOffset occurredAt,
        AuditOutcome outcome = AuditOutcome.Success) =>
        AuditEventExamples.ValidEvent(id, occurredAt,
            new AuditEventDraft(AuditEventTypes.AuthLogin, outcome, Resource: Account(accountId),
                Details: outcome == AuditOutcome.Failure ? Details(("reasonCode", "invalid_credentials")) : null),
            new AuditContext(AuditActor.ForUser(accountId), CorrelationId));

    private static AuditEvent LoginWithSourceAddress(Guid id, Guid accountId, DateTimeOffset occurredAt,
        string sourceAddress = SourceAddress) =>
        AuditEventExamples.ValidEvent(id, occurredAt,
            new AuditEventDraft(AuditEventTypes.AuthLogin, AuditOutcome.Success, Resource: Account(accountId),
                Details: Details(("sourceAddress", sourceAddress))),
            new AuditContext(AuditActor.ForUser(accountId), CorrelationId));

    private static AuditResourceRef Account(Guid accountId) => new(AuditResourceTypes.Account, accountId.ToString());

    private AuditDbContext OpenContext() => new(options);
}
