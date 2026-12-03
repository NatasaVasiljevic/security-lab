namespace Platform.Competencies.Domain;

// LaboratoryId is a reference to LAB-01's stable identity, not a new laboratory or revision.
public sealed class LaboratoryCompetency
{
    public Guid LaboratoryId { get; }
    public Guid CompetencyId { get; }

    public static CompetencyResult<LaboratoryCompetency> Create(Guid laboratoryId, Guid competencyId)
    {
        CompetencyResultStatus status = ValidateIds(laboratoryId, competencyId);
        return status == CompetencyResultStatus.Ok
            ? new(status, new LaboratoryCompetency(laboratoryId, competencyId))
            : new(status);
    }

    internal static CompetencyResultStatus ValidateIds(Guid laboratoryId, Guid competencyId)
    {
        if (laboratoryId == Guid.Empty)
            return CompetencyResultStatus.InvalidLaboratoryId;

        return competencyId == Guid.Empty ? CompetencyResultStatus.InvalidCompetencyId : CompetencyResultStatus.Ok;
    }

    private LaboratoryCompetency(Guid laboratoryId, Guid competencyId)
    {
        LaboratoryId = laboratoryId;
        CompetencyId = competencyId;
    }
}
