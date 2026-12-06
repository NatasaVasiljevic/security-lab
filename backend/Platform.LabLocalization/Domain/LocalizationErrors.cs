namespace Platform.LabLocalization.Domain;

/// <summary>Stable, machine-readable reasons a LAB-07 operation was refused.</summary>
public static class LocalizationErrorCodes
{
    public const string InvalidRevisionId = "INVALID_REVISION_ID";
    public const string InvalidLanguage = "INVALID_LANGUAGE";
    public const string InvalidTitle = "INVALID_TITLE";
    public const string InvalidDescription = "INVALID_DESCRIPTION";
    public const string InvalidInstructions = "INVALID_INSTRUCTIONS";
    public const string Forbidden = "FORBIDDEN";
    public const string NotFound = "NOT_FOUND";
    public const string Conflict = "CONFLICT";
    public const string RevisionNotDraft = "REVISION_NOT_DRAFT";
    public const string StorageUnavailable = "STORAGE_UNAVAILABLE";
}
