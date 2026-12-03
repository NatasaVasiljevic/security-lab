using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Platform.AssignmentPrerequisites.Contracts;
using Platform.AssignmentPrerequisites.Domain;

namespace Platform.AssignmentPrerequisites.Infrastructure.Persistence;

// ASN-07: PostgreSQL skladište preduslova. Bez try/catch: dupli upis i ciklus su ishodi, ne izuzeci.
public sealed class PostgresAssignmentPrerequisiteStore : IAssignmentPrerequisiteStore
{
    // Prvi ključ advisory zaključavanja; odvaja ASN-07 od drugih modula koji koriste isti mehanizam.
    private const int CourseLockNamespace = 7007;

    private readonly AssignmentPrerequisitesDbContext _db;

    public PostgresAssignmentPrerequisiteStore(AssignmentPrerequisitesDbContext db)
    {
        _db = db;
    }

    public async ValueTask<IReadOnlyList<AssignmentPrerequisite>> GetForCourseAsync(
        string courseId,
        CancellationToken cancellationToken = default)
    {
        List<AssignmentPrerequisiteRow> rows = await _db.Prerequisites
            .AsNoTracking()
            .Where(p => p.CourseId == courseId)
            .OrderBy(p => p.AssignmentId)
            .ThenBy(p => p.RequiredAssignmentId)
            .ToListAsync(cancellationToken);

        return rows.Select(ToDomain).ToList();
    }

    public async ValueTask<IReadOnlyList<AssignmentPrerequisite>> GetForAssignmentAsync(
        Guid assignmentId,
        CancellationToken cancellationToken = default)
    {
        List<AssignmentPrerequisiteRow> rows = await _db.Prerequisites
            .AsNoTracking()
            .Where(p => p.AssignmentId == assignmentId)
            .OrderBy(p => p.RequiredAssignmentId)
            .ToListAsync(cancellationToken);

        return rows.Select(ToDomain).ToList();
    }

    public async ValueTask<AddPrerequisiteOutcome> AddAsync(
        AssignmentPrerequisite prerequisite,
        CancellationToken cancellationToken = default)
    {
        // Transakcija bez commit-a se na kraju bloka sama poništi (Dispose radi rollback),
        // pa za ranije izlaze (duplikat, ciklus) ne treba try/finally.
        await using IDbContextTransaction transaction =
            await _db.Database.BeginTransactionAsync(cancellationToken);

        // 1. Zaključaj kurs do kraja transakcije. Drugi upis u isti kurs čeka ovde, pa dva nastavnika
        //    ne mogu istovremeno da dodaju A→B i B→A. SERIALIZABLE bi umesto čekanja bacio grešku.
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock({CourseLockNamespace}, hashtext({prerequisite.CourseId}))",
            cancellationToken);

        // 2. Pod zaključavanjem pročitaj veze kursa i proveri duplikat i ciklus.
        IReadOnlyList<AssignmentPrerequisite> existing =
            await GetForCourseAsync(prerequisite.CourseId, cancellationToken);

        if (PrerequisiteGraph.IsDuplicate(existing, prerequisite))
        {
            return AddPrerequisiteOutcome.Duplicate;
        }

        if (PrerequisiteGraph.WouldCreateCycle(existing, prerequisite))
        {
            return AddPrerequisiteOutcome.WouldCreateCycle;
        }

        // 3. Upis. ON CONFLICT je poslednja zaštita: ako ista veza već postoji (npr. pod drugim kursom),
        //    baza vrati 0 upisanih redova umesto greške primarnog ključa.
        int inserted = await _db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO assignment_prerequisites.prerequisites
                (assignment_id, required_assignment_id, course_id, completion_requirement, created_by_id, created_at_utc)
            VALUES
                ({prerequisite.AssignmentId}, {prerequisite.RequiredAssignmentId}, {prerequisite.CourseId},
                 {(short)prerequisite.CompletionRequirement}, {prerequisite.CreatedById}, {prerequisite.CreatedAtUtc})
            ON CONFLICT (assignment_id, required_assignment_id) DO NOTHING
            """,
            cancellationToken);

        if (inserted == 0)
        {
            return AddPrerequisiteOutcome.Duplicate;
        }

        await transaction.CommitAsync(cancellationToken);
        return AddPrerequisiteOutcome.Added;
    }

    public async ValueTask<bool> RemoveAsync(
        Guid assignmentId,
        Guid requiredAssignmentId,
        CancellationToken cancellationToken = default)
    {
        int deleted = await _db.Prerequisites
            .Where(p => p.AssignmentId == assignmentId && p.RequiredAssignmentId == requiredAssignmentId)
            .ExecuteDeleteAsync(cancellationToken);

        return deleted > 0;
    }

    private static AssignmentPrerequisite ToDomain(AssignmentPrerequisiteRow row) =>
        AssignmentPrerequisite.Restore(
            row.CourseId,
            row.AssignmentId,
            row.RequiredAssignmentId,
            (CompletionRequirement)row.CompletionRequirement,
            row.CreatedById,
            row.CreatedAtUtc);
}
