using System.Data.Common;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Platform.Api.Modules.Laboratories.Api;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Accounts;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using Platform.LabMetadata;
using Platform.LaboratoryPersistence.Application;
using Platform.LaboratoryPersistence.Infrastructure.Persistence;
using Platform.LaboratoryPersistence.Infrastructure.Persistence.Entities;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.TestSupport;

namespace Platform.Tests;

public sealed class CatalogReadFailureTests
{
    private static readonly Guid TeacherId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CourseId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly CatalogLaboratoryFilter NoFilter = new(null, null, null, null);

    [TestCase(false, MetadataReadStatus.InvalidStoredData)]
    [TestCase(true, MetadataReadStatus.InvalidStoredData)]
    [TestCase(false, MetadataReadStatus.StorageUnavailable)]
    [TestCase(true, MetadataReadStatus.StorageUnavailable)]
    public async Task Http_MetadataFailure_IsUnavailableWithoutLeakingDetails(bool list, MetadataReadStatus status)
    {
        var metadata = MetadataStore(new(status));
        using var factory = CreateFactory(metadata: metadata.Object);
        var lab = await SeedAsync(factory);
        using var client = factory.CreateClient();
        using var response = await GetAsync(client, list, lab.Id);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.GetProperty("title").GetString(),
            Is.EqualTo("Laboratory catalog is temporarily unavailable."));
        metadata.Verify(store => store.ReadMetadataAsync(lab.Id, It.IsAny<CancellationToken>()), Times.Once);
        metadata.Verify(store => store.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Http_MissingMetadata_PreservesEmptyListOrNotFound(bool list)
    {
        using var factory = CreateFactory(metadata: MetadataStore(new(MetadataReadStatus.NotFound)).Object);
        var lab = await SeedAsync(factory);
        using var client = factory.CreateClient();
        using var response = await GetAsync(client, list, lab.Id);

        Assert.That(response.StatusCode, Is.EqualTo(list ? HttpStatusCode.OK : HttpStatusCode.NotFound));
        if (list)
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.That(json.RootElement.GetArrayLength(), Is.Zero);
        }
    }

