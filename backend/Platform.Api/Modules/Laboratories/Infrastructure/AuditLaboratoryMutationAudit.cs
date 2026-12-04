using Platform.Api.Modules.Laboratories.Application;
using Platform.Audit.Contracts;

namespace Platform.Api.Modules.Laboratories.Infrastructure;

public sealed class AuditLaboratoryMutationAudit(
    IAuditWriter writer,
    ILogger<AuditLaboratoryMutationAudit> logger) : ILaboratoryMutationAudit
{
    public async Task RecordAsync(LaboratoryMutation mutation)
    {
        string? eventType = mutation.Action switch
        {
            LabActions.Create => AuditEventTypes.LaboratoryCreated,
            LabActions.Rename => AuditEventTypes.LaboratoryRenamed,
            _ => null
        };
        if (eventType is null)
        {
            logger.LogWarning("Unsupported laboratory audit action");
            return;
        }

        var details = new Dictionary<string, string>();
        if (mutation.LaboratoryId is Guid id && id != Guid.Empty)
            details["laboratoryId"] = id.ToString();
        if (mutation.ReasonCode is { } reason)
            details["reasonCode"] = reason;

        AuditOutcome outcome = mutation.Outcome switch
        {
            LaboratoryMutationOutcome.Success => AuditOutcome.Success,
            LaboratoryMutationOutcome.Denied => AuditOutcome.Denied,
            _ => AuditOutcome.Failure
        };
        var draft = new AuditEventDraft(eventType, outcome,
            CourseId: mutation.CourseId is Guid course && course != Guid.Empty ? course : null,
            Details: details);

        // Odluka je doneta; prekid HTTP zahteva ne sme da otkaze revizorski zapis.
        // Aktera, UTC vreme i korelaciju dodaje centralni writer iz serverskog konteksta.
        AuditWriteResult result = await writer.WriteAsync(draft, CancellationToken.None);
        if (!result.IsRecorded)
            logger.LogWarning("Laboratory mutation audit not recorded: eventType={EventType} status={Status} rejection={Rejection}",
                eventType, result.Status, result.RejectionCode);
    }
}
