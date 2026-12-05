using Platform.Assignments.Domain.Models;

namespace Platform.Assignments.Contracts;

// ASN-06 TIM 15
public enum DeadlineSaveOutcome
{
    /// <summary>The deadline and its audit entry were both stored.</summary>
    Saved = 1,

    /// <summary>The stored deadline is no longer the one the caller read; nothing was stored.</summary>
    Conflict = 2,

    /// <summary>The deadline and audit entry could not both be stored; nothing was stored.</summary>
    Failed = 3
}

public interface IDeadlineExtensionStore
{
    ValueTask<StudentDeadlineOverride?> GetAsync(
        Guid assignmentId,
        string studentId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the individual deadline and its audit entry as one unit: both or neither
    /// (one transaction, or the change plus an outbox entry; Audit decision D3).
    /// It returns <see cref="DeadlineSaveOutcome.Conflict"/> when the deadline that is stored now
    /// is not <see cref="StudentDeadlineOverride.PreviousDueAtUtc"/>, so a concurrent change is never
    /// overwritten silently, and <see cref="DeadlineSaveOutcome.Failed"/> when it cannot store both.
    /// It reports these outcomes as a value and does not throw for them.
    /// </summary>
    ValueTask<DeadlineSaveOutcome> SaveAsync(
        StudentDeadlineOverride deadlineOverride,
        DeadlineExtensionAuditEntry auditEntry,
        CancellationToken cancellationToken = default);
}
