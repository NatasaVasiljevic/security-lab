using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Platform.Access.Composition;
using Platform.Api.Controllers.LabVisibility;
using Platform.LabVisibility.Application.Preview;
using Platform.LabVisibility.Application.StudentView;
using Platform.LabVisibility.Composition;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Persistence;

namespace Platform.Tests.LabVisibility;

// SOLID (DIP): kontroleri i demo seed zavise od apstrakcija; konkretne klase bira samo AddLabVisibility.
public class LabVisibilityDependencyTests
{
    [TestCase(typeof(StudentLabViewController))]
    [TestCase(typeof(LabPreviewController))]
    [TestCase(typeof(EvaluatorKeyWriteController))]
    public void Controllers_DependOnUseCaseInterfaces_NotOnConcreteUseCases(Type controller)
    {
        var parameters = controller.GetConstructors().Single().GetParameters().Select(p => p.ParameterType).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(parameters, Has.None.EqualTo(typeof(GetStudentLabView)));
            Assert.That(parameters, Has.None.EqualTo(typeof(PreviewStudentView)));
            Assert.That(parameters.Where(t => t.Namespace?.StartsWith("Platform.LabVisibility.Application", StringComparison.Ordinal) == true),
                Has.All.Matches<Type>(t => t.IsInterface));
        });
    }

    [Test]
    public void UseCaseInterfaces_ResolveToTheSameScopedInstanceAsTheUseCase()
    {
        using var provider = BuildProvider(connectionString: null);
        using var scope = provider.CreateScope();

        Assert.Multiple(() =>
        {
            Assert.That(scope.ServiceProvider.GetRequiredService<IGetStudentLabView>(),
                Is.SameAs(scope.ServiceProvider.GetRequiredService<GetStudentLabView>()));
            Assert.That(scope.ServiceProvider.GetRequiredService<IPreviewStudentView>(),
                Is.SameAs(scope.ServiceProvider.GetRequiredService<PreviewStudentView>()));
        });
    }

    [Test]
    public void WithoutConnectionString_DemoSeederWritesToMemory()
    {
        using var provider = BuildProvider(connectionString: null);

        Assert.That(provider.GetRequiredService<ILabVisibilityDemoSeeder>(), Is.InstanceOf<InMemoryLabVisibilityDemoSeeder>());
    }

    [Test]
    public void WithConnectionString_DemoSeederWritesToPostgres()
    {
        using var provider = BuildProvider("Host=localhost;Database=never-opened");

        Assert.That(provider.GetRequiredService<ILabVisibilityDemoSeeder>(), Is.InstanceOf<EfLabVisibilityDemoSeeder>());
    }

    // Seed upisuje u skladište koje aplikacija stvarno čita, bez provere tipa u samom seed-u.
    [Test]
    public async Task InMemorySeed_PutsDemoLabsWhereTheAppReads()
    {
        using var provider = BuildProvider(connectionString: null);

        await provider.SeedLabVisibilityDemoAsync();

        var labs = provider.GetRequiredService<ILabPublicContentReader>();
        var keys = provider.GetRequiredService<IEvaluatorKeyStore>();
        Assert.Multiple(async () =>
        {
            Assert.That(await labs.GetAsync(LabVisibilityDemoSeed.PublishedLabId), Is.Not.Null);
            Assert.That(await labs.GetAsync(LabVisibilityDemoSeed.DraftLabId), Is.Not.Null);
            Assert.That(await keys.GetAsync(LabVisibilityDemoSeed.DraftLabId), Is.Not.Null);
        });
    }

    internal static ServiceProvider BuildProvider(string? connectionString)
    {
        var settings = new Dictionary<string, string?>();
        if (connectionString is not null)
            settings[$"ConnectionStrings:{LabVisibilityDatabase.ConnectionStringName}"] = connectionString;

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        services.AddLogging();
        services.AddAccessControl();
        services.AddLabVisibility();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
    }
}
