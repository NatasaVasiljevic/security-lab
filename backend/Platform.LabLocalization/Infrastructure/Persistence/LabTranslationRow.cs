namespace Platform.LabLocalization.Infrastructure.Persistence;

/// <summary>
/// One stored translation: a row of lab_localization.translations. The domain record stays free of EF:
/// a row becomes a <see cref="Domain.LabLocalization"/> only through its validating factory.
/// </summary>
public sealed class LabTranslationRow
{
    public Guid RevisionId { get; set; }
    public string Language { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Instructions { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
