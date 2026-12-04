using System.Collections.Frozen;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;

namespace Platform.Membership.Tests.Testing;

/// <summary>
/// ACC-07: test dvojnik skladišta delegacija. Oponaša pravila iz EfDelegationStore
/// (bez audit zapisa nema promene). Pravu bazu proverava DelegationPostgresTests,
/// a nedostupnu bazu DelegationUnavailableDatabaseTests (pravi EfDelegationStore, bez izuzetaka).
/// </summary>
internal sealed class InMemoryDelegationStore : IDelegationStore
{
    private readonly object gate = new();
    private readonly List<CourseDelegation> delegations = [];

    /// <summary>Simulira da Audit nije mogao da sačuva zapis.</summary>
    public bool SimulateAuditFailure { get; set; }

    /// <summary>Simulira nedostupnu bazu: svaka operacija vraća Unavailable, kao EfDelegationStore kad baza ne radi.</summary>
    public bool SimulateUnavailable { get; set; }

    /// <summary>Simulira grešku baze koja nije nedostupnost (npr. 42703): svaka operacija vraća Failed.</summary>
    public bool SimulateFailure { get; set; }

    /// <summary>Svaki sačuvan audit zapis: tip događaja, delegacija i akter.</summary>
    public List<(string EventType, CourseDelegation Delegation, AuditContext Context)> Audits { get; } = [];

    public IReadOnlyList<CourseDelegation> All
    {
        get
        {
            lock (gate)
            {
                return delegations.ToList();
            }
        }
    }

    /// <summary>Upis bez audita, samo za pripremu testa.</summary>
    public void Seed(CourseDelegation delegation)
    {
        lock (gate)
        {
            delegations.Add(delegation);
        }
    }

    public ValueTask<ReadResult<CourseDelegation>> FindAsync(
        Guid courseId, Guid delegationId, CancellationToken cancellationToken = default) =>
        Read(() =>
        {
            var delegation = delegations.SingleOrDefault(d => d.Id == delegationId && d.CourseId == courseId);
            return delegation is null
                ? ReadResult<CourseDelegation>.NotFound
                : ReadResult<CourseDelegation>.Found(delegation);
        });

    public ValueTask<ReadResult<IReadOnlyList<CourseDelegation>>> ListForCourseAsync(
        Guid courseId, CancellationToken cancellationToken = default) =>
        Read(() => ReadResult<IReadOnlyList<CourseDelegation>>.Found(
            delegations
                .Where(d => d.CourseId == courseId)
                .OrderByDescending(d => d.GrantedAt)
                .ToList()));

    public ValueTask<ReadResult<IReadOnlySet<string>>> ActiveActionsAsync(
        Guid courseId, Guid granteeId, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        Read(() => ReadResult<IReadOnlySet<string>>.Found(
            delegations
                .Where(d => d.CourseId == courseId && d.GranteeId == granteeId && d.GrantsAccessAt(now))
                .Select(d => d.Action)
                .ToFrozenSet(StringComparer.Ordinal)));

    public ValueTask<AddDelegationResult> AddAsync(
        CourseDelegation delegation, AuditContext auditContext, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (SimulateUnavailable || SimulateFailure)
            {
                return ValueTask.FromResult(
                    SimulateUnavailable ? AddDelegationResult.Unavailable : AddDelegationResult.Failed);
            }

            // Kao EfDelegationStore: ista radnja istom asistentu u kursu ne sme biti aktivna dvaput.
            if (delegations.Any(d => d.CourseId == delegation.CourseId
                                     && d.GranteeId == delegation.GranteeId
                                     && string.Equals(d.Action, delegation.Action, StringComparison.Ordinal)
                                     && d.IsActiveAt(delegation.GrantedAt)))
            {
                return ValueTask.FromResult(AddDelegationResult.AlreadyActive);
            }

            if (SimulateAuditFailure)
            {
                return ValueTask.FromResult(AddDelegationResult.AuditUnavailable);
            }

            delegations.Add(delegation);
            Audits.Add((AuditEventTypes.CourseDelegationGranted, delegation, auditContext));
            return ValueTask.FromResult(AddDelegationResult.Added);
        }
    }

    public ValueTask<RevokeDelegationResult> RevokeAsync(
        Guid courseId,
        Guid delegationId,
        Guid revokedBy,
        DateTimeOffset now,
        AuditContext auditContext,
        CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (SimulateUnavailable || SimulateFailure)
            {
                return ValueTask.FromResult(
                    SimulateUnavailable ? RevokeDelegationResult.Unavailable : RevokeDelegationResult.Failed);
            }

            var delegation = delegations.SingleOrDefault(d => d.Id == delegationId && d.CourseId == courseId);
            if (delegation is null)
            {
                return ValueTask.FromResult(RevokeDelegationResult.NotFound);
            }

            if (!delegation.IsActiveAt(now))
            {
                return ValueTask.FromResult(RevokeDelegationResult.NotActive);
            }

            if (SimulateAuditFailure)
            {
                return ValueTask.FromResult(RevokeDelegationResult.AuditUnavailable);
            }

            delegation.Revoke(revokedBy, now);
            Audits.Add((AuditEventTypes.CourseDelegationRevoked, delegation, auditContext));
            return ValueTask.FromResult(RevokeDelegationResult.Revoked);
        }
    }

    public ValueTask<ReadResult<IReadOnlyList<CourseDelegation>>> ExpiredWithoutRecordAsync(
        DateTimeOffset now, int maxCount, CancellationToken cancellationToken = default) =>
        Read(() => ReadResult<IReadOnlyList<CourseDelegation>>.Found(
            delegations
                .Where(d => d.StateAt(now) == DelegationState.Expired && d.ExpiryRecordedAt is null)
                .OrderBy(d => d.ExpiresAt)
                .Take(maxCount)
                .ToList()));

    public ValueTask<RecordExpiryResult> RecordExpiryAsync(
        Guid delegationId,
        DateTimeOffset now,
        AuditContext auditContext,
        CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (SimulateUnavailable || SimulateFailure)
            {
                return ValueTask.FromResult(
                    SimulateUnavailable ? RecordExpiryResult.Unavailable : RecordExpiryResult.Failed);
            }

            var delegation = delegations.SingleOrDefault(d => d.Id == delegationId);
            if (delegation is null
                || delegation.StateAt(now) != DelegationState.Expired
                || delegation.ExpiryRecordedAt is not null)
            {
                return ValueTask.FromResult(RecordExpiryResult.NotPending);
            }

            if (SimulateAuditFailure)
            {
                return ValueTask.FromResult(RecordExpiryResult.AuditUnavailable);
            }

            delegation.MarkExpiryRecorded(now);
            Audits.Add((AuditEventTypes.CourseDelegationExpired, delegation, auditContext));
            return ValueTask.FromResult(RecordExpiryResult.Recorded);
        }
    }

    // Čitanje kao u EfDelegationStore: kad "baza ne radi", Unavailable ili Failed umesto izuzetka.
    private ValueTask<ReadResult<T>> Read<T>(Func<ReadResult<T>> read) where T : notnull
    {
        if (SimulateUnavailable)
        {
            return ValueTask.FromResult(ReadResult<T>.Unavailable);
        }

        if (SimulateFailure)
        {
            return ValueTask.FromResult(ReadResult<T>.Failed);
        }

        lock (gate)
        {
            return ValueTask.FromResult(read());
        }
    }
}
