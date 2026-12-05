using Platform.Tests.LabVisibility;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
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
using Platform.Prerequisites.Contracts;
using Platform.Prerequisites.Domain;
using Platform.Prerequisites.Infrastructure;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;

namespace Laboratories.Tests;

[TestFixture]
public sealed class CatalogAccessIntegrationTests
{
    private static readonly Guid Student = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Author = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Course = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");

    [Test]
    public async Task Student_LoadsCatalog_AndAccessStateForEachLaboratory()
    {
        using var factory = new CatalogAccessFactory();
        var completedOutsideCatalog = Guid.NewGuid();
        factory.Completed.Add(completedOutsideCatalog);

        var open = await factory.SeedAsync("Osnove kontrole pristupa", LabVisibilityState.Published);
        var locked = await factory.SeedAsync("Analiza dnevnika", LabVisibilityState.Published);
        var unlockedByCompletion = await factory.SeedAsync("Odgovor na incident", LabVisibilityState.Published);

        await factory.AddPrerequisiteAsync(locked, open);
        await factory.AddPrerequisiteAsync(unlockedByCompletion, completedOutsideCatalog);

        using var client = factory.CreateClient();

        using var catalogResponse = await client.SendAsync(Request("/api/catalog/", Student));
        Assert.That(catalogResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var catalog = await catalogResponse.Content.ReadFromJsonAsync<List<CatalogItem>>();
        Assert.That(catalog, Is.Not.Null);
        Assert.That(catalog!.Select(item => item.Id), Is.EquivalentTo(new[] { open, locked, unlockedByCompletion }));

        var states = new Dictionary<Guid, AccessResponse>();
        foreach (var item in catalog!)
        {
            using var accessResponse = await client.SendAsync(Request($"/api/laboratories/{item.Id}/access", Student));
            Assert.That(accessResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK), item.Title);
            states[item.Id] = (await accessResponse.Content.ReadFromJsonAsync<AccessResponse>())!;
        }

        Assert.Multiple(() =>
        {
            Assert.That(states[open].IsUnlocked, Is.True);
            Assert.That(states[open].MissingPrerequisites, Is.Empty);

            Assert.That(states[locked].IsUnlocked, Is.False);
            Assert.That(states[locked].MissingPrerequisites, Is.EqualTo(new[] { open }));

            Assert.That(states[unlockedByCompletion].IsUnlocked, Is.True);
            Assert.That(states[unlockedByCompletion].MissingPrerequisites, Is.Empty);
        });
    }

