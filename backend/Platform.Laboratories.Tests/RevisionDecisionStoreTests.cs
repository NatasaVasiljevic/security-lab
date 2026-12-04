using Microsoft.EntityFrameworkCore;
using Platform.Laboratories.Domain.Contracts;
using Platform.Laboratories.Domain.Enums;
using Platform.Laboratories.Infrastructure.Persistence;

namespace Platform.Laboratories.Tests;

public class RevisionDecisionStoreTests
{
    [Test]
    public async Task InvalidRequest_ReturnsInvalidInputBeforeOpeningContext()
    {
        var factory = new RecordingContextFactory();
        var store = new RevisionDecisionStore(factory, TimeProvider.System);

        var result = await store.SaveDecisionAsync(ValidRequest() with { RevisionId = Guid.Empty });

        Assert.That(result, Is.EqualTo(new DecisionSaveResult.Failure(RevisionChangeOutcome.InvalidInput)));
        Assert.That(factory.Calls, Is.Zero);
    }

    [Test]
    public async Task PreCanceledRequest_ReturnsCanceledBeforeOpeningContext()
    {
        var factory = new RecordingContextFactory();
        var store = new RevisionDecisionStore(factory, TimeProvider.System);

        var result = await store.SaveDecisionAsync(ValidRequest(), new CancellationToken(canceled: true));

        Assert.That(result, Is.EqualTo(new DecisionSaveResult.Failure(RevisionChangeOutcome.OperationCanceled)));
        Assert.That(factory.Calls, Is.Zero);
    }

    [Test]
    public async Task MissingDatabaseConfiguration_ReturnsStorageFailure()
    {
        var factory = new RecordingContextFactory();
        var store = new RevisionDecisionStore(factory, TimeProvider.System);

        var result = await store.SaveDecisionAsync(ValidRequest());

        Assert.That(result, Is.EqualTo(new DecisionSaveResult.Failure(RevisionChangeOutcome.StorageFailure)));
        Assert.That(factory.Calls, Is.EqualTo(1));
    }

    private static RevisionDecisionRequest ValidRequest() => new(
        Guid.NewGuid(), Guid.NewGuid(), 2, new string('a', 64), RevisionReviewDecision.Approved);

    private sealed class RecordingContextFactory : IDbContextFactory<LaboratoriesDbContext>
    {
        public int Calls { get; private set; }

        public LaboratoriesDbContext CreateDbContext()
        {
            Calls++;
            return new LaboratoriesDbContext(new DbContextOptionsBuilder<LaboratoriesDbContext>()
                .UseNpgsql().Options);
        }
    }
}
