using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Infrastructure.Persistence;

namespace Platform.Tests.LabVisibility;

// Demo seed nad PostgreSQL-om (#552). Ime klase počinje sa LabVisibilityPostgres, pa ga bira
// scripts/test-labvisibility-postgres.ps1, kao i ostale testove nad bazom.
public class LabVisibilityPostgresSeedTests
{
    // EF put seed-a nad pravom PostgreSQL bazom (ista izolovana baza kao LabVisibilityPostgresTests).
    [Test]
    [Category("Integration")]
    [NonParallelizable]
    public async Task PostgresSeed_WritesEachDemoLabOnce_WithItsKey()
    {
        var connectionString = Environment.GetEnvironmentVariable(LabVisibilityPostgresTests.ConnectionVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
            Assert.Ignore($"{LabVisibilityPostgresTests.ConnectionVariable} nije podešen; test nad PostgreSQL-om je preskočen.");

        using var provider = LabVisibilityDependencyTests.BuildProvider(connectionString);
        var dbFactory = provider.GetRequiredService<IDbContextFactory<LabVisibilityDbContext>>();
        Guid[] demoLabs = [LabVisibilityDemoSeed.PublishedLabId, LabVisibilityDemoSeed.DraftLabId];

        await DeleteDemoLabsAsync(dbFactory, demoLabs);
        try
        {
            await provider.SeedLabVisibilityDemoAsync();
            await provider.SeedLabVisibilityDemoAsync(); // drugi put ništa ne dodaje

            await using var db = await dbFactory.CreateDbContextAsync();
            Assert.Multiple(async () =>
            {
                Assert.That(await db.PublicContents.CountAsync(x => demoLabs.Contains(x.LabId)), Is.EqualTo(2));
                Assert.That(await db.EvaluatorKeys.Select(x => x.LabId).Distinct().CountAsync(id => demoLabs.Contains(id)), Is.EqualTo(2));
                Assert.That(await provider.GetRequiredService<ILabPublicContentReader>().GetAsync(LabVisibilityDemoSeed.PublishedLabId), Is.Not.Null);
            });
        }
        finally
        {
            await DeleteDemoLabsAsync(dbFactory, demoLabs);
        }
    }

    private static async Task DeleteDemoLabsAsync(IDbContextFactory<LabVisibilityDbContext> dbFactory, Guid[] labIds)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Database.MigrateAsync();
        // Kaskada briše i zadatke i ključ.
        await db.PublicContents.Where(x => labIds.Contains(x.LabId)).ExecuteDeleteAsync();
    }

}
