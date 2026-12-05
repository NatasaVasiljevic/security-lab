using Platform.LabVisibility.Domain;

namespace Platform.LabVisibility.Infrastructure.Persistence;

// Prevodi redove iz baze u domenske objekte i nazad.
// Domenske klase imaju validaciju, pa podatak iz baze prolazi kroz Create(...) kao i svaki drugi.
internal static class LabVisibilityMapping
{
    public static LabVisibilityResult<LabPublicContent> ToDomain(LabPublicContentRow row)
    {
        if (ParseState(row.State) is not { } state)
            return new LabVisibilityResult<LabPublicContent>.Failure(LabVisibilityErrorCodes.UnknownState);

        var tasks = LabVisibilityResults.Collect(
            row.Tasks.Select(task => PublicTask.Create(task.TaskId, task.Order, task.Prompt, task.Options)));

        return tasks.Bind(validTasks => LabPublicContent.Create(
            row.LabId,
            row.CourseId,
            row.AuthorId,
            state,
            row.Title,
            row.Goal,
            validTasks));
    }

    // B08: stanje iz baze važi samo kao tačno ime, onako kako ga ToRow i upisuje (Draft, Published, Archived).
    // Enum.TryParse je prihvatao i broj ("1" je Published) i listu imena ("Draft, Published" je takođe 1),
    // pa bi takav red prošao kao objavljen. Sve ostalo je nepoznato stanje: reader vraća null i diže alarm.
    private static LabVisibilityState? ParseState(string? stored) => stored switch
    {
        nameof(LabVisibilityState.Draft) => LabVisibilityState.Draft,
        nameof(LabVisibilityState.Published) => LabVisibilityState.Published,
        nameof(LabVisibilityState.Archived) => LabVisibilityState.Archived,
        _ => null
    };

    public static LabPublicContentRow ToRow(LabPublicContent content) => new()
    {
        LabId = content.LabId,
        CourseId = content.CourseId,
        AuthorId = content.AuthorId,
        State = content.State.ToString(),
        Title = content.Title,
        Goal = content.Goal,
        Tasks = content.Tasks
            .Select(t => new LabPublicTaskRow
            {
                LabId = content.LabId,
                TaskId = t.TaskId,
                Order = t.Order,
                Prompt = t.Prompt,
                Options = t.Options.ToList()
            })
            .ToList()
    };

    public static List<EvaluatorKeyRow> ToRows(EvaluatorKey key) => key.Answers
        .Select(a => new EvaluatorKeyRow
        {
            LabId = key.LabId,
            TaskId = a.TaskId,
            ExpectedAnswer = a.ExpectedAnswer
        })
        .ToList();
}
