using Team21.Acc.Core.Common;

namespace Team21.Acc.Core.Groups.Interfaces;

public enum GroupDenialAction
{
    Create = 1,
    AddMember = 2,
    RemoveMember = 3
}

/// <summary>
/// Records a confirmed group authorization denial once, after central Access allowed the request.
/// The caller supplies a course ID only when confirmed by persisted data and keeps its original denial response.
/// The write has its own deadline, independent of the request and any business transaction.
/// </summary>
public interface IGroupDenialAudit
{
    ValueTask<Result> RecordConfirmedDenialAfterAccessAllowAsync(
        GroupDenialAction action, Guid? verifiedCourseId = null);
}
