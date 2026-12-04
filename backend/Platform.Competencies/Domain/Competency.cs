namespace Platform.Competencies.Domain;

public sealed class Competency
{
    public const int MaxNameLength = 120;
    public const int MaxDescriptionLength = 500;

    public Guid Id { get; }
    public string Name { get; }
    public string? Description { get; }

    public static CompetencyResult<Competency> Create(Guid id, string? name, string? description = null)
    {
        if (id == Guid.Empty)
            return new(CompetencyResultStatus.InvalidCompetencyId);
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > MaxNameLength)
            return new(CompetencyResultStatus.InvalidName);
        if (description?.Trim().Length > MaxDescriptionLength)
            return new(CompetencyResultStatus.InvalidDescription);

        return new(CompetencyResultStatus.Ok, new Competency(id, name, description));
    }

    // Also bound by EF when loading a row validated by the catalog schema.
    internal Competency(Guid id, string name, string? description)
    {
        Id = id;
        Name = name.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
    }
}
