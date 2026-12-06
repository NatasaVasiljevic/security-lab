using Platform.Access.Domain.Enums;
using Platform.Assignments.Contracts;

namespace Platform.Api.Modules.AssignmentsAccess;

// ASN-04 TIM 15 (member 4: authorization)
// Implements IStartAttemptAuthorization. Only an ACTIVE account that is an active student member of the
// assignment's course may start an attempt. The course comes from the stored assignment (StartAttemptService
// passes it), never from the request. The account status is read on the server (Identity); the enrollment
// is answered by ICourseEnrollmentCheck (ACC-02, ACC-17).
//
// Why not the engine action "attempt.create": that action also carries business rules (availability, deadline,
// attempts remaining, laboratory and course status) that need attributes this module does not own. Those rules
// are enforced by StartAttemptService (ASN-04) and the prerequisite check (ASN-07).
//
// Fail closed: a malformed ID, a blocked, archived or unknown account, a membership source error or an
// internal timeout all give "false". Only a cancellation requested by the caller is passed on.
public sealed class AccessStartAttemptAuthorization(
    IAccountStateReader accounts,
    ICourseEnrollmentCheck enrollment) : IStartAttemptAuthorization
{
    public async ValueTask<bool> CanStartAsync(
        string studentId,
        Guid assignmentId,
        string courseId,
        CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(studentId, out var account) || account == Guid.Empty ||
            assignmentId == Guid.Empty || string.IsNullOrWhiteSpace(courseId))
        {
            return false;
        }

        try
        {
            var state = await accounts.GetStateAsync(account, cancellationToken).ConfigureAwait(false);
            if (state != AccountState.Active)
            {
                return false;
            }

            return await enrollment.IsActiveStudentAsync(studentId, courseId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }
}