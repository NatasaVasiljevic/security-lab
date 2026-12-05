namespace Platform.LabMetadata;

public enum MetadataReadStatus
{
    Found,
    NotFound,
    InvalidStoredData,
    Cancelled,
    StorageUnavailable
}

public sealed record MetadataReadResult(
    MetadataReadStatus Status,
    LaboratoryMetadata? Metadata = null);