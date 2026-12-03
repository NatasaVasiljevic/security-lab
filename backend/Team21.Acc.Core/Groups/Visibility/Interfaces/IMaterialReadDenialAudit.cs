using Team21.Acc.Core.Common;

namespace Team21.Acc.Core.Groups.Visibility.Interfaces;

/// <summary>
/// Records a confirmed material Read denial once, after central Access allowed the request.
/// The material reference must be valid. NoRule requires a successful lookup that confirmed absence.
/// Pass a course ID only from the stored visibility rule. Technical failures must never call this contract.
/// The write has its own deadline and the caller keeps its original denial response.
/// </summary>
public interface IMaterialReadDenialAudit
{
    ValueTask<Result> RecordConfirmedDenialAfterAccessAllowAsync(
        MaterialRef material, DenialReason reason, Guid? courseIdFromStoredRule = null);
}
