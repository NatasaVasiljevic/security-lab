using Microsoft.EntityFrameworkCore;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Courses;

namespace Team21.Acc.Infrastructure.Courses.Data;

/// <summary>Sample data. Only the Development demo seed calls it, migrations never do.</summary>
public static class CourseDevelopmentSeed
{
    private static readonly Guid SampleActor = Guid.Parse("00000000-0000-0000-0000-000000000001");

    public static async Task<Result> SeedAsync(
        ICoursesDbContext context, string environmentName, CancellationToken cancellationToken = default)
    {
        if (environmentName is not ("Development" or "Testing"))
            return Error.Forbidden("Sample courses are allowed only in Development or Testing.");

        var definitions = new[]
        {
            Create("21000000-0000-0000-0000-000000000001", "OIB-2026", "Osnove informacione bezbednosti",
                "Laboratorijske vežbe: kontrola pristupa i analiza bezbednosnih događaja."),
            Create("21000000-0000-0000-0000-000000000002", "WEB-2026", "Bezbednost veb aplikacija",
                "Razvojni kurs za proveru autorizacije i validacije ulaza."),
            Create("21000000-0000-0000-0000-000000000003", "OIB-2025", "OIB — prethodna generacija",
                "Arhivirani testni kurs; postojeća istorija ostaje dostupna.", archived: true)
        };

        var samples = new List<Course>(definitions.Length);
        foreach (var definition in definitions)
        {
            if (definition.IsFailure)
                return definition.Error!;
            samples.Add(definition.Value!);
        }

        var ids = samples.Select(course => course.Id).ToArray();
        // Include soft-deleted samples: seeding must never recreate or overwrite existing records.
        var existing = await context.Courses.IgnoreQueryFilters()
            .Where(course => ids.Contains(course.Id))
            .Select(course => course.Id).ToListAsync(cancellationToken);

        context.Courses.AddRange(samples.Where(course => !existing.Contains(course.Id)));
        await context.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    private static Result<Course> Create(string id, string code, string name, string description, bool archived = false)
    {
        var result = Course.Create(code, name, description, SampleActor);
        if (result.IsFailure)
            return result;

        var course = result.Value!;
        course.Id = Guid.Parse(id);
        if (archived)
        {
            var archive = course.Archive(SampleActor);
            if (archive.IsFailure)
                return archive.Error!;
        }

        return result;
    }
}