    [Test]
    public async Task AnonymousUser_GetsUnauthorized_FromCatalogAndAccess()
    {
        using var factory = new CatalogAccessFactory();
        var lab = await factory.SeedAsync("Osnove kontrole pristupa", LabVisibilityState.Published);
        using var client = factory.CreateClient();

        using var catalogResponse = await client.SendAsync(Request("/api/catalog/", null));
        using var accessResponse = await client.SendAsync(Request($"/api/laboratories/{lab}/access", null));

        Assert.Multiple(() =>
        {
            Assert.That(catalogResponse.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(accessResponse.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        });
    }

    [Test]
    public async Task HiddenLaboratory_IsNotListed_AndAccessReturnsNotFound()
    {
        using var factory = new CatalogAccessFactory();
        var visible = await factory.SeedAsync("Osnove kontrole pristupa", LabVisibilityState.Published);
        var draft = await factory.SeedAsync("Nacrt laboratorije", LabVisibilityState.Draft);
        await factory.AddPrerequisiteAsync(draft, visible);
        using var client = factory.CreateClient();

        using var catalogResponse = await client.SendAsync(Request("/api/catalog/", Student));
        var catalog = (await catalogResponse.Content.ReadFromJsonAsync<List<CatalogItem>>())!;
        using var accessResponse = await client.SendAsync(Request($"/api/laboratories/{draft}/access", Student));

        Assert.Multiple(() =>
        {
            Assert.That(catalog!.Select(item => item.Id), Is.EquivalentTo(new[] { visible }));
            Assert.That(accessResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    private static HttpRequestMessage Request(string path, Guid? sessionUser)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (sessionUser is { } user)
            request.Headers.Add("Cookie", SessionCookie.Name + "=" + user);
        return request;
    }

    private sealed record CatalogItem(Guid Id, string Title);

    private sealed record AccessResponse(bool IsUnlocked, IReadOnlyList<Guid> MissingPrerequisites);

    private sealed class CatalogAccessFactory : WebApplicationFactory<Program>
    {
        private readonly InMemoryLaboratoryRepository laboratories = new();
        private readonly MetadataStore metadata = new();
        private readonly InMemoryLabPublicContentReader content = new();
        private readonly InMemoryPrerequisiteRepository prerequisites = new();

        public HashSet<Guid> Completed { get; } = [];

        public async Task<Guid> SeedAsync(string title, LabVisibilityState state)
        {
            var lab = Laboratory.Create(Course, title, Author).Laboratory!;
            await laboratories.AddAsync(lab);
            await metadata.SaveAsync(LaboratoryMetadata.Create(
                lab.Id, "Cilj laboratorije", LaboratoryDifficulty.Easy,
                LaboratoryType.AccessControl, ["test"]).Value!);

            content.Save(LabPublicContent.Create(
                lab.Id, Course, Author, state, title,
                "Cilj laboratorije", []).RequireSuccess());
            return lab.Id;
        }

        public async Task AddPrerequisiteAsync(
            Guid laboratoryId, Guid requiredLaboratoryId)
        {
            var creationResult = LabPrerequisite.Create(
                laboratoryId, requiredLaboratoryId);

            Assert.That(creationResult.IsSuccess, Is.True);

            var result = await prerequisites.AddAsync(
                creationResult.Value!);

            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Value, Is.EqualTo(AddPrerequisiteResult.Added));
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
            {
                services.AddScoped<CatalogService>();
                services.RemoveAll<ILaboratoryRepository>();
                services.AddSingleton<ILaboratoryRepository>(laboratories);
                services.RemoveAll<ILaboratoryMetadataStore>();
                services.AddSingleton<ILaboratoryMetadataStore>(metadata);
                services.RemoveAll<ILabPublicContentReader>();
                services.AddSingleton<ILabPublicContentReader>(content);
                services.RemoveAll<ICourseMembership>();
                var membership = new InMemoryCourseMembership();
                membership.Set(Course, Student, Platform.LabVisibility.Contracts.CourseRole.Student);
                services.AddSingleton<ICourseMembership>(membership);
                services.RemoveAll<IPrerequisiteRepository>();
                services.AddSingleton<IPrerequisiteRepository>(prerequisites);
                services.RemoveAll<ICompletedLaboratories>();
                services.AddSingleton<ICompletedLaboratories>(new FixedCompletedLaboratories(Completed));
                services.RemoveAll<ISessionManager>();
                services.AddSingleton<ISessionManager>(new StudentSessionManager());
                services.RemoveAll<IAccountStatusReader>();
                services.AddSingleton<IAccountStatusReader>(new StudentAccounts());
            });
        }
    }

    private sealed class MetadataStore : ILaboratoryMetadataStore
    {
        private readonly Dictionary<Guid, LaboratoryMetadata> items = [];

        public Task<LaboratoryMetadata?> GetAsync(Guid laboratoryId, CancellationToken ct = default) =>
            Task.FromResult(items.GetValueOrDefault(laboratoryId));

        public Task<MetadataWriteResult> SaveAsync(
            LaboratoryMetadata value,
            CancellationToken ct = default)
        {
            items[value.LaboratoryId] = value;

            return Task.FromResult(
                new MetadataWriteResult(
                    MetadataWriteStatus.Success));
        }
    }

    private sealed class FixedCompletedLaboratories(HashSet<Guid> completed) : ICompletedLaboratories
    {
        public Task<IReadOnlySet<Guid>> GetCompletedAsync(Guid studentId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlySet<Guid>>(studentId == Student ? completed : new HashSet<Guid>());
    }

    private sealed class StudentAccounts : IAccountStatusReader
    {
        public Task<AccountSnapshot?> FindAsync(Guid accountId, CancellationToken cancellationToken = default) =>
            Task.FromResult<AccountSnapshot?>(accountId == Student ? new(accountId, AccountStatus.Active) : null);
    }

    private sealed class StudentSessionManager : ISessionManager
    {
        public Task<ValidateSession?> ValidateAsync(
            string token,
            CancellationToken ct = default) =>
            Task.FromResult<ValidateSession?>(
                token == Student.ToString()
                    ? new(Guid.NewGuid(), Student, AuthLevel.Active)
                    : null);

        public Task<int> RevokeAllForUser(
            Guid userId,
            string reason,
            CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task<bool> RevokeSession(
            Guid ownerUserId,
            Guid sessionHandle,
            CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<IReadOnlyList<SessionInfo>> ListForUser(
            Guid userId,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SessionInfo>>(
                Array.Empty<SessionInfo>());
    }
}