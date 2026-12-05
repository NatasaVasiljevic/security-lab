using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.LabMetadata;
using Platform.LaboratoryPersistence.Infrastructure.Persistence;
using Platform.LaboratoryPersistence.Infrastructure.Persistence.Entities;

return await SeedAsync(args);

static async Task<int> SeedAsync(string[] arguments)
{
    // No appsettings/.env loading: only the disposable database supplied by the script.
    NpgsqlConnectionStringBuilder connection;
    try
    {
        connection = new(Environment.GetEnvironmentVariable("TEAM20_DEMO_POSTGRES") ?? "");
    }
    catch (ArgumentException)
    {
        Console.Error.WriteLine("Neispravna konfiguracija izolovane demo baze.");
        return 2;
    }
    if (connection.Host != "127.0.0.1" || connection.Port <= 0 ||
        connection.Username != "team20_demo" ||
        connection.Database is not { } database || !database.StartsWith("team20_demo_", StringComparison.Ordinal) ||
        arguments.Length != 1)
    {
        Console.Error.WriteLine("Seed je dozvoljen samo u namenskoj loopback team20_demo_* bazi kroz skriptu.");
        return 2;
    }

    var course = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    var teacher = Guid.Parse("44444444-4444-4444-4444-444444444444");
    var labs = new[]
    {
        Fixture("20200000-0000-0000-0000-000000000001", "Tim 20 — Osnove pristupa", "Prepoznati dozvoljen pristup resursu.", LaboratoryDifficulty.Easy, LaboratoryType.AccessControl, "Published"),
        Fixture("20200000-0000-0000-0000-000000000002", "Tim 20 — Analiza dnevnika", "Objasniti bezbednosne događaje iz dnevnika.", LaboratoryDifficulty.Hard, LaboratoryType.LogAnalysis, "Published"),
        Fixture("20200000-0000-0000-0000-000000000003", "Tim 20 — Nastavnički nacrt", "Proveriti metapodatke nacrta.", LaboratoryDifficulty.Medium, LaboratoryType.ThreatModeling, "Draft")
    };
    var ids = labs.Select(lab => lab.Id).ToArray();

    try
    {
        await using var db = new LaboratoryDbContext(new DbContextOptionsBuilder<LaboratoryDbContext>()
            .UseNpgsql(connection.ConnectionString, options => options.MigrationsHistoryTable("__EFMigrationsHistory", "authoring"))
            .Options);
        await db.Database.MigrateAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (await db.Laboratories.AnyAsync(lab => !ids.Contains(lab.Id)) || await db.LabRevisions.AnyAsync())
        {
            Console.Error.WriteLine("Baza sadrži podatke van ovog demo skupa; seed nije primenjen.");
            return 3;
        }
        // Reject edited/foreign fixtures instead of overwriting somebody's data.
        foreach (var lab in labs)
        {
            var existing = await db.Laboratories.FindAsync(lab.Id);
            if (existing is null) db.Laboratories.Add(lab);
            else if (existing.CourseId != lab.CourseId || existing.CreatedBy != lab.CreatedBy ||
                existing.Title != lab.Title || existing.Status != lab.Status || existing.Goal != lab.Goal ||
                existing.Difficulty != lab.Difficulty || existing.Type != lab.Type || !existing.Tags.SequenceEqual(lab.Tags))
            {
                Console.Error.WriteLine("Postojeći demo zapis je izmenjen; seed ga neće prepisati.");
                return 3;
            }
        }
        await db.SaveChangesAsync();
        var relations = await db.LabPrerequisites.ToListAsync();
        if (relations.Any(relation => relation.LaboratoryId != ids[1] || relation.PrerequisiteLabId != ids[0]))
        {
            Console.Error.WriteLine("Postoje drugačiji preduslovi; seed ih neće menjati.");
            return 3;
        }
        if (relations.Count == 0)
        {
            db.LabPrerequisites.Add(new() { LaboratoryId = ids[1], PrerequisiteLabId = ids[0] });
            await db.SaveChangesAsync();
        }
        if (await db.Laboratories.CountAsync() != 3 || await db.LabPrerequisites.CountAsync() != 1)
        {
            Console.Error.WriteLine("Demo skup nije potpun.");
            return 3;
        }
        await transaction.CommitAsync();
        // This manifest contains no connection string, credentials, sessions or real student records.
        var manifest = new
        {
            database, courseId = course, teacherId = teacher,
            studentId = "22222222-2222-2222-2222-222222222222",
            laboratories = labs.Select(lab => new { lab.Id, lab.Title, lab.Status, lab.Goal, lab.Difficulty, lab.Type, lab.Tags }),
            prerequisite = new { laboratoryId = ids[1], requiredLaboratoryId = ids[0] },
            limitations = new[] { "IDN/course membership/public content must be prepared by their owners or explicit isolated stubs.",
                "Published here is LAB-01 status, not publication in LAB-04/REV.",
                "No completion records or attempt-start integration are created." }
        };
        await File.WriteAllTextAsync(arguments[0], JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("Demo seed proveren: 3 laboratorije, 1 preduslov; postojeći zapisi nisu prepisani.");
        return 0;
    }
    catch (Exception error) when (error is DbException or DbUpdateException or TimeoutException)
    {
        Console.Error.WriteLine("Demo baza trenutno nije dostupna ili nije prihvatila skup; detalji konekcije se ne ispisuju.");
        return 4;
    }

    LaboratoryRecord Fixture(string id, string title, string objective, LaboratoryDifficulty difficulty, LaboratoryType type, string status)
        => new()
        {
            Id = Guid.Parse(id), CourseId = course, CreatedBy = teacher, Title = title, Status = status,
            CreatedAt = new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero), Goal = objective,
            Difficulty = difficulty.ToString(), Type = type.ToString(), Tags = ["team20-demo", "bezbednost"]
        };
}
