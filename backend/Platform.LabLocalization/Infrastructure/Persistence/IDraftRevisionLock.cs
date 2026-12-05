using System.Data.Common;

namespace Platform.LabLocalization.Infrastructure.Persistence;

/// <summary>
/// Locks the revision inside the transaction that stores a translation and reports whether it is still a draft.
/// The lock conflicts with the lock REV takes when it publishes, so publication and a translation cannot overtake
/// each other: a translation is stored only while the revision is a draft at commit time.
/// The implementation knows the REV schema; this module does not.
/// </summary>
public interface IDraftRevisionLock
{
    Task<bool> LockIfDraftAsync(DbConnection connection, DbTransaction transaction, Guid revisionId, CancellationToken ct);
}
