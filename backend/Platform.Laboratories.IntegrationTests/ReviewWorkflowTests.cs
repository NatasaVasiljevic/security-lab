using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.RevisionReviews;
using Platform.Identity.Interfaces.Accounts;
using Platform.Laboratories.Domain.Enums;
using Platform.Laboratories.Infrastructure.Persistence;

namespace Platform.Laboratories.IntegrationTests;

public partial class PublicationDatabaseTests
{
    [Test]
    public async Task Approve_ConcurrentRetry_PublishesOneSnapshotAndOneDecision()
    {
        var (id, _) = await SeedReview();
        var actor = Guid.NewGuid();
        var lab = Guid.NewGuid();
        var source = new SnapshotSource(new PublicationCandidate(lab, "abc"u8.ToArray(), []));
        var service = CreateWorkflow(source);
        var command = new ReviewCommand("approve", 2, ValidHash, "approve-1", null);

        var results = await Task.WhenAll(Apply(service, id, actor, command), Apply(service, id, actor, command));
        Assert.That(results.Select(Status), Is.All.EqualTo(200));

        var conflict = await Apply(service, id, actor, command with { Hash = new string('f', 64) });
        Assert.That(Status(conflict), Is.EqualTo(409));

        await using var reader = CreateContext();
        var receipt = await reader.ReviewOperations.SingleAsync(value => value.RevisionId == id);
        var revision = await reader.LabRevisions.SingleAsync(value => value.Id == id);
        var decisions = await reader.RevisionDecisions.CountAsync(value => value.RevisionId == id);
        Assert.Multiple(() =>
        {
            Assert.That(revision.Status, Is.EqualTo(LabRevisionStatus.Published));
            Assert.That(revision.RowVersion, Is.EqualTo(3));
            Assert.That(receipt.Snapshot, Is.EqualTo("abc"u8.ToArray()));
            Assert.That(receipt.Number, Is.EqualTo(1));
            Assert.That(decisions, Is.EqualTo(1));
        });
    }

    [TestCase(true, 422)]
    [TestCase(false, 409)]
    public async Task Approve_InvalidOrChangedSnapshot_DoesNotPublish(bool invalid, int expectedStatus)
    {
        var (id, _) = await SeedReview();
        var source = new SnapshotSource(new PublicationCandidate(Guid.NewGuid(), "different"u8.ToArray(),
            invalid ? [new PublicationError("evaluator", "Incomplete evaluator")] : []));
        var result = await Apply(CreateWorkflow(source), id, Guid.NewGuid(),
            new ReviewCommand("approve", 2, ValidHash, "approve-2", null));

        await using var reader = CreateContext();
        var revision = await reader.LabRevisions.SingleAsync(value => value.Id == id);
        Assert.That(Status(result), Is.EqualTo(expectedStatus));
        Assert.That(revision.Status, Is.EqualTo(LabRevisionStatus.InReview));
        Assert.That(await reader.ReviewOperations.AnyAsync(value => value.RevisionId == id), Is.False);
        Assert.That(await reader.RevisionDecisions.AnyAsync(value => value.RevisionId == id), Is.False);
    }

    [Test]
    public async Task ReturnThenSubmit_KeepsCommentAndRejectsStaleRetryWithNewKey()
    {
        var (id, author) = await SeedReview();
        var reviewer = Guid.NewGuid();
        var service = CreateWorkflow(new SnapshotSource(null));
        var returned = new ReviewCommand("return", 2, ValidHash, "return-1", "Popravi šemu");
        Assert.That(Status(await Apply(service, id, reviewer, returned)), Is.EqualTo(200));
        Assert.That(Status(await Apply(service, id, author,
            new ReviewCommand("submit", 3, ValidHash, "submit-1", null))), Is.EqualTo(200));
        Assert.That(Status(await Apply(service, id, reviewer, returned with { Key = "stale" })), Is.EqualTo(409));

        await using var reader = CreateContext();
        var history = await reader.ReviewOperations.Where(value => value.RevisionId == id).OrderBy(value => value.Version).ToListAsync();
        Assert.That(history.Select(value => value.Action), Is.EqualTo(new[] { "return", "submit" }));
        Assert.That(history[0].Comment, Is.EqualTo("Popravi šemu"));
    }

