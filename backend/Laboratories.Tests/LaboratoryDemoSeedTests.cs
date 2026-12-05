using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Modules.Laboratories.Infrastructure;

namespace Laboratories.Tests;

// KT2: demo podaci za LAB-01 (seed) - laboratorija demo nastavnika na demo kursu, bez duplikata.
public sealed class LaboratoryDemoSeedTests
{
    [Test]
    public async Task Start_AddsTeacherDemoLaboratoryOnDemoCourse()
    {
        var repository = new InMemoryLaboratoryRepository();

        await Seed(repository).StartAsync(CancellationToken.None);

        Laboratory? lab = await repository.GetByIdAsync(LaboratoryDemoSeed.LaboratoryId);
        Assert.That(lab, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(lab!.CourseId, Is.EqualTo(LaboratoryDemoSeed.DemoCourseId));
            Assert.That(lab.CreatedBy, Is.EqualTo(LaboratoryDemoSeed.DemoTeacherId));
            Assert.That(lab.Title, Is.EqualTo(LaboratoryDemoSeed.Title));
        });
    }

    [Test]
    public async Task Start_Twice_AddsOnlyOneLaboratory()
    {
        var repository = new InMemoryLaboratoryRepository();
        LaboratoryDemoSeed seed = Seed(repository);

        await seed.StartAsync(CancellationToken.None);
        await seed.StartAsync(CancellationToken.None);

        Assert.That(await repository.ListAsync(), Has.Count.EqualTo(1));
    }

    private static LaboratoryDemoSeed Seed(ILaboratoryRepository repository)
    {
        ServiceProvider services = new ServiceCollection().AddSingleton(repository).BuildServiceProvider();
        return new LaboratoryDemoSeed(
            services.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System,
            NullLogger<LaboratoryDemoSeed>.Instance);
    }
}