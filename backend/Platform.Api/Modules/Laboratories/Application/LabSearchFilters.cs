using Platform.LabMetadata;

namespace Platform.Api.Modules.Laboratories.Application;

public sealed class LabSearchFilters
{
    private readonly IReadOnlyList<LabSearchFilterSelection> _selections;

    private LabSearchFilters(IReadOnlyList<LabSearchFilterSelection> selections, bool parametersBound = true)
    {
        _selections = selections;
        ParametersBound = parametersBound;
    }

    public static LabSearchFilters Empty { get; } = new([]);
    internal bool ParametersBound { get; }
    internal bool HasValues => _selections.Count > 0;
    internal bool IsValid => ParametersBound && _selections.All(selection => selection.Matches is not null);

    public static LabSearchFilters Bind(IEnumerable<(string Name, IReadOnlyList<string?> Values)>? parameters)
    {
        if (parameters is null)
            return new([], parametersBound: false);

        var selections = new List<LabSearchFilterSelection>();
        foreach (var (name, values) in parameters)
        {
            if (name is null || values is null)
                return new([], parametersBound: false);

            var definition = LabSearchFilterCatalog.Find(name);
            if (definition is null)
                return new([], parametersBound: false);
            if (values.Count == 0)
                continue;

            var selection = definition.Bind(values);
            if (selection is null)
                return new([], parametersBound: false);

            selections.Add(selection);
        }
        return new(selections);
    }

    internal bool Matches(LaboratoryMetadata metadata) =>
        _selections.All(selection => selection.Matches?.Invoke(metadata) == true);
}
