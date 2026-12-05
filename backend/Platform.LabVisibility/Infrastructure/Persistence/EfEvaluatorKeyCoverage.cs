using Microsoft.EntityFrameworkCore;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;

namespace Platform.LabVisibility.Infrastructure.Persistence;

// AUT-07 (KT2): koje zadatke ključ pokriva, za proveru pre objave.
// Upit bira SAMO kolonu task_id iz lab_evaluator_key; vrednost odgovora nikad ne dolazi u aplikaciju.
// B03 (bezbednosni pregled): zadatak je pokriven samo ako njegov red ima upotrebljiv odgovor, po istim
// pravilima kao TaskAnswerKey.Create (nije prazan ni samo razmaci, najviše MaxExpectedAnswerLength znakova).
// Uslov se proverava u SQL-u, pa oštećen ili ručno uvezen red ne može da omogući objavu bez ključa.
public sealed class EfEvaluatorKeyCoverage(IDbContextFactory<LabVisibilityDbContext> dbFactory) : IEvaluatorKeyCoverage
{
    public async ValueTask<IReadOnlySet<string>> GetCoveredTaskIdsAsync(
        Guid labId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        var taskIds = await db.EvaluatorKeys
            .AsNoTracking()
            .Where(x => x.LabId == labId
                && !string.IsNullOrWhiteSpace(x.ExpectedAnswer)
                && x.ExpectedAnswer.Length <= TaskAnswerKey.MaxExpectedAnswerLength)
            .Select(x => x.TaskId)
            .ToListAsync(cancellationToken);

        return taskIds.ToHashSet(StringComparer.Ordinal);
    }
}
