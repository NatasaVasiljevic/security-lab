using Platform.LabMetadata;

namespace Platform.Api.Modules.Laboratories.Application;

// A null selection means the parameter cannot be bound. A selection without a predicate
// is a bound parameter whose values are rejected after the application's access check.
internal sealed record LabSearchFilterSelection(Predicate<LaboratoryMetadata>? Matches);

internal sealed record LabSearchFilterDefinition(
    string Parameter,
    string OptionsProperty,
    Func<IReadOnlyList<string?>, LabSearchFilterSelection?> Bind,
    IReadOnlyList<string> FixedOptions,
    Func<LaboratoryMetadata, IEnumerable<string>>? ReadOptions = null);

internal static class LabSearchFilterCatalog
{
    public static IReadOnlyList<LabSearchFilterDefinition> All { get; } =
    [
        EnumFilter("difficulty", "difficulties", (LaboratoryMetadata metadata) => metadata.Difficulty),
        EnumFilter("type", "types", (LaboratoryMetadata metadata) => metadata.Type),
        new("tag", "tags", BindTags, [], metadata => metadata.Tags.Where(IsTag)),
    ];

    private static readonly IReadOnlyDictionary<string, LabSearchFilterDefinition> ByParameter =
        All.ToDictionary(filter => filter.Parameter, StringComparer.Ordinal);

    public static LabSearchFilterDefinition? Find(string parameter) => ByParameter.GetValueOrDefault(parameter);

    private static LabSearchFilterDefinition EnumFilter<T>(
        string parameter, string optionsProperty, Func<LaboratoryMetadata, T> readValue) where T : struct, Enum
    {
        string[] names = Enum.GetNames<T>();
        return new(parameter, optionsProperty, Bind, names);

        LabSearchFilterSelection? Bind(IReadOnlyList<string?> values)
        {
            string? name = values.Count == 1 ? values[0]?.Trim() : null;
            if (name is null || !names.Contains(name, StringComparer.OrdinalIgnoreCase)
                || !Enum.TryParse(name, ignoreCase: true, out T expected))
                return null;

            return new(metadata => EqualityComparer<T>.Default.Equals(readValue(metadata), expected));
        }
    }

    private static LabSearchFilterSelection BindTags(IReadOnlyList<string?> values)
    {
        if (values.Any(tag => !IsTag(tag)))
            return new(Matches: null);

        string[] tags = values.Select(tag => tag!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new(metadata => tags.All(tag => metadata.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)));
    }

    private static bool IsTag(string? tag) => !string.IsNullOrWhiteSpace(tag) && !tag.Any(char.IsControl);
}
