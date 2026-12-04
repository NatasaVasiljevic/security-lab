namespace Platform.Competencies.Domain;

public enum CompetencyResultStatus
{
    Ok,
    InvalidLaboratoryId,
    InvalidCompetencyId,
    InvalidName,
    InvalidDescription,
    CompetencyNotFound
}

public sealed record CompetencyResult<T>(CompetencyResultStatus Status, T? Value = default);