    [TestCase(false, "metadata")]
    [TestCase(true, "metadata")]
    [TestCase(false, "repository")]
    [TestCase(true, "repository")]
    [TestCase(false, "content")]
    [TestCase(true, "content")]
    [TestCase(false, "membership")]
    [TestCase(true, "membership")]
    public async Task Http_DependencyDatabaseFailure_ReturnsGeneric503(bool list, string dependency)
    {
        var metadata = new Mock<ILaboratoryMetadataStore>();
        using var factory = CreateFactory(metadata: metadata.Object, failingDependency: dependency);
        var lab = await SeedAsync(factory);
        if (dependency == "metadata")
            metadata.Setup(store => store.ReadMetadataAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns(Task.FromException<MetadataReadResult>(DatabaseFailure()));
        else
            metadata.Setup(store => store.ReadMetadataAsync(lab.Id, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new MetadataReadResult(MetadataReadStatus.Found, NewMetadata(lab.Id)));

        using var client = factory.CreateClient();
        using var response = await GetAsync(client, list, lab.Id);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        var body = await response.Content.ReadAsStringAsync();
        Assert.That(body, Does.Not.Contain("private-database-host").And.Not.Contain("test-secret"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Http_HiddenDetail_DoesNotReadMetadata(bool outsideCourse)
    {
        var metadata = MetadataStore(new(MetadataReadStatus.InvalidStoredData));
        using var factory = CreateFactory(metadata: metadata.Object,
            role: outsideCourse ? CourseRole.None : CourseRole.Student);
        var lab = await SeedAsync(factory);
        using var client = factory.CreateClient();
        using var response = await GetAsync(client, false, lab.Id);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        metadata.Verify(store => store.ReadMetadataAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task Service_Detail_ReadsOnlyRequestedLaboratory()
    {
        var lab = NewLaboratory();
        var repository = new Mock<ILaboratoryRepository>(MockBehavior.Strict);
        repository.Setup(repo => repo.GetByIdAsync(lab.Id, It.IsAny<CancellationToken>())).ReturnsAsync(lab);
        var metadata = MetadataStore(new(MetadataReadStatus.Found, NewMetadata(lab.Id)));
        var service = new CatalogService(repository.Object, metadata.Object);

        var result = await service.GetLaboratoryAsync(lab.Id);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value!.Id, Is.EqualTo(lab.Id));
        repository.Verify(repo => repo.ListAsync(It.IsAny<CancellationToken>()), Times.Never);
        metadata.Verify(store => store.ReadMetadataAsync(lab.Id, It.IsAny<CancellationToken>()), Times.Once);
        metadata.VerifyNoOtherCalls();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Service_MalformedFoundResult_IsRejected(bool wrongId)
    {
        var repository = new InMemoryLaboratoryRepository();
        var lab = NewLaboratory();
        await repository.AddAsync(lab);
        var metadata = MetadataStore(new(MetadataReadStatus.Found, wrongId ? NewMetadata(Guid.NewGuid()) : null));
        var service = new CatalogService(repository, metadata.Object);

        var list = await service.GetCatalogAsync(NoFilter);
        var detail = await service.GetLaboratoryAsync(lab.Id);

        Assert.Multiple(() =>
        {
            Assert.That(list.Status, Is.EqualTo(CatalogReadStatus.InvalidStoredData));
            Assert.That(detail.Status, Is.EqualTo(CatalogReadStatus.InvalidStoredData));
            Assert.That(list.Value, Is.Null);
            Assert.That(detail.Value, Is.Null);
        });
    }

    [TestCase("database")]
    [TestCase("update")]
    [TestCase("timeout")]
    [TestCase("wrapped")]
    public async Task Service_ExpectedStorageFailure_ReturnsFailure(string kind)
    {
        Exception failure = kind switch
        {
            "update" => new DbUpdateException("test", DatabaseFailure()),
            "timeout" => new TimeoutException("test"),
            "wrapped" => new InvalidOperationException("test", new DbUpdateException("test", DatabaseFailure())),
            _ => DatabaseFailure()
        };
        var repository = new Mock<ILaboratoryRepository>();
        repository.Setup(repo => repo.ListAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.FromException<IReadOnlyList<Laboratory>>(failure));
        var service = new CatalogService(repository.Object, MetadataStore(new(MetadataReadStatus.NotFound)).Object);

        var result = await service.GetCatalogAsync(NoFilter);

        Assert.That(result.Status, Is.EqualTo(CatalogReadStatus.StorageUnavailable));
        Assert.That(result.Value, Is.Null);
    }

    [Test]
    public void Service_ProgrammingError_IsNotHidden()
    {
        var repository = new Mock<ILaboratoryRepository>();
        repository.Setup(repo => repo.ListAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.FromException<IReadOnlyList<Laboratory>>(new InvalidOperationException("programming error")));
        var service = new CatalogService(repository.Object, MetadataStore(new(MetadataReadStatus.NotFound)).Object);

        Assert.ThrowsAsync<InvalidOperationException>(async () => await service.GetCatalogAsync(NoFilter));
    }

    [Test]
    public async Task Service_InvalidInputMissingStoreAndCancellation_AreResults()
    {
        var repository = new Mock<ILaboratoryRepository>(MockBehavior.Strict);
        var service = new CatalogService(repository.Object);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.That((await service.GetCatalogAsync(null)).Status, Is.EqualTo(CatalogReadStatus.InvalidInput));
        Assert.That((await service.GetCatalogAsync(NoFilter)).Status, Is.EqualTo(CatalogReadStatus.StorageUnavailable));
        Assert.That((await service.GetLaboratoryAsync(Guid.NewGuid())).Status, Is.EqualTo(CatalogReadStatus.StorageUnavailable));
        Assert.That((await service.GetCatalogAsync(NoFilter, cancellation.Token)).Status, Is.EqualTo(CatalogReadStatus.Cancelled));
        repository.VerifyNoOtherCalls();
    }

    [Test]
    public async Task Service_CancellationDuringRead_ReturnsCancelled()
    {
        using var cancellation = new CancellationTokenSource();
        var repository = new Mock<ILaboratoryRepository>();
        repository.Setup(repo => repo.ListAsync(cancellation.Token)).Returns(() =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<IReadOnlyList<Laboratory>>(cancellation.Token);
        });
        var service = new CatalogService(repository.Object, MetadataStore(new(MetadataReadStatus.NotFound)).Object);

        var result = await service.GetCatalogAsync(NoFilter, cancellation.Token);

        Assert.That(result.Status, Is.EqualTo(CatalogReadStatus.Cancelled));
        Assert.That(result.Value, Is.Null);
    }

    [TestCase("difficulty")]
    [TestCase("type")]
    [TestCase("missing-goal")]
    public async Task Service_InvalidPersistedMetadata_IsNotReportedAsMissing(string corruption)
    {
        // Exercise the actual store's restoration path; this is EF InMemory, not PostgreSQL.
        await using var db = new LaboratoryDbContext(new DbContextOptionsBuilder<LaboratoryDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var lab = NewLaboratory();
        db.Laboratories.Add(new LaboratoryRecord
        {
            Id = lab.Id, CourseId = CourseId, Title = lab.Title, CreatedBy = TeacherId,
            CreatedAt = DateTimeOffset.UtcNow,
            Goal = corruption == "missing-goal" ? null : "Stored objective",
            Difficulty = corruption == "difficulty" ? "UnknownDifficulty" : "Hard",
            Type = corruption == "type" ? "UnknownType" : "MfaAndSessions",
            Tags = ["test"]
        });
        await db.SaveChangesAsync();
        var repository = new InMemoryLaboratoryRepository();
        await repository.AddAsync(lab);
        var service = new CatalogService(repository, new PostgresLaboratoryStore(db));

        var list = await service.GetCatalogAsync(NoFilter);
        var detail = await service.GetLaboratoryAsync(lab.Id);

        Assert.Multiple(() =>
        {
            Assert.That(list.Status, Is.EqualTo(CatalogReadStatus.InvalidStoredData));
            Assert.That(detail.Status, Is.EqualTo(CatalogReadStatus.InvalidStoredData));
            Assert.That(list.Value, Is.Null);
            Assert.That(detail.Value, Is.Null);
        });
    }

    private static Mock<ILaboratoryMetadataStore> MetadataStore(MetadataReadResult result)
    {
        var store = new Mock<ILaboratoryMetadataStore>(MockBehavior.Strict);
        store.Setup(value => value.ReadMetadataAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(result);
        return store;
    }

    private static Laboratory NewLaboratory() => Laboratory.Create(CourseId, "Catalog failure test", TeacherId).Laboratory!;

    private static LaboratoryMetadata NewMetadata(Guid id) => LaboratoryMetadata.Create(
        id, "Stored objective", LaboratoryDifficulty.Hard, LaboratoryType.MfaAndSessions, ["test"]).Value!;

    private static Exception DatabaseFailure() => new TestDatabaseException();

    private sealed class TestDatabaseException : DbException
    {
        public TestDatabaseException() : base("private-database-host; Password=test-secret") { }
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, bool list, Guid id)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, list ? "/api/catalog/" : $"/api/catalog/{id:D}");
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={TeacherId:D}");
        return await client.SendAsync(request);
    }

    private static async Task<Laboratory> SeedAsync(WebApplicationFactory<Program> factory)
    {
        var lab = NewLaboratory();
        await factory.Services.GetRequiredService<InMemoryLaboratoryRepository>().AddAsync(lab);
        return lab;
    }

    private static WebApplicationFactory<Program> CreateFactory(
        ILaboratoryMetadataStore metadata, string? failingDependency = null, CourseRole role = CourseRole.Teacher)
        => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Authoring",
                "Host=localhost;Database=catalog_failure_test;Username=test;Password=test");
            builder.ConfigureTestServices(services =>
            {
                var sessions = new Mock<ISessionManager>();
                sessions.Setup(value => value.ValidateAsync(TeacherId.ToString("D"), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new ValidateSession(Guid.NewGuid(), TeacherId, AuthLevel.Active));
                services.RemoveAll<ISessionManager>();
                services.AddSingleton(sessions.Object);

                var accounts = new Mock<IAccountStatusReader>();
                accounts.Setup(value => value.FindAsync(TeacherId, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new AccountSnapshot(TeacherId, AccountStatus.Active));
                services.RemoveAll<IAccountStatusReader>();
                services.AddSingleton(accounts.Object);

                services.RemoveAll<ILaboratoryRepository>();
                services.AddSingleton<InMemoryLaboratoryRepository>();
                if (failingDependency == "repository")
                {
                    var repository = new Mock<ILaboratoryRepository>();
                    repository.Setup(value => value.ListAsync(It.IsAny<CancellationToken>()))
                        .Returns(Task.FromException<IReadOnlyList<Laboratory>>(DatabaseFailure()));
                    repository.Setup(value => value.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                        .Returns(Task.FromException<Laboratory?>(DatabaseFailure()));
                    services.AddSingleton(repository.Object);
                }
                else
                    services.AddSingleton<ILaboratoryRepository>(provider => provider.GetRequiredService<InMemoryLaboratoryRepository>());

                services.RemoveAll<ILaboratoryMetadataStore>();
                services.AddSingleton(metadata);

                var content = new Mock<ILabPublicContentReader>();
                if (failingDependency == "content")
                    content.Setup(value => value.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                        .Returns(ValueTask.FromException<LabPublicContent?>(DatabaseFailure()));
                else
                    content.Setup(value => value.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                        .ReturnsAsync((Guid id, CancellationToken _) => TestLabs.NewLab(
                            id, CourseId, TeacherId, LabVisibilityState.Draft, "Catalog failure test", "Public goal", []));
                services.RemoveAll<ILabPublicContentReader>();
                services.AddSingleton(content.Object);

                var membership = new Mock<ICourseMembership>();
                if (failingDependency == "membership")
                    membership.Setup(value => value.GetRoleAsync(CourseId, TeacherId, It.IsAny<CancellationToken>()))
                        .Returns(ValueTask.FromException<CourseRole>(DatabaseFailure()));
                else
                    membership.Setup(value => value.GetRoleAsync(CourseId, TeacherId, It.IsAny<CancellationToken>())).ReturnsAsync(role);
                services.RemoveAll<ICourseMembership>();
                services.AddSingleton(membership.Object);
            });
        });
}
