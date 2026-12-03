// ASN-05 TIM 13
using Platform.Assignments.Contracts;

namespace Platform.Assignments.Infrastructure;

// Used outside Development until a persistent group-membership source exists (KT2 limitation).
// Nobody is a member of any group, so group assignments stay hidden (deny by default, ACC-05);
// course assignments are not affected.
public sealed class DenyAllGroupMembership : IGroupMembership
{
    public ValueTask<bool> IsGroupMemberAsync(
        string studentId,
        string courseId,
        string groupId,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(false);
}
