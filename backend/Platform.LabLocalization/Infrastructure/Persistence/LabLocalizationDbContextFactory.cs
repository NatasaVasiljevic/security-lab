using Microsoft.EntityFrameworkCore.Design;

namespace Platform.LabLocalization.Infrastructure.Persistence;

/// <summary>
/// For dotnet ef: reads the same variable the API uses, ConnectionStrings__Laboratories.
/// scripts/lab07/seed.ps1 sets it from .env before it applies the migrations.
/// </summary>
public sealed class LabLocalizationDbContextFactory : IDesignTimeDbContextFactory<LabLocalizationDbContext>
{
    public LabLocalizationDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Laboratories");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("Set ConnectionStrings__Laboratories for LAB-07 migrations.");

        return new LabLocalizationDbContext(LabLocalizationDbContext.CreateOptions(connectionString));
    }
}
