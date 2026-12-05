using Microsoft.Extensions.DependencyInjection;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Modules.Laboratories.Infrastructure;

namespace Laboratories.Tests;

[TestFixture]
public sealed class LaboratoryResourceAccessResolverTests
{
    [Test]
    public async Task LaboratoryResourceAccessResolver_ResolvesDescriptorAndReturnsNullForMissingLaboratory()
    {
        var repository = new InMemoryLaboratoryRepository();
        var courseId = Guid.Parse("10000000-0000-0000-0000-0000000000a1");
        var ownerId = Guid.Parse("20000000-0000-0000-0000-0000000000a1");
        var laboratoryId = Guid.Parse("30000000-0000-0000-0000-0000000000a1");
        var laboratory = Laboratory.Rehydrate(
            laboratoryId,
            courseId,
            "Resolver test laboratory",
            LabStatus.Archived,
            ownerId,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)).Laboratory!;
        await repository.AddAsync(laboratory);

        var services = new ServiceCollection();
        services.AddSingleton<ILaboratoryRepository>(repository);
        await using var provider = services.BuildServiceProvider();
        var resolver = new LaboratoryResourceAccessResolver(
            provider.GetRequiredService<IServiceScopeFactory>());

        var descriptor = await resolver.ResolveAsync(
            new ResourceRef("laboratory", laboratory.Id.ToString()),
            CancellationToken.None);

        Assert.That(descriptor, Is.Not.Null);
        var actual = descriptor ?? throw new AssertionException("Expected a laboratory resource descriptor.");
        Assert.Multiple(() =>
        {
            Assert.That(actual.Type, Is.EqualTo("laboratory"));
            Assert.That(actual.Id, Is.EqualTo(laboratory.Id.ToString()));
            Assert.That(actual.CourseId, Is.EqualTo(courseId));
            Assert.That(actual.OwnerId, Is.EqualTo(ownerId));
            Assert.That(actual.Status, Is.EqualTo(LabStatus.Archived.ToString()));
            Assert.That(
                actual.Attributes.TryGetValue(ResourceAttributeKeys.LaboratoryStatus, out var statusAttribute),
                Is.True);
            Assert.That(statusAttribute.IsPresent, Is.True);
            Assert.That(statusAttribute.Value, Is.EqualTo(LabStatus.Archived.ToString()));
        });

        var missingDescriptor = await resolver.ResolveAsync(
            new ResourceRef("laboratory", Guid.NewGuid().ToString()),
            CancellationToken.None);

        Assert.That(missingDescriptor, Is.Null);
    }

}
