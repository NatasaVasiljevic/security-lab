namespace Platform.LabMetadata;

public sealed class LaboratoryMetadataResult
{
    public bool IsSuccess => Validation.IsValid;

    public LaboratoryMetadata? Value { get; }

    public MetadataValidationResult Validation { get; }

    private LaboratoryMetadataResult(
        LaboratoryMetadata? value,
        MetadataValidationResult validation)
    {
        Value = value;
        Validation = validation;
    }

    internal static LaboratoryMetadataResult Success(
        LaboratoryMetadata value,
        MetadataValidationResult validation)
    {
        return new LaboratoryMetadataResult(value, validation);
    }

    internal static LaboratoryMetadataResult Failure(
        MetadataValidationResult validation)
    {
        return new LaboratoryMetadataResult(null, validation);
    }
}