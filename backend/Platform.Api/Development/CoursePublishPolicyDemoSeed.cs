using Microsoft.EntityFrameworkCore;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.Laboratories.Infrastructure.Persistence;

namespace Platform.Api.Development;

public static class CoursePublishPolicyDemoSeed
{
    public static async Task SeedCoursePublishPoliciesAsync(
        this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        if (!services.GetRequiredService<IHostEnvironment>().IsDevelopment())
            return;

        var configuration = services.GetRequiredService<IConfiguration>();
        if (!configuration.GetValue<bool>(LaboratoryDemoSeed.EnabledSetting) ||
            string.IsNullOrWhiteSpace(configuration.GetConnectionString("Laboratories")))
            return;

        var contexts = services.GetRequiredService<IDbContextFactory<LaboratoriesDbContext>>();
        var result = await PersistenceOperation.RunAsync(async () =>
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            return await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO laboratories."CoursePublishPolicies" ("CourseId", "RequiresIndependentApproval")
                VALUES ({LaboratoryDemoSeed.DemoCourseId}, TRUE),
                       ({LaboratoryDemoSeed.SecondDemoCourseId}, FALSE)
                ON CONFLICT ("CourseId") DO NOTHING
                """, cancellationToken);
        }, cancellationToken);

        if (result is PersistenceResult<int>.Failure)
        {
            services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(CoursePublishPolicyDemoSeed))
                .LogWarning("REV-05 demo policies could not be saved. Check the Laboratories connection and apply its migrations.");
        }
    }
}