    [Test]
    public async Task ApproveWithComment_StoresCommentAndShowsItInDecisionHistory()
    {
        var (id, _) = await SeedReview();
        var reviewer = Guid.NewGuid();
        var source = new SnapshotSource(new PublicationCandidate(Guid.NewGuid(), "abc"u8.ToArray(), []));
        var service = CreateWorkflow(source);
        Assert.That(Status(await Apply(service, id, reviewer,
            new ReviewCommand("approve", 2, ValidHash, "approve-comment", "Sve je u redu"))), Is.EqualTo(200));

        await using var reader = CreateContext();
        var receipt = await reader.ReviewOperations.SingleAsync(value => value.RevisionId == id);
        var result = await service.GetAsync(id, new SubjectRef(reviewer.ToString(), AccountState.Active), "test", default);
        var decision = ((ReviewDetail)((IValueHttpResult)result).Value!).Decisions.Single();
        Assert.Multiple(() =>
        {
            Assert.That(receipt.Comment, Is.EqualTo("Sve je u redu"));
            Assert.That(decision.Type, Is.EqualTo("Approved"));
            Assert.That(decision.Comment, Is.EqualTo("Sve je u redu"));
            Assert.That(decision.RevisionNumber, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Detail_EmailLookupFails_FallsBackToIdsInsteadOfFailing()
    {
        var (id, author) = await SeedReview();
        var reviewer = Guid.NewGuid();
        var service = CreateWorkflow(new SnapshotSource(null), new FailingEmails());
        Assert.That(Status(await Apply(service, id, reviewer,
            new ReviewCommand("return", 2, ValidHash, "return-failing-email", "Popravi šemu"))), Is.EqualTo(200));

        var result = await service.GetAsync(id, new SubjectRef(reviewer.ToString(), AccountState.Active), "test", default);
        var detail = (ReviewDetail)((IValueHttpResult)result).Value!;
        Assert.Multiple(() =>
        {
            Assert.That(detail.Author.DisplayName, Is.EqualTo(author.ToString()));
            Assert.That(detail.Decisions.Single().Actor.DisplayName, Is.EqualTo(reviewer.ToString()));
        });
    }

    [Test]
    public async Task CorruptStoredDefinition_RejectsApproveAndHidesPreview()
    {
        var (id, _) = await SeedReview();
        await using (var writer = CreateContext())
        {
            writer.ReviewDefinitions.Add(new ReviewDefinition(id, Guid.NewGuid(), "{not json"u8.ToArray(), DateTimeOffset.UtcNow));
            await writer.SaveChangesAsync();
        }
        var reviewer = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<LaboratoriesDbContext>()
            .UseNpgsql(database.GetConnectionString()).Options;
        var service = CreateWorkflow(new StoredPublicationSource(new ReviewContextFactory(options)));

        var approve = await Apply(service, id, reviewer, new ReviewCommand("approve", 2, ValidHash, "approve-corrupt", null));
        var detail = (ReviewDetail)((IValueHttpResult)await service.GetAsync(id,
            new SubjectRef(reviewer.ToString(), AccountState.Active), "test", default)).Value!;

        await using var reader = CreateContext();
        Assert.Multiple(() =>
        {
            Assert.That(Status(approve), Is.EqualTo(422));
            Assert.That(detail.Preview, Is.Null);
            Assert.That(detail.Status, Is.EqualTo(nameof(LabRevisionStatus.InReview)));
        });
        Assert.That(await reader.ReviewOperations.AnyAsync(value => value.RevisionId == id), Is.False);
    }

    [Test]
    public async Task Detail_ShowsAccountEmailsAndFallsBackToIdForUnknownAccount()
    {
        var (id, author) = await SeedReview();
        var reviewer = Guid.NewGuid();
        var emails = new FixedEmails(new Dictionary<Guid, string> { [author] = "autor@example.test" });
        var service = CreateWorkflow(new SnapshotSource(null), emails);
        Assert.That(Status(await Apply(service, id, reviewer,
            new ReviewCommand("return", 2, ValidHash, "return-email", "Popravi šemu"))), Is.EqualTo(200));

        var result = await service.GetAsync(id, new SubjectRef(reviewer.ToString(), AccountState.Active), "test", default);
        var detail = (ReviewDetail)((IValueHttpResult)result).Value!;
        Assert.Multiple(() =>
        {
            Assert.That(detail.Author.DisplayName, Is.EqualTo("autor@example.test"));
            Assert.That(detail.Decisions.Single().Actor.DisplayName, Is.EqualTo(reviewer.ToString()));
        });
    }

    [Test]
    public async Task ResponseFailsAfterCommit_RetryWithSameKeyReturnsStoredDecision()
    {
        var (id, author) = await SeedReview();
        var reviewer = Guid.NewGuid();
        var service = CreateWorkflow(new SnapshotSource(null));
        Assert.That(Status(await Apply(service, id, reviewer,
            new ReviewCommand("return", 2, ValidHash, "return-before-commit-test", "Popravi šemu"))), Is.EqualTo(200));

        // After the submit is committed, the response lists the actions for the revision in review.
        // The "revision.return" check is made only there, so it fails after the commit.
        var submit = new ReviewCommand("submit", 3, ValidHash, "submit-after-commit", null);
        var failing = CreateWorkflow(new SnapshotSource(null), access: new FailingAfterCommitAccess("revision.return"));
        Assert.That(Status(await Apply(failing, id, author, submit)), Is.EqualTo(500));

        await using (var reader = CreateContext())
        {
            var revision = await reader.LabRevisions.SingleAsync(value => value.Id == id);
            Assert.That(revision.Status, Is.EqualTo(LabRevisionStatus.InReview), "the decision is committed");
        }

        var retry = await Apply(service, id, author, submit);
        var stale = await Apply(service, id, author, submit with { Key = "submit-new-key" });

        await using var check = CreateContext();
        var submits = await check.ReviewOperations.CountAsync(value => value.RevisionId == id && value.Action == "submit");
        Assert.Multiple(() =>
        {
            Assert.That(Status(retry), Is.EqualTo(200));
            Assert.That(((ReviewDetail)((IValueHttpResult)retry).Value!).Status, Is.EqualTo("InReview"));
            Assert.That(Status(stale), Is.EqualTo(409));
            Assert.That(submits, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task UnavailableDatabase_EveryEntryPointReturnsStorageFailure()
    {
        var service = CreateWorkflow(new SnapshotSource(null), connectionString: UnreachableDatabase);
        var reviewer = Guid.NewGuid();
        var subject = new SubjectRef(reviewer.ToString(), AccountState.Active);

        var results = new[]
        {
            await service.GetAsync(Guid.NewGuid(), subject, "test", default),
            await service.ListAsync(null, reviewer, subject, true, "test", default),
            await Apply(service, Guid.NewGuid(), reviewer, new ReviewCommand("approve", 2, ValidHash, "down-1", null))
        };

        Assert.That(results.Select(Status), Is.All.EqualTo(500));
    }

    [Test]
    public async Task UnavailableDatabase_PublicationSourceReturnsNoCandidate()
    {
        var options = new DbContextOptionsBuilder<LaboratoriesDbContext>().UseNpgsql(UnreachableDatabase).Options;
        var source = new StoredPublicationSource(new ReviewContextFactory(options));

        Assert.That(await source.LoadAndValidateAsync(Guid.NewGuid(), default), Is.Null);
    }

    // Nothing listens on port 1; the short timeout keeps the test fast.
    private const string UnreachableDatabase =
        "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=1;Pooling=false";

    private ReviewService CreateWorkflow(IPublicationSource source, IAccountEmailReader? emails = null,
        string? connectionString = null, IAccessDecision? access = null)
    {
        var options = new DbContextOptionsBuilder<LaboratoriesDbContext>()
            .UseNpgsql(connectionString ?? database.GetConnectionString()).Options;
        return new ReviewService(new ReviewContextFactory(options), access ?? new AllowReviewAccess(), source, TimeProvider.System,
            new Platform.Audit.Composition.PostgresTransactionalAuditWriter(TimeProvider.System),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ReviewService>.Instance, emails);
    }

    private static Task<IResult> Apply(ReviewService service, Guid id, Guid actor, ReviewCommand command) =>
        service.ApplyAsync(id, actor, new SubjectRef(actor.ToString(), AccountState.Active), command, "test", default);

    private static int? Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode;

    private sealed class FixedEmails(IReadOnlyDictionary<Guid, string> emails) : IAccountEmailReader
    {
        public Task<IReadOnlyDictionary<Guid, string>> FindEmailsAsync(IReadOnlyCollection<Guid> accountIds,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(
                accountIds.Where(emails.ContainsKey).ToDictionary(id => id, id => emails[id]));
    }

    /// <summary>An Identity reader whose task faults, like an unavailable database.</summary>
    private sealed class FailingEmails : IAccountEmailReader
    {
        public async Task<IReadOnlyDictionary<Guid, string>> FindEmailsAsync(IReadOnlyCollection<Guid> accountIds,
            CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            return new Dictionary<Guid, string> { [Guid.Empty] = int.Parse("identity-unavailable").ToString() };
        }
    }

    private sealed class SnapshotSource(PublicationCandidate? candidate) : IPublicationSource
    {
        public Task<PublicationCandidate?> LoadAndValidateAsync(Guid revisionId, CancellationToken cancellationToken) =>
            Task.FromResult(candidate);
    }

    /// <summary>Allows everything except one action, whose task faults, like an unavailable Access store.</summary>
    private sealed class FailingAfterCommitAccess(string failingAction) : IAccessDecision
    {
        public async ValueTask<AccessDecision> DecideAsync(AccessRequest request, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (request.Action == failingAction)
                _ = int.Parse("access-unavailable");
            return AccessDecision.Allow("test", request.CorrelationId);
        }
    }

    private sealed class AllowReviewAccess : IAccessDecision
    {
        public ValueTask<AccessDecision> DecideAsync(AccessRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(AccessDecision.Allow("test", request.CorrelationId));
    }
}
