
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NUnit.Framework;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Accounts;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Membership;
using Platform.LabVisibility.Infrastructure.Persistence;
using Platform.Prerequisites.Contracts;
using Platform.Prerequisites.Domain;
using Platform.Prerequisites.Infrastructure;
using Platform.TestSupport;

namespace Platform.Prerequisites.Tests;

[TestFixture]
public class LabAccessHttpTests
{
    [Test]
    public async Task Student_WithoutPrerequisites_CanAccessLaboratory()
    {
        var studentId = Guid.NewGuid();
        var laboratoryId = Guid.NewGuid();
        var courseId = Guid.NewGuid();

        using var factory = CreateFactory(studentId);
        SeedPublishedLaboratory(factory, laboratoryId, courseId, studentId);

        using (var scope = factory.Services.CreateScope())
        {
            var membership = scope.ServiceProvider
                .GetRequiredService<InMemoryCourseMembership>();

            membership.Set(courseId, studentId, CourseRole.Student);
        }

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(
            "Cookie", $"{SessionCookie.Name}={studentId}");

        var response = await client.GetAsync(
            $"/api/laboratories/{laboratoryId}/access");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var result = await response.Content.ReadFromJsonAsync<AccessResponse>();

        Assert.That(result, Is.Not.Null);
        Assert.That(result!.IsUnlocked, Is.True);
        Assert.That(result.MissingPrerequisites, Is.Empty);
    }

    [Test]
    public async Task Student_WithMissingPrerequisites_IsLocked()
    {
        var studentId = Guid.NewGuid();
        var laboratoryId = Guid.NewGuid();
        var courseId = Guid.NewGuid();
        var missingPrerequisiteId = Guid.NewGuid();

        using var factory = CreateFactory(studentId);
        SeedPublishedLaboratory(factory, laboratoryId, courseId, studentId);

        using (var scope = factory.Services.CreateScope())
        {
            var membership = scope.ServiceProvider
                .GetRequiredService<InMemoryCourseMembership>();

            membership.Set(courseId, studentId, CourseRole.Student);

            var prerequisiteRepository = scope.ServiceProvider
                .GetRequiredService<IPrerequisiteRepository>();

            var creationResult = LabPrerequisite.Create(
                laboratoryId, missingPrerequisiteId);

            Assert.That(creationResult.IsSuccess, Is.True);

            var addResult = await prerequisiteRepository.AddAsync(
                creationResult.Value!);

            Assert.That(addResult.IsSuccess, Is.True);
            Assert.That(addResult.Value,
                Is.EqualTo(AddPrerequisiteResult.Added));
        }

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(
            "Cookie", $"{SessionCookie.Name}={studentId}");

        var response = await client.GetAsync(
            $"/api/laboratories/{laboratoryId}/access");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var result = await response.Content.ReadFromJsonAsync<AccessResponse>();

        Assert.That(result, Is.Not.Null);
        Assert.That(result!.IsUnlocked, Is.False);
        Assert.That(result.MissingPrerequisites,
            Does.Contain(missingPrerequisiteId));
    }

    [Test]
    public async Task AnonymousUser_CannotAccessLaboratory()
    {
        var laboratoryId = Guid.NewGuid();

        using var factory = CreateFactory(null);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(
            $"/api/laboratories/{laboratoryId}/access");

        Assert.That(response.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Student_WhenPrerequisiteStorageUnavailable_Returns503()
    {
        var studentId = Guid.NewGuid();
        var laboratoryId = Guid.NewGuid();
        var courseId = Guid.NewGuid();

        using var factory = CreateFactory(
            studentId, prerequisiteStorageUnavailable: true);

        using (var scope = factory.Services.CreateScope())
        {
            var contentReader = scope.ServiceProvider
                .GetRequiredService<InMemoryLabPublicContentReader>();

            var membership = scope.ServiceProvider
                .GetRequiredService<InMemoryCourseMembership>();

            contentReader.Save(TestLabs.NewLab(
                laboratoryId,
                courseId,
                Guid.NewGuid(),
                LabVisibilityState.Published,
                "Test laboratorija",
                "Test cilj",
                Array.Empty<PublicTask>()));

            membership.Set(courseId, studentId, CourseRole.Student);
        }

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(
            "Cookie", $"{SessionCookie.Name}={studentId}");

        var response = await client.GetAsync(
            $"/api/laboratories/{laboratoryId}/access");

        Assert.That(response.StatusCode,
            Is.EqualTo(HttpStatusCode.ServiceUnavailable));

        var body = await response.Content.ReadFromJsonAsync<ErrorResponse>();

        Assert.That(body?.Code,
            Is.EqualTo("prerequisite_storage_unavailable"));
    }

    private sealed record ErrorResponse(string Code);

    private static WebApplicationFactory<Program> CreateFactory(
        Guid? subjectId,
        bool prerequisiteStorageUnavailable = false)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");

                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<ISessionManager>();
                    services.AddSingleton<ISessionManager>(
                        new TestSessionManager(subjectId));

                    services.RemoveAll<IAccountStatusReader>();
                    services.AddSingleton<IAccountStatusReader>(
                        new TestAccounts(subjectId, AccountStatus.Active));

                    // Isolate tests from external PostgreSQL configuration.
                    services.RemoveAll<IPrerequisiteRepository>();

                    if (prerequisiteStorageUnavailable)
                    {
                        services.AddSingleton<
                            IPrerequisiteRepository,
                            UnavailablePrerequisiteRepository>();
                    }
                    else
                    {
                        services.AddSingleton<
                            IPrerequisiteRepository,
                            InMemoryPrerequisiteRepository>();
                    }
                });
            });
    }

    private static void SeedPublishedLaboratory(
        WebApplicationFactory<Program> factory,
        Guid laboratoryId,
        Guid courseId,
        Guid authorId)
    {
        using var scope = factory.Services.CreateScope();

        var contentReader = scope.ServiceProvider
            .GetRequiredService<InMemoryLabPublicContentReader>();

        var content = TestLabs.NewLab(
            laboratoryId,
            courseId,
            authorId,
            LabVisibilityState.Published,
            "Test laboratory",
            "Test goal",
            Array.Empty<PublicTask>());

        contentReader.Save(content);
    }

    private sealed record AccessResponse(
        bool IsUnlocked,
        IReadOnlyList<Guid> MissingPrerequisites);

    private sealed class TestAccounts(
        Guid? subjectId,
        AccountStatus? status) : IAccountStatusReader
    {
        public Task<AccountSnapshot?> FindAsync(
            Guid accountId,
            CancellationToken cancellationToken = default)
        {
            AccountSnapshot? snapshot =
                subjectId == accountId && status.HasValue
                    ? new AccountSnapshot(accountId, status.Value)
                    : null;

            return Task.FromResult(snapshot);
        }
    }

    private sealed class TestSessionManager(
        Guid? subjectId) : ISessionManager
    {
        public Task<ValidateSession?> ValidateAsync(
            string token,
            CancellationToken cancellationToken = default)
        {
            var isValid = subjectId.HasValue &&
                          token == subjectId.Value.ToString();

            return Task.FromResult<ValidateSession?>(
                isValid
                    ? new ValidateSession(
                        Guid.NewGuid(),
                        subjectId!.Value,
                        AuthLevel.Active)
                    : null);
        }

        public Task<int> RevokeAllForUser(
            Guid userId,
            string reason,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<bool> RevokeSession(
            Guid ownerUserId,
            Guid sessionHandle,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<IReadOnlyList<SessionInfo>> ListForUser(
            Guid userId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SessionInfo>>(
                Array.Empty<SessionInfo>());
    }
}
