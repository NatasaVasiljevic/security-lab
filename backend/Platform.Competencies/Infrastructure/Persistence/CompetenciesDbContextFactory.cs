using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Platform.Competencies.Infrastructure.Persistence;

public sealed class CompetenciesDbContextFactory : IDesignTimeDbContextFactory<CompetenciesDbContext>
{
    public CompetenciesDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("PRG04_MIGRATION_CONNECTION_STRING");
        // EF can inspect the model and generate migration SQL without a database connection.
        return new(new DbContextOptionsBuilder<CompetenciesDbContext>()
            .UseNpgsql(string.IsNullOrWhiteSpace(connectionString) ? null : connectionString,
                postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", CompetenciesDbContext.SchemaName))
            .Options);
    }
}
