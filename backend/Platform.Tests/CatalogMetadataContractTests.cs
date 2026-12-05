using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Models.Accounts;
using Platform.LabMetadata;
using Platform.LaboratoryPersistence.Application;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Membership;
using Platform.LabVisibility.Infrastructure.Persistence;
using System;
using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using Platform.TestSupport;

namespace Platform.Tests;

public sealed class CatalogMetadataContractTests
{
    private static readonly Guid TeacherId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly Guid CourseId =
        Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    private static readonly Guid StudentId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");

    [TestCase(CourseRole.Teacher, true, LabVisibilityState.Published, false)]
    [TestCase(CourseRole.Teacher, false, LabVisibilityState.Published, false)]
    [TestCase(CourseRole.Student, true, LabVisibilityState.Published, false)]
    [TestCase(CourseRole.Student, false, LabVisibilityState.Published, false)]
    [TestCase(CourseRole.Teacher, true, LabVisibilityState.Draft, false)]
    [TestCase(CourseRole.Teacher, false, LabVisibilityState.Draft, false)]
    [TestCase(CourseRole.Student, true, LabVisibilityState.Draft, false)]
    [TestCase(CourseRole.Student, false, LabVisibilityState.Draft, false)]
    [TestCase(CourseRole.Student, false, LabVisibilityState.Published, true)]
    [TestCase(CourseRole.Teacher, false, LabVisibilityState.Published, true)]
    [TestCase(CourseRole.None, true, LabVisibilityState.Published, false)]
    [TestCase(CourseRole.None, false, LabVisibilityState.Published, false)]
    public async Task Catalog_PreservesAllMetadataAndAccessRules(
        CourseRole role, bool list, LabVisibilityState state, bool missing)
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting(
                    "ConnectionStrings:Authoring",
                    "Host=localhost;Database=catalog_contract_test;Username=test;Password=test");

                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<ISessionManager>();
                    services.AddSingleton<ISessionManager, TestSessionManager>();

                    services.RemoveAll<IAccountStatusReader>();
                    services.AddSingleton<IAccountStatusReader, ActiveTestAccounts>();

                    services.RemoveAll<ILaboratoryRepository>();
                    services.AddSingleton<InMemoryLaboratoryRepository>();
                    services.AddSingleton<ILaboratoryRepository>(
                        provider => provider.GetRequiredService<InMemoryLaboratoryRepository>());

                    services.RemoveAll<ILaboratoryMetadataStore>();
                    services.AddSingleton<TestMetadataStore>();
                    services.AddSingleton<ILaboratoryMetadataStore>(
                        provider => provider.GetRequiredService<TestMetadataStore>());

                    services.RemoveAll<ILabPublicContentReader>();
                    services.AddSingleton<ILabPublicContentReader>(
                        provider => provider.GetRequiredService<InMemoryLabPublicContentReader>());

                    services.RemoveAll<ICourseMembership>();
                    services.AddSingleton<ICourseMembership>(
                        provider => provider.GetRequiredService<InMemoryCourseMembership>());
                });
            });

        var lab = Laboratory.Create(CourseId, "Contract test lab", TeacherId).Laboratory!;

        await factory.Services
            .GetRequiredService<ILaboratoryRepository>()
            .AddAsync(lab);

        await factory.Services
            .GetRequiredService<ILaboratoryMetadataStore>()
            .SaveAsync(
                LaboratoryMetadata.Create(
                    lab.Id,
                    "Provera API ugovora",
                    LaboratoryDifficulty.Hard,
                    LaboratoryType.MfaAndSessions,

                new[] { "contract-test", "mfa" }).Value!);

        factory.Services
            .GetRequiredService<InMemoryLabPublicContentReader>()
            .Save(
                TestLabs.NewLab(
                    lab.Id,
                    CourseId,
                    TeacherId,
                    state,
                    lab.Title,
                    "Public content goal differs from stored metadata",
                    Array.Empty<PublicTask>()));

        var userId = role == CourseRole.Teacher ? TeacherId : StudentId;
        factory.Services
            .GetRequiredService<InMemoryCourseMembership>()
            .Set(CourseId, userId, role);

        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            list ? "/api/catalog/" : $"/api/catalog/{(missing ? Guid.NewGuid() : lab.Id):D}");

        request.Headers.Add(
            "Cookie",
            $"{SessionCookie.Name}={userId:D}");

        using var response = await client.SendAsync(request);

        // Expected results are explicit, independent of the production visibility policy.
        var visible = role == CourseRole.Teacher ||
            (role == CourseRole.Student && state == LabVisibilityState.Published);
        if (!list && (missing || !visible))
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            return;
        }

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        using var json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        var item = json.RootElement;
        if (list)
        {
            Assert.That(item.GetArrayLength(), Is.EqualTo(visible ? 1 : 0));
            if (!visible)
                return;
            item = item[0];
        }

        Assert.Multiple(() =>
        {
            Assert.That(item.GetProperty("id").GetGuid(), Is.EqualTo(lab.Id));
            Assert.That(item.GetProperty("title").GetString(), Is.EqualTo("Contract test lab"));
            Assert.That(item.GetProperty("objective").GetString(), Is.EqualTo("Provera API ugovora"));
            Assert.That(item.GetProperty("difficulty").GetString(), Is.EqualTo("Hard"));
            Assert.That(item.GetProperty("type").GetString(), Is.EqualTo("MfaAndSessions"));
            Assert.That(item.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()),
                Is.EqualTo(new[] { "contract-test", "mfa" }));
        });
    }

    private sealed class TestMetadataStore : ILaboratoryMetadataStore
    {
        private readonly ConcurrentDictionary<Guid, LaboratoryMetadata> metadata =
            new();

        public Task<LaboratoryMetadata?> GetAsync(
            Guid laboratoryId,
            CancellationToken ct = default)
        {
            metadata.TryGetValue(laboratoryId, out var value);
            return Task.FromResult(value);
        }

        public Task<MetadataWriteResult> SaveAsync(
            LaboratoryMetadata value,
            CancellationToken ct = default)
        {
            metadata[value.LaboratoryId] = value;

            return Task.FromResult(
                new MetadataWriteResult(
                    MetadataWriteStatus.Success));
        }
    }

    private sealed class TestSessionManager : ISessionManager
    {
        public Task<ValidateSession?> ValidateAsync(
            string token,
            CancellationToken ct = default)
        {
            ValidateSession? session =
                token == TeacherId.ToString("D") || token == StudentId.ToString("D")
                    ? new ValidateSession(
                        Guid.NewGuid(),
                        token == TeacherId.ToString("D") ? TeacherId : StudentId,
                        AuthLevel.Active)
                    : null;

            return Task.FromResult<ValidateSession?>(session);
        }

        public Task<int> RevokeAllForUser(
            Guid userId,
            string reason,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<bool> RevokeSession(
            Guid ownerUserId,
            Guid sessionHandle,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SessionInfo>> ListForUser(
            Guid userId,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class ActiveTestAccounts : IAccountStatusReader
    {
        public Task<AccountSnapshot?> FindAsync(
            Guid accountId,
            CancellationToken cancellationToken = default)
        {
            AccountSnapshot? account =
                accountId == TeacherId || accountId == StudentId
                    ? new AccountSnapshot(accountId, AccountStatus.Active)
                    : null;

            return Task.FromResult(account);
        }
    }
}
