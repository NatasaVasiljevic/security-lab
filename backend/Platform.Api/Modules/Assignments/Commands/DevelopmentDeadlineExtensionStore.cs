// ASN-06 TIM 15 (member 1: deadline store), Development only, added by Team 16 with Team 15's consent
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Models;

namespace Platform.Api.Modules.Assignments.Commands;

/// <summary>
/// Development-only, read-only <see cref="IDeadlineExtensionStore"/>: no student has an individual deadline.
/// The ASN-02 list ("Moji zadaci") reads individual deadlines for every assignment; with the always-throwing
/// <see cref="UnavailableDeadlineExtensionStore"/> the whole list answered 503 in Development. Reading now gives
/// "no extension", so the general deadline applies (the earlier one, never a longer deadline than allowed).
/// Saving still fails closed (<see cref="DeadlineSaveOutcome.Failed"/>, 503) until member 1 adds the database
/// store with the transactional audit (D3).
/// Every other environment keeps <see cref="UnavailableDeadlineExtensionStore"/>.
/// </summary>
public sealed class DevelopmentDeadlineExtensionStore : IDeadlineExtensionStore
{
    public ValueTask<StudentDeadlineOverride?> GetAsync(
        Guid assignmentId,
        string studentId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<StudentDeadlineOverride?>(null);
    }

    public ValueTask<DeadlineSaveOutcome> SaveAsync(
        StudentDeadlineOverride deadlineOverride,
        DeadlineExtensionAuditEntry auditEntry,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(DeadlineSaveOutcome.Failed);
}
