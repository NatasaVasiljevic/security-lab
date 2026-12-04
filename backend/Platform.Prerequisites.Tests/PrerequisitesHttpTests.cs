
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NUnit.Framework;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.Identity.Testing;
using Platform.Prerequisites.Contracts;
using Platform.Prerequisites.Infrastructure;
using Platform.LabVisibility.Infrastructure.Membership;
using LabVisibilityCourseRole = Platform.LabVisibility.Contracts.CourseRole;

namespace Platform.Prerequisites.Tests;

[TestFixture]
public class PrerequisitesHttpTests
{
    [Test]
    public async Task AuthorOfLaboratoryA_CannotAddPrerequisiteToLaboratoryB()
    {
        var authorA = Guid.NewGuid();
        var authorB = Guid.NewGuid();

        using var factory = CreateFactory(authorA, authorA);

        using var scope = factory.Services.CreateScope();

        var laboratories = scope.ServiceProvider
            .GetRequiredService<ILaboratoryRepository>();

        var laboratoryA = Laboratory.Create(
            Guid.NewGuid(), "Laboratory A", authorA,
            TimeProvider.System).Laboratory!;

        var laboratoryB = Laboratory.Create(
            Guid.NewGuid(), "Laboratory B", authorB,
            TimeProvider.System).Laboratory!;

        await laboratories.AddAsync(laboratoryA);
        await laboratories.AddAsync(laboratoryB);

        using var client = factory.CreateCsrfClient();
        PrerequisiteSessionTestSupport.Authenticate(client, authorA);

        var response = await client.PostAsJsonAsync(
            $"/api/laboratories/{laboratoryB.Id}/prerequisites",
            new { RequiredLaboratoryId = laboratoryA.Id });

        Assert.That(response.StatusCode,
            Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task AuthorOfLaboratoryA_CanAddPrerequisiteToOwnLaboratory()
    {
        var authorA = Guid.NewGuid();

        using var factory = CreateFactory(authorA, authorA);

        using var scope = factory.Services.CreateScope();

        var laboratories = scope.ServiceProvider
            .GetRequiredService<ILaboratoryRepository>();

        var authors = scope.ServiceProvider
            .GetRequiredService<
                Platform.Authoring.Application.IAuthorDirectory>();

        Assert.That(authors.IsAuthor(authorA), Is.True,
            "Testni korisnik nije registrovan kao autor.");

        var laboratoryA = Laboratory.Create(
            Guid.NewGuid(), "Laboratory A", authorA,
            TimeProvider.System).Laboratory!;

        var requiredLaboratory = Laboratory.Create(
            Guid.NewGuid(), "Required Laboratory", authorA,
            TimeProvider.System).Laboratory!;

        await laboratories.AddAsync(laboratoryA);
        await laboratories.AddAsync(requiredLaboratory);

        var memberships = scope.ServiceProvider
            .GetRequiredService<InMemoryCourseMembership>();

        memberships.Set(
            laboratoryA.CourseId,
            authorA,
            LabVisibilityCourseRole.Teacher);

        using var client = factory.CreateCsrfClient();
        PrerequisiteSessionTestSupport.Authenticate(client, authorA);

        var response = await client.PostAsJsonAsync(
            $"/api/laboratories/{laboratoryA.Id}/prerequisites",
            new { RequiredLaboratoryId = requiredLaboratory.Id });

        Assert.That(response.StatusCode,
            Is.EqualTo(HttpStatusCode.Created));
    }

    [Test]
    public async Task Author_CannotCreatePrerequisiteCycle()
    {
        var authorId = Guid.NewGuid();

        using var factory = CreateFactory(authorId, authorId);

        using var scope = factory.Services.CreateScope();

        var laboratories = scope.ServiceProvider
            .GetRequiredService<ILaboratoryRepository>();

        var laboratoryA = Laboratory.Create(
            Guid.NewGuid(), "Laboratory A", authorId,
            TimeProvider.System).Laboratory!;

        var laboratoryB = Laboratory.Create(
            Guid.NewGuid(), "Laboratory B", authorId,
            TimeProvider.System).Laboratory!;

        await laboratories.AddAsync(laboratoryA);
        await laboratories.AddAsync(laboratoryB);

        var memberships = scope.ServiceProvider
            .GetRequiredService<InMemoryCourseMembership>();

        memberships.Set(
            laboratoryA.CourseId,
            authorId,
            LabVisibilityCourseRole.Teacher);

        memberships.Set(
            laboratoryB.CourseId,
            authorId,
            LabVisibilityCourseRole.Teacher);

        using var client = factory.CreateCsrfClient();
        PrerequisiteSessionTestSupport.Authenticate(client, authorId);

        using var firstResponse = await client.PostAsJsonAsync(
            $"/api/laboratories/{laboratoryA.Id}/prerequisites",
            new { RequiredLaboratoryId = laboratoryB.Id });

        Assert.That(firstResponse.StatusCode,
            Is.EqualTo(HttpStatusCode.Created));

        using var secondResponse = await client.PostAsJsonAsync(
            $"/api/laboratories/{laboratoryB.Id}/prerequisites",
            new { RequiredLaboratoryId = laboratoryA.Id });

        Assert.That(secondResponse.StatusCode,
            Is.EqualTo(HttpStatusCode.Conflict));

        var error = await secondResponse.Content
            .ReadFromJsonAsync<System.Text.Json.JsonElement>();

        Assert.That(error.GetProperty("code").GetString(),
            Is.EqualTo("prerequisite_cycle"));

        using var readResponse = await client.GetAsync(
            $"/api/laboratories/{laboratoryB.Id}/prerequisites");

        Assert.That(readResponse.StatusCode,
            Is.EqualTo(HttpStatusCode.OK));

        var prerequisites = await readResponse.Content
            .ReadFromJsonAsync<Guid[]>();

        Assert.That(prerequisites, Is.Empty);
    }

    [Test]
    public async Task Student_CannotAddPrerequisite()
    {
        var studentId = Guid.NewGuid();
        var authorId = Guid.NewGuid();

        using var factory = CreateFactory(studentId, authorId);

        using var scope = factory.Services.CreateScope();

        var laboratories = scope.ServiceProvider
            .GetRequiredService<ILaboratoryRepository>();

        var laboratory = Laboratory.Create(
            Guid.NewGuid(), "Laboratory A", authorId,
            TimeProvider.System).Laboratory!;

        await laboratories.AddAsync(laboratory);

        using var client = factory.CreateCsrfClient();
        PrerequisiteSessionTestSupport.Authenticate(client, studentId);

        var response = await client.PostAsJsonAsync(
            $"/api/laboratories/{laboratory.Id}/prerequisites",
            new { RequiredLaboratoryId = Guid.NewGuid() });

        Assert.That(response.StatusCode,
            Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task AnonymousUser_CannotAddPrerequisite()
    {
        var authorId = Guid.NewGuid();

        using var factory = CreateFactory(null, authorId);

        using var scope = factory.Services.CreateScope();

        var laboratories = scope.ServiceProvider
            .GetRequiredService<ILaboratoryRepository>();

        var laboratory = Laboratory.Create(
            Guid.NewGuid(), "Laboratory A", authorId,
            TimeProvider.System).Laboratory!;

        await laboratories.AddAsync(laboratory);

        using var client = factory.CreateCsrfClient();

        var response = await client.PostAsJsonAsync(
            $"/api/laboratories/{laboratory.Id}/prerequisites",
            new { RequiredLaboratoryId = Guid.NewGuid() });

        Assert.That(response.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task AuthorOfLaboratoryA_CannotRemovePrerequisiteFromLaboratoryB()
    {
        var authorA = Guid.NewGuid();
        var authorB = Guid.NewGuid();

        using var factory = CreateFactory(authorA, authorA, authorB);

        using var scope = factory.Services.CreateScope();

        var laboratories = scope.ServiceProvider
            .GetRequiredService<ILaboratoryRepository>();

        var laboratoryA = Laboratory.Create(
            Guid.NewGuid(), "Laboratory A", authorA,
            TimeProvider.System).Laboratory!;

        var laboratoryB = Laboratory.Create(
            Guid.NewGuid(), "Laboratory B", authorB,
            TimeProvider.System).Laboratory!;

        await laboratories.AddAsync(laboratoryA);
        await laboratories.AddAsync(laboratoryB);

        using var client = factory.CreateCsrfClient();
        PrerequisiteSessionTestSupport.Authenticate(client, authorA);

        var requiredLaboratoryId = Guid.NewGuid();

        var response = await client.DeleteAsync(
            $"/api/laboratories/{laboratoryB.Id}/prerequisites/{requiredLaboratoryId}");

        Assert.That(response.StatusCode,
            Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task Author_CanReadOwnLaboratoryPrerequisites()
    {
        var authorId = Guid.NewGuid();

        using var factory = CreateFactory(authorId, authorId);

        using var scope = factory.Services.CreateScope();

        var laboratories = scope.ServiceProvider
            .GetRequiredService<ILaboratoryRepository>();

        var laboratory = Laboratory.Create(
            Guid.NewGuid(), "Laboratory A", authorId,
            TimeProvider.System).Laboratory!;

        var required = Laboratory.Create(
            Guid.NewGuid(), "Required Laboratory", authorId,
            TimeProvider.System).Laboratory!;

        await laboratories.AddAsync(laboratory);
        await laboratories.AddAsync(required);

        var memberships = scope.ServiceProvider
            .GetRequiredService<InMemoryCourseMembership>();

        memberships.Set(
            laboratory.CourseId,
            authorId,
            LabVisibilityCourseRole.Teacher);

        using var client = factory.CreateCsrfClient();
        PrerequisiteSessionTestSupport.Authenticate(client, authorId);

        using var addResponse = await client.PostAsJsonAsync(
            $"/api/laboratories/{laboratory.Id}/prerequisites",
            new { RequiredLaboratoryId = required.Id });

        Assert.That(addResponse.StatusCode,
            Is.EqualTo(HttpStatusCode.Created));

        using var response = await client.GetAsync(
            $"/api/laboratories/{laboratory.Id}/prerequisites");

        Assert.That(response.StatusCode,
            Is.EqualTo(HttpStatusCode.OK));

        var ids = await response.Content.ReadFromJsonAsync<Guid[]>();

        Assert.That(ids, Does.Contain(required.Id));
    }

    [Test]
    public async Task Author_CanRemoveOwnLaboratoryPrerequisite()
    {
        var authorId = Guid.NewGuid();

        using var factory = CreateFactory(authorId, authorId);

        using var scope = factory.Services.CreateScope();

        var laboratories = scope.ServiceProvider
            .GetRequiredService<ILaboratoryRepository>();

        var laboratory = Laboratory.Create(
            Guid.NewGuid(), "Laboratory A", authorId,
            TimeProvider.System).Laboratory!;

        var required = Laboratory.Create(
            Guid.NewGuid(), "Required Laboratory", authorId,
            TimeProvider.System).Laboratory!;

        await laboratories.AddAsync(laboratory);
        await laboratories.AddAsync(required);

        var memberships = scope.ServiceProvider
            .GetRequiredService<InMemoryCourseMembership>();

        memberships.Set(
            laboratory.CourseId,
            authorId,
            LabVisibilityCourseRole.Teacher);

        using var client = factory.CreateCsrfClient();
        PrerequisiteSessionTestSupport.Authenticate(client, authorId);

        using var addResponse = await client.PostAsJsonAsync(
            $"/api/laboratories/{laboratory.Id}/prerequisites",
            new { RequiredLaboratoryId = required.Id });

        Assert.That(addResponse.StatusCode,
            Is.EqualTo(HttpStatusCode.Created));

        using var deleteResponse = await client.DeleteAsync(
            $"/api/laboratories/{laboratory.Id}/prerequisites/{required.Id}");

        Assert.That(deleteResponse.StatusCode,
            Is.EqualTo(HttpStatusCode.NoContent));

        using var getResponse = await client.GetAsync(
            $"/api/laboratories/{laboratory.Id}/prerequisites");

        Assert.That(getResponse.StatusCode,
            Is.EqualTo(HttpStatusCode.OK));

        var ids = await getResponse.Content.ReadFromJsonAsync<Guid[]>();

        Assert.That(ids, Does.Not.Contain(required.Id));
    }

    [Test]
    public async Task Author_CannotAddNonexistentPrerequisite()
    {
        var authorId = Guid.NewGuid();
        var nonexistentId = Guid.NewGuid();

        using var factory = CreateFactory(authorId, authorId);

        using var scope = factory.Services.CreateScope();

        var laboratories = scope.ServiceProvider
            .GetRequiredService<ILaboratoryRepository>();

        var laboratory = Laboratory.Create(
            Guid.NewGuid(), "Laboratory A", authorId,
            TimeProvider.System).Laboratory!;

        await laboratories.AddAsync(laboratory);

        var memberships = scope.ServiceProvider
            .GetRequiredService<InMemoryCourseMembership>();

        memberships.Set(
            laboratory.CourseId,
            authorId,
            LabVisibilityCourseRole.Teacher);

        using var client = factory.CreateCsrfClient();
        PrerequisiteSessionTestSupport.Authenticate(client, authorId);

        var endpoint =
            $"/api/laboratories/{laboratory.Id}/prerequisites";

        using var response = await client.PostAsJsonAsync(
            endpoint,
            new { RequiredLaboratoryId = nonexistentId });

        Assert.That(response.StatusCode,
            Is.EqualTo(HttpStatusCode.NotFound));

        using var getResponse = await client.GetAsync(endpoint);

        Assert.That(getResponse.StatusCode,
            Is.EqualTo(HttpStatusCode.OK));

        var ids = await getResponse.Content.ReadFromJsonAsync<Guid[]>();

        Assert.That(ids, Is.Empty);
    }

    private static WebApplicationFactory<Program> CreateFactory(
        Guid? subjectId,
        params Guid[] authorIds)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");

                builder.ConfigureTestServices(services =>
                {
                    // Preserve in-memory repository isolation.
                    services.RemoveAll<ILaboratoryRepository>();
                    services.AddSingleton<
                        ILaboratoryRepository,
                        InMemoryLaboratoryRepository>();

                    services.RemoveAll<IPrerequisiteRepository>();
                    services.AddSingleton<
                        IPrerequisiteRepository,
                        InMemoryPrerequisiteRepository>();

                    // Use the new session authentication.
                    PrerequisiteSessionTestSupport.Register(
                        services, subjectId);
                });

                builder.ConfigureAppConfiguration((_, configuration) =>
                {
                    var settings = authorIds
                        .Select((id, index) => new
                        {
                            Key = $"Authoring:AuthorAccountIds:{index}",
                            Value = id.ToString()
                        })
                        .ToDictionary(
                            item => item.Key,
                            item => (string?)item.Value);

                    configuration.AddInMemoryCollection(settings);
                });
            });
    }
}
