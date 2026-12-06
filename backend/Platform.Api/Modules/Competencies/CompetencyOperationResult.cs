using Platform.Competencies.Domain;
using Platform.Laboratories.Infrastructure.Persistence;

namespace Platform.Api.Modules.Competencies;

public enum CompetencyOperationStatus
{
    Ok, Created, NoContent, InvalidLaboratoryId, InvalidCompetencyId,
    LaboratoryNotFound, CompetencyNotFound, StorageUnavailable, DependencyUnavailable, Canceled
}

public sealed record CompetencyOperationResult(CompetencyOperationStatus Status)
{
    public IReadOnlyList<Competency> Competencies { get; init; } = [];
    public string LaboratoryTitle { get; init; } = string.Empty;
    public bool CanManage { get; init; }

    internal static async Task<CompetencyOperationResult> RunAsync(
        Func<Task<CompetencyOperationResult>> operation, CancellationToken ct)
    {
        var completed = await PersistenceOperation.RunAsync(operation, ct);
        return completed switch
        {
            PersistenceResult<CompetencyOperationResult>.Success { Value: { } result } => result,
            PersistenceResult<CompetencyOperationResult>.Canceled when ct.IsCancellationRequested =>
                new(CompetencyOperationStatus.Canceled),
            _ => new(CompetencyOperationStatus.DependencyUnavailable)
        };
    }
}

