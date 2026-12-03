namespace Platform.Api.Modules.Laboratories.Application;

public enum LaboratoryMutationOutcome { Success, Denied, Failure }

// Samo identifikatori i kontrolisani kodovi; naslov i identitet pozivaoca nisu deo poruke.
public sealed record LaboratoryMutation(
    string Action,
    LaboratoryMutationOutcome Outcome,
    Guid? CourseId,
    Guid? LaboratoryId,
    string? ReasonCode);

public interface ILaboratoryMutationAudit
{
    Task RecordAsync(LaboratoryMutation mutation);
}
