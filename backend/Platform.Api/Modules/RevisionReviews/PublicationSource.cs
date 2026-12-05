using Microsoft.EntityFrameworkCore;
using Platform.Laboratories.Infrastructure.Persistence;

namespace Platform.Api.Modules.RevisionReviews;

// The provider must return the exact, complete bytes validated by REV-02 for this revision.
// Only the server-side adapter may supply content, evaluator validation and laboratory identity.
public interface IPublicationSource
{
    Task<PublicationCandidate?> LoadAndValidateAsync(Guid revisionId, CancellationToken cancellationToken);
}

public sealed record PublicationCandidate(Guid LaboratoryId, byte[] Snapshot, IReadOnlyList<PublicationError> Errors);
public sealed record PublicationError(string Field, string Message);

public sealed class StoredPublicationSource(IDbContextFactory<LaboratoriesDbContext> contexts) : IPublicationSource
{
    // An unreadable store yields no candidate, which the review flow answers with 503 publication_unavailable.
    public async Task<PublicationCandidate?> LoadAndValidateAsync(Guid revisionId, CancellationToken cancellationToken) =>
        await PersistenceOperation.RunAsync(() => LoadCoreAsync(revisionId, cancellationToken), cancellationToken)
            is PersistenceResult<PublicationCandidate?>.Success { Value: var candidate } ? candidate : null;

    private async Task<PublicationCandidate?> LoadCoreAsync(Guid revisionId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var draft = await db.ReviewDefinitions.AsNoTracking()
            .SingleOrDefaultAsync(value => value.RevisionId == revisionId, cancellationToken);
        if (draft is null)
            return null;

        var errors = (await PublicationDefinition.ReadStoredAsync(draft.Content, cancellationToken))?.Validate()
            ?? InvalidDefinition();
        return new PublicationCandidate(draft.LaboratoryId, draft.Content, errors);
    }

    private static PublicationError[] InvalidDefinition() =>
        [new("definition", "The stored definition is invalid.")];
}
