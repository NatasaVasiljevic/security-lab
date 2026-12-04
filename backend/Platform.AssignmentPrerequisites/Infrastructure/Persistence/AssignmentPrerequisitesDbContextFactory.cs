using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Platform.AssignmentPrerequisites.Infrastructure.Persistence;

public sealed class AssignmentPrerequisitesDbContextFactory
    : IDesignTimeDbContextFactory<AssignmentPrerequisitesDbContext>
{
    // Koristi je samo alat `dotnet ef` (migracije), nikad API. Bez connection string-a alat ne može ništa,
    // pa jasna poruka u terminalu ima smisla; to nije tok zahteva i niko ne treba da je hvata.
    public AssignmentPrerequisitesDbContext CreateDbContext(string[] args)
    {
        string connectionString = LocalConnectionString.Find()
            ?? throw new InvalidOperationException(
                "Connection string not found. Copy .env.example to .env (see docs/DEVELOPMENT.md) " +
                $"or set {LocalConnectionString.AssignmentsKey}.");

        var options = new DbContextOptionsBuilder<AssignmentPrerequisitesDbContext>();
        options.UseAssignmentPrerequisitesNpgsql(connectionString);

        return new AssignmentPrerequisitesDbContext(options.Options);
    }
}
