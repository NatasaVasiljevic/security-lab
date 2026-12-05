using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;

namespace Platform.Api.Modules.Laboratories.Infrastructure;

// LAB-01 demo podaci: samo u Development-u i samo kad je LabDemo:Enabled
// (launch profil Platform.Api). Pri pokretanju doda jednu laboratoriju demo nastavnika
// (teacher@example.com) na demo kursu. Postojecu ne prepisuje, PostgreSQL ne dira i ne baca izuzetke:
// svaki neuspeh se samo zapise u log.
public sealed class LaboratoryDemoSeed(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<LaboratoryDemoSeed> logger) : IHostedService
{
    public const string EnabledSetting = "LabDemo:Enabled";
    public const string Title = "LAB-01 demo: Kontrola pristupa";
    public static readonly Guid LaboratoryId = Guid.Parse("77777777-7777-7777-7777-777777777777");
    public static readonly Guid DemoCourseId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    public static readonly Guid SecondDemoCourseId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    public static readonly Guid DemoTeacherId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using IServiceScope scope = scopes.CreateScope();
        ILaboratoryRepository repository = scope.ServiceProvider.GetRequiredService<ILaboratoryRepository>();

        // Demo ide samo u memorijsko skladiste; trajna baza se ne puni probnim podacima.
        if (repository is not InMemoryLaboratoryRepository)
        {
            logger.LogInformation("LAB-01 demo laboratorija nije dodata: skladiste nije memorijsko.");
            return;
        }

        if (await repository.GetByIdAsync(LaboratoryId, cancellationToken) is not null)
        {
            return;
        }

        LaboratoryResult created = Laboratory.Rehydrate(
            LaboratoryId, DemoCourseId, Title, LabStatus.Draft, DemoTeacherId, clock.GetUtcNow());
        if (!created.IsSuccess)
        {
            logger.LogWarning("LAB-01 demo laboratorija nije napravljena ({Error}).", created.Error);
            return;
        }

        RepositoryResult saved = await repository.AddAsync(created.Laboratory, cancellationToken);
        if (!saved.IsSuccess)
        {
            logger.LogWarning("LAB-01 demo laboratorija nije sacuvana ({Status}).", saved.Status);
            return;
        }

        logger.LogInformation("LAB-01 demo laboratorija {LaboratoryId} je spremna.", LaboratoryId);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}