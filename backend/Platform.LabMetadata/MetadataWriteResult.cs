namespace Platform.LabMetadata;

public enum MetadataWriteStatus
{
    Success,
    AlreadyExists,
    InvalidMetadata,
    LaboratoryNotFound,
    Cancelled,
    StorageUnavailable
}

public sealed record MetadataWriteResult(
    MetadataWriteStatus Status)
{
    public bool IsSuccess =>
        Status == MetadataWriteStatus.Success;
}