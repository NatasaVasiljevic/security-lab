namespace Platform.Prerequisites.Domain;

public sealed class LabPrerequisite
{
    public Guid LaboratoryId { get; }
    public Guid RequiredLaboratoryId { get; }

    private LabPrerequisite(
        Guid laboratoryId,
        Guid requiredLaboratoryId)
    {
        LaboratoryId = laboratoryId;
        RequiredLaboratoryId = requiredLaboratoryId;
    }

    public static PrerequisiteRepositoryResult<LabPrerequisite> Create(
        Guid laboratoryId,
        Guid requiredLaboratoryId)
    {
        if (laboratoryId == Guid.Empty ||
            requiredLaboratoryId == Guid.Empty ||
            laboratoryId == requiredLaboratoryId)
        {
            return PrerequisiteRepositoryResult<LabPrerequisite>
                .Failure(PrerequisiteRepositoryError.InvalidPrerequisite);
        }

        return PrerequisiteRepositoryResult<LabPrerequisite>
            .Success(new LabPrerequisite(
                laboratoryId,
                requiredLaboratoryId));
    }
}