using Platform.Tests.LabVisibility;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Platform.LaboratoryPersistence.Composition;
using Npgsql;
using Platform.Access.Infrastructure.Membership;
using Platform.Access.Infrastructure.Resources;
using Platform.Api.Modules.Laboratories.Api;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Models.Accounts;
using Platform.Identity.Testing;
using Platform.LabMetadata;
using Platform.LaboratoryPersistence.Application;
using Platform.LaboratoryPersistence.Infrastructure.Persistence;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Membership;
using Platform.LabVisibility.Infrastructure.Persistence;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Csrf;
using Platform.Identity.Services.Sessions;

namespace Laboratories.Tests;

[TestFixture]
public sealed class LaboratoryMetadataCatalogTests
{
    [Test]
    public Task PostThenCatalogThenPatchThenCatalog_ReturnsSavedValuesAcrossRequests() =>
        RunFlow("Development", null);

    [Test]
    public async Task WithoutCatalogStore_HostStartsAndCatalogIsNotMapped()
    {
        using var factory = MetadataTestHost.Create(services =>
        {
            services.RemoveAll<ILaboratoryMetadataStore>();
            // Keep this missing-catalog-store case independent of a local PostgreSQL adapter.
            services.RemoveAll<ILaboratoryMetadataRepository>();
            services.AddSingleton<ILaboratoryMetadataRepository, InMemoryLaboratoryMetadataRepository>();
        });
        using var client = factory.CreateClient();
        using var response = await client.GetAsync($"/api/catalog/{Guid.NewGuid()}");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Any(route => route.RoutePattern.RawText?.StartsWith("/api/catalog") == true), Is.False);
    }

    [TestCase("Development")]
    [TestCase("Production")]
    [TestCase("Testing")]
    public async Task PostgreSql_PostCatalogPatchCatalog_UsesOnePersistentStore(string environment)
    {
        var connection = Environment.GetEnvironmentVariable("LAB02_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection))
            Assert.Ignore("Run scripts/test-metadata-postgres.ps1 to exercise the persistent HTTP flow.");
        var settings = new NpgsqlConnectionStringBuilder(connection);
        // Never create or clean a database outside the explicitly named test namespace.
        if (settings.Database is null || !settings.Database.StartsWith("lab02_test_", StringComparison.Ordinal))
            throw new InvalidOperationException("LAB02_TEST_POSTGRES must name an isolated lab02_test_ database.");
        settings.Database += "_" + environment.ToLowerInvariant();
        await RunFlow(environment, settings.ConnectionString);
    }

    private static async Task RunFlow(string environment, string? connection)
    {
        var content = new InMemoryLabPublicContentReader();
        var membership = new InMemoryCourseMembership();
        membership.Set(MetadataTestData.CourseId, MetadataTestData.TeacherId,
            Platform.LabVisibility.Contracts.CourseRole.Teacher);
        using var factory = MetadataTestHost.Create(services =>
        {
            // Bind only this test's storage: Development .env must not redirect test DDL.
            // Real production registration is covered separately below.
            services.RemoveAll<ILaboratoryRepository>();
            services.RemoveAll<ILaboratoryMetadataRepository>();
            services.RemoveAll<ILaboratoryMetadataStore>();
            if (connection is null)
            {
                services.AddSingleton<ILaboratoryRepository, InMemoryLaboratoryRepository>();
                services.AddSingleton<ILaboratoryMetadataRepository, InMemoryLaboratoryMetadataRepository>();
                services.AddScoped<ILaboratoryMetadataStore, MetadataCatalogStore>();
            }
            else
            {
                services.RemoveAll<LaboratoryDbContext>();
                services.RemoveAll<DbContextOptions<LaboratoryDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<LaboratoryDbContext>>();
                services.AddLaboratoryPersistence(new ConfigurationBuilder().AddInMemoryCollection(
                    new Dictionary<string, string?> { ["ConnectionStrings:Authoring"] = connection }).Build());
                services.AddScoped<ILaboratoryRepository, PostgresLaboratoryRepository>();
                services.AddScoped<ILaboratoryMetadataRepository, PersistentMetadataRepository>();
            }
            services.RemoveAll<ISessionManager>();
            services.AddSingleton<ISessionManager, TeacherSession>();
            services.RemoveAll<IAccountStatusReader>();
            services.AddSingleton<IAccountStatusReader, TeacherAccount>();
            services.RemoveAll<ILabPublicContentReader>();
            services.AddSingleton<ILabPublicContentReader>(content);
            services.RemoveAll<ICourseMembership>();
            services.AddSingleton<ICourseMembership>(membership);
        }, builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("ConnectionStrings:Authoring", connection ?? "");
        });
        using var client = factory.CreateCsrfClient();
        client.DefaultRequestHeaders.Add(TestMetadataSubjectProvider.HeaderName, MetadataTestData.TeacherId.ToString());
        client.DefaultRequestHeaders.Add("Cookie", SessionCookie.Name + "=metadata-catalog-test");
        MetadataTestData.ConfigureAccess(factory.Services.GetRequiredService<InMemoryMembershipReader>(), factory.Services.GetRequiredService<InMemoryResourceDescriptorResolver>(), factory.Services.GetRequiredService<InMemoryResourceAttributeResolver>());
        using (var scope = factory.Services.CreateScope())
        {
            if (connection is not null)
            {
                var context = scope.ServiceProvider.GetRequiredService<LaboratoryDbContext>();
                var expected = new NpgsqlConnectionStringBuilder(connection);
                var actual = new NpgsqlConnectionStringBuilder(context.Database.GetConnectionString());
                // Validate the resolved connection, not only the environment input:
                // Development .env/user-secrets must never redirect test DDL.
                if (actual.Database != expected.Database || actual.Host != expected.Host ||
                    actual.Port != expected.Port || actual.Username != expected.Username)
                    throw new InvalidOperationException("Resolved storage does not target the isolated LAB-02 test database.");
                await context.Database.EnsureCreatedAsync();
            }
            await scope.ServiceProvider.GetRequiredService<ILaboratoryRepository>().AddAsync(
                Laboratory.Rehydrate(MetadataTestData.LaboratoryId, MetadataTestData.CourseId,
                    "Catalog integration", LabStatus.Draft, MetadataTestData.TeacherId, DateTimeOffset.UtcNow).Laboratory!);
        }
        content.Save(LabPublicContent.Create(MetadataTestData.LaboratoryId, MetadataTestData.CourseId,
            MetadataTestData.TeacherId, LabVisibilityState.Draft, "Catalog integration", "Public goal", []).RequireSuccess());

        var path = $"/api/laboratories/{MetadataTestData.LaboratoryId}/metadata";
        var payload = new { objective = "Initial goal", difficulty = 0, type = 0, tags = new[] { "First" } };
        using (var missing = await client.GetAsync(path))
            Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.NotFound),
                "An existing laboratory without metadata must not return fabricated default values.");
        // A valid session alone must not bypass the shared CSRF protection.
        using (var unprotectedClient = factory.CreateClient())
        {
            unprotectedClient.DefaultRequestHeaders.Add(TestMetadataSubjectProvider.HeaderName, MetadataTestData.TeacherId.ToString());
            unprotectedClient.DefaultRequestHeaders.Add("Cookie", SessionCookie.Name + "=metadata-catalog-test");
            using var rejected = await unprotectedClient.PostAsJsonAsync(path, payload);
            Assert.That(rejected.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            var error = await rejected.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            Assert.That(error.GetProperty("code").GetString(), Is.EqualTo(CsrfToken.InvalidCode));
            using var scope = factory.Services.CreateScope();
            Assert.That(await scope.ServiceProvider.GetRequiredService<ILaboratoryMetadataRepository>()
                .GetByLaboratoryIdAsync(MetadataTestData.LaboratoryId), Is.Null);
        }
        var creates = await Task.WhenAll(client.PostAsJsonAsync(path, payload), client.PostAsJsonAsync(path, payload));
        try
        {
            Assert.That(creates.Select(response => response.StatusCode),
                Is.EquivalentTo(new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }));
        }
        finally { foreach (var response in creates) response.Dispose(); }
        await AssertMetadata("Initial goal", LaboratoryDifficulty.Easy, LaboratoryType.AccessControl, "first");
        await AssertCatalog("Initial goal", "Easy", "AccessControl", "first");

        using var updated = await client.PatchAsJsonAsync(path,
            new { objective = "Updated goal", difficulty = 2, type = 1, tags = new[] { "Changed" } });
        Assert.That(updated.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await AssertMetadata("Updated goal", LaboratoryDifficulty.Hard, LaboratoryType.LogAnalysis, "changed");
        await AssertCatalog("Updated goal", "Hard", "LogAnalysis", "changed");

        async Task AssertMetadata(string goal, LaboratoryDifficulty difficulty, LaboratoryType type, string tag)
        {
            using var response = await client.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), path);
            var result = await response.Content.ReadFromJsonAsync<LaboratoryMetadataDetailResponse>();
            Assert.That(result, Is.Not.Null, path);
            Assert.Multiple(() =>
            {
                Assert.That(result!.LaboratoryId, Is.EqualTo(MetadataTestData.LaboratoryId));
                Assert.That(result.Title, Is.EqualTo("Catalog integration"));
                Assert.That(result.Objective, Is.EqualTo(goal));
                Assert.That(result.Difficulty, Is.EqualTo(difficulty));
                Assert.That(result.Type, Is.EqualTo(type));
                Assert.That(result.Tags, Is.EqualTo(new[] { tag }));
            });
        }

        async Task AssertCatalog(string goal, string difficulty, string type, string tag)
        {
            foreach (var list in new[] { false, true })
            {
                var route = list ? "/api/catalog/" : $"/api/catalog/{MetadataTestData.LaboratoryId}";
                using var response = await client.GetAsync(route);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), route);
                var result = list
                    ? (await response.Content.ReadFromJsonAsync<CatalogLaboratoryResponse[]>())!
                        .Single(item => item.Id == MetadataTestData.LaboratoryId)
                    : await response.Content.ReadFromJsonAsync<CatalogLaboratoryResponse>();
                Assert.That(result, Is.Not.Null, route);
                Assert.Multiple(() =>
                {
                    Assert.That(result!.Id, Is.EqualTo(MetadataTestData.LaboratoryId));
                    Assert.That(result.Title, Is.EqualTo("Catalog integration"));
                    Assert.That(result.Objective, Is.EqualTo(goal));
                    Assert.That(result.Difficulty, Is.EqualTo(difficulty));
                    Assert.That(result.Type, Is.EqualTo(type));
                    Assert.That(result.Tags, Is.EqualTo(new[] { tag }));
                });
            }
        }
    }

    [TestCase("Production")]
    [TestCase("Testing")]
    public void ConfiguredPersistentStorage_RegistersAdapterAndBothRoutes(string environment)
    {
        // No DB is contacted: verifies the real registration and route generation.
        // Persistent HTTP behavior is tested separately against PostgreSQL.
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("ConnectionStrings:Authoring",
                "Host=127.0.0.1;Port=1;Database=metadata_registration_only;Username=test;Password=test;Timeout=1");
        });
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        Assert.That(scope.ServiceProvider.GetRequiredService<ILaboratoryMetadataRepository>(),
            Is.TypeOf<PersistentMetadataRepository>());
        Assert.That(scope.ServiceProvider.GetRequiredService<ILaboratoryMetadataStore>(),
            Is.Not.TypeOf<MetadataCatalogStore>());
        var routes = factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Where(route => route.RoutePattern.RawText?.EndsWith("/metadata") == true).ToList();
        Assert.That(routes, Has.Count.EqualTo(3));
    }

    private sealed class TeacherAccount : IAccountStatusReader
    {
        public Task<AccountSnapshot?> FindAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult<AccountSnapshot?>(id == MetadataTestData.TeacherId ? new(id, AccountStatus.Active) : null);
    }

    private sealed class TeacherSession : ISessionManager
    {
        public Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default) =>
            Task.FromResult<ValidateSession?>(token == "metadata-catalog-test"
                ? new(Guid.NewGuid(), MetadataTestData.TeacherId, AuthLevel.Active) : null);
        public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
