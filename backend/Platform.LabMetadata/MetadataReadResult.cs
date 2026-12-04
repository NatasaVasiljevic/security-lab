namespace Platform.LabMetadata;

public enum MetadataReadStatus
{
    Found,
    NotFound,
    InvalidStoredData
}

public sealed record MetadataReadResult(
    MetadataReadStatus Status,
    LaboratoryMetadata? Metadata = null);