using Platform.Audit.Application;
using Platform.Audit.Contracts;
using Platform.Identity.Models.Audit;
using Platform.Identity.Services.Audit;

namespace Platform.Identity.Tests.Services.Audit;

[TestFixture]
[Category("IDN-05")]
public sealed class AccountLockoutAuditMapperTests
{
    private static readonly Guid EventId = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly Guid AccountId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset Started = new(2026, 12, 4, 11, 0, 0, TimeSpan.FromHours(1));
    private const string Correlation = "server-lockout-431";

    [TestCase(0L, "2026-12-04T10:00:00Z")]
    [TestCase(1_234_567L, "2026-12-04T10:00:00.1234567Z")]
    public void Create_ConfirmedFacts_MapsStableServiceEventAndUtcTimes(long ticks, string expectedStart)
    {
        // Arrange
        var start = Started.AddTicks(ticks);

        // Act
        var result = AccountLockoutAuditMapper.Create(EventId, AccountId, Correlation, start, Started.AddMinutes(15));

        // Assert
        Assert.That(result, Is.TypeOf<AuditMappingResult<AccountLockoutAuditMessage>.Success>());
        var message = ((AuditMappingResult<AccountLockoutAuditMessage>.Success)result).Value;
        Assert.Multiple(() =>
        {
            Assert.That(message.Draft.EventType, Is.EqualTo(AuditEventTypes.AccountLocked));
            Assert.That(message.Draft.EventId, Is.EqualTo(EventId));
            Assert.That(message.Draft.Outcome, Is.EqualTo(AuditOutcome.Success));
            Assert.That(message.Draft.CourseId, Is.Null);
            Assert.That(message.Draft.Resource, Is.EqualTo(new AuditResourceRef(AuditResourceTypes.Account, AccountId.ToString("D"))));
            Assert.That(message.Draft.Details, Is.EquivalentTo(new Dictionary<string, string>
            {
                ["lockoutKind"] = "password", ["lockoutStartedAt"] = expectedStart, ["lockoutEnd"] = "2026-12-04T10:15:00Z"
            }));
            Assert.That(message.Context, Is.EqualTo(new AuditContext(
                AuditActor.ForService(IdentityAuditPrincipal.ServiceActorId), Correlation)));
            Assert.That(new AuditDraftValidator().Validate(message.Draft, message.Context), Is.EqualTo(AuditRejectionCode.None));
        });
    }

    [TestCase(false, AuditRejectionCode.EventIdConflict)]
    [TestCase(true, AuditRejectionCode.InvalidResource)]
    public void Create_EmptyPersistedIdentifier_ReturnsFailure(bool emptyAccount, AuditRejectionCode expected)
    {
        // Arrange
        var eventId = emptyAccount ? EventId : Guid.Empty;
        var accountId = emptyAccount ? Guid.Empty : AccountId;

        // Act
        var result = AccountLockoutAuditMapper.Create(eventId, accountId, Correlation, Started, Started.AddMinutes(15));

        // Assert
        Assert.That(result, Is.EqualTo(new AuditMappingResult<AccountLockoutAuditMessage>.Failure(expected)));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("has space")]
    [TestCase("server-lockout\n")]
    public void Create_InvalidSavedCorrelation_ReturnsFailureWithoutGeneratingReplacement(string? correlation)
    {
        // Arrange
        var start = Started;

        // Act
        var result = AccountLockoutAuditMapper.Create(EventId, AccountId, correlation, start, start.AddMinutes(15));

        // Assert
        Assert.That(result, Is.EqualTo(new AuditMappingResult<AccountLockoutAuditMessage>.Failure(AuditRejectionCode.InvalidContext)));
    }

    [TestCase(0)]
    [TestCase(-1)]
    public void Create_NonPositiveLockoutInterval_ReturnsFailure(int minutes)
    {
        // Arrange
        var end = Started.AddMinutes(minutes);

        // Act
        var result = AccountLockoutAuditMapper.Create(EventId, AccountId, Correlation, Started, end);

        // Assert
        Assert.That(result, Is.EqualTo(new AuditMappingResult<AccountLockoutAuditMessage>.Failure(AuditRejectionCode.InvalidDetailValue)));
    }

    [Test]
    public void Create_ReplayedPersistedFacts_ReproducesTheSameAuditContent()
    {
        // Arrange
        var first = (AuditMappingResult<AccountLockoutAuditMessage>.Success)AccountLockoutAuditMapper.Create(
            EventId, AccountId, Correlation, Started, Started.AddMinutes(15));

        // Act
        var retry = (AuditMappingResult<AccountLockoutAuditMessage>.Success)AccountLockoutAuditMapper.Create(
            EventId, AccountId, Correlation, Started.ToUniversalTime(), Started.AddMinutes(15).ToUniversalTime());

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(retry.Value.Draft.EventId, Is.EqualTo(first.Value.Draft.EventId));
            Assert.That(retry.Value.Draft.Resource, Is.EqualTo(first.Value.Draft.Resource));
            Assert.That(retry.Value.Draft.Details, Is.EquivalentTo(first.Value.Draft.Details!));
            Assert.That(retry.Value.Context, Is.EqualTo(first.Value.Context));
        });
    }

    private static IEnumerable<TestCaseData> Correlations()
    {
        foreach (var value in new string?[] { null, "", "a", "A0-_.z", new('a', 64), new('a', 65),
                     "has space", "server\n", "server\r\n", "user@example.com", "č", "server\t", "server/1" })
            yield return new TestCaseData(value);
    }

    [TestCaseSource(nameof(Correlations))]
    public void Create_CorrelationBoundary_MatchesSharedValidator(string? correlation)
    {
        // Arrange
        var valid = (AuditMappingResult<AccountLockoutAuditMessage>.Success)AccountLockoutAuditMapper.Create(
            EventId, AccountId, Correlation, Started, Started.AddMinutes(15));
        var context = valid.Value.Context with { CorrelationId = correlation! };

        // Act
        var mapped = AccountLockoutAuditMapper.Create(EventId, AccountId, correlation, Started, Started.AddMinutes(15));
        var validated = new AuditDraftValidator().Validate(valid.Value.Draft, context);

        // Assert
        Assert.That(mapped is AuditMappingResult<AccountLockoutAuditMessage>.Success,
            Is.EqualTo(validated == AuditRejectionCode.None));
        if (mapped is AuditMappingResult<AccountLockoutAuditMessage>.Failure failure)
            Assert.That(failure.Reason, Is.EqualTo(validated));
    }
}
