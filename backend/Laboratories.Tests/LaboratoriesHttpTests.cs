using Platform.Tests.LabVisibility;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Membership;
using Platform.Access.Infrastructure.Resources;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Api.Modules.Laboratories.Api;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Membership;
using Platform.LabVisibility.Infrastructure.Persistence;
using Platform.LabMetadata;

namespace Laboratories.Tests;

// HTTP testovi LAB-01 i LAB-03 API-ja nad stvarnim hostom u memoriji (WebApplicationFactory).
// Svaki test pravi svoj host, pa ima svoje prazno skladiste.
[TestFixture]
public sealed class LaboratoriesHttpTests
{
    private const string Route = "/api/laboratories/";
    private const string TestUserHeader = "X-Test-User";
    private const string Teacher = "marko:Teacher";
    private const string OtherTeacher = "jelena:Teacher";
    private const string Student = "ana:Student";

    // LAB-03: marko je nastavnik, a ana studentkinja na CourseId (postavlja LaboratoriesHostFactory).
    // Na OtherCourseId niko od njih nije clan.
    private static readonly Guid CourseId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly Guid OtherCourseId = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");

    // ---------- Provera pristupa pre endpoint-a (kostur) ----------

    [TestCase("GET", null, HttpStatusCode.Unauthorized)]
    [TestCase("POST", null, HttpStatusCode.Unauthorized)]
    [TestCase("GET", Student, HttpStatusCode.OK)]
    [TestCase("POST", Student, HttpStatusCode.Forbidden)]
    [TestCase("GET", Teacher, HttpStatusCode.OK)]
    [TestCase("GET", "ana:Unknown", HttpStatusCode.Unauthorized)]
    [TestCase("GET", "invalid", HttpStatusCode.Unauthorized)]
    public async Task Development_EnforcesAccessBeforeEndpoint(
        string method, string? testUser, HttpStatusCode expectedStatus)
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        using var request = CreateRequest(method, Route, testUser);

        using var response = await client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(expectedStatus));
        if (expectedStatus == HttpStatusCode.OK)
        {
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("[]"));
        }
    }

    [Test]
    public async Task Development_WithMultipleIdentityHeaders_Denies()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        using var request = CreateRequest("POST", Route, null);
        request.Headers.Add(TestUserHeader, new[] { Student, Teacher });

        using var response = await client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Development_IdentityDoesNotLeakBetweenRequests()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();

        using var teacherResponse = await client.SendAsync(CreateJsonRequest("POST", Route, Teacher, new { title = "Lab nastavnika", courseId = CourseId }));
        Assert.That(teacherResponse.StatusCode, Is.EqualTo(HttpStatusCode.Created));

        using var studentResponse = await client.SendAsync(CreateJsonRequest("POST", Route, Student, new { title = "Lab studenta", courseId = CourseId }));
        Assert.That(studentResponse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        using var anonymousResponse = await client.SendAsync(CreateJsonRequest("POST", Route, null, new { title = "Anonimni lab", courseId = CourseId }));
        Assert.That(anonymousResponse.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

        Assert.That(await StoredCountAsync(factory), Is.EqualTo(1));
    }

    [TestCase("Production", "GET", "/api/laboratories/")]
    [TestCase("Production", "POST", "/api/laboratories/")]
    [TestCase("Production", "GET", "/api/laboratories/11111111-1111-1111-1111-111111111111")]
    [TestCase("Production", "PATCH", "/api/laboratories/11111111-1111-1111-1111-111111111111/title")]
    [TestCase("Staging", "GET", "/api/laboratories/")]
    [TestCase("Staging", "POST", "/api/laboratories/")]
    [TestCase("Staging", "POST", "/api/labs/")]
    [TestCase("Staging", "PATCH", "/api/labs/11111111-1111-1111-1111-111111111111/title")]
    public async Task OutsideDevelopment_TestTeacherHeaderDoesNotGrantAccess(
        string environment, string method, string path)
    {
        using var factory = new LaboratoriesHostFactory(environment);
        using var client = factory.CreateClient();
        using var request = CreateJsonRequest(method, path, Teacher, new { title = "Ne sme proci" });

        using var response = await client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    // ---------- POST: kreiranje ----------

    [Test]
    public async Task PostLabs_WhenTeacherCreates_Returns201WithServerIdAndLocation()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(CreateJsonRequest("POST", Route, Teacher, new { title = "  RBAC i kontrola pristupa  ", courseId = CourseId }));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var created = await response.Content.ReadFromJsonAsync<LaboratoryResponse>();
        Assert.That(created, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(created!.Id, Is.Not.EqualTo(Guid.Empty));
            Assert.That(created.Title, Is.EqualTo("RBAC i kontrola pristupa"));
            Assert.That(created.Status, Is.EqualTo("Draft"));
            Assert.That(created.CreatedBy, Is.Not.EqualTo(Guid.Empty));
            Assert.That(response.Headers.Location?.OriginalString, Is.EqualTo($"/api/laboratories/{created.Id}"));
        });
    }

    [Test]
    public async Task CreateSaveLoadAndEditDraftMetadata_UsesRealLaboratoryRoutesWithoutPublicContent()
    {
        // Real Development host and central Access decision: do not replace IAccessDecision.
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        var metadataRepository = factory.Services.GetRequiredService<ILaboratoryMetadataRepository>();
        var demoCourseId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var demoTeacherId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        factory.Services.GetRequiredService<InMemoryCourseMembership>()
            .Set(demoCourseId, demoTeacherId, CourseRole.Teacher);
        const string demoTeacher = "11111111-1111-1111-1111-111111111111:Teacher";

        HttpRequestMessage CreateMetadataRequest(string method, string path, object? body = null)
        {
            var request = body is null
                ? CreateRequest(method, path, demoTeacher)
                : CreateJsonRequest(method, path, demoTeacher, body);
            return request;
        }

        using var createRequest = CreateMetadataRequest(
            "POST", Route, new { title = "LAB-02 draft", courseId = demoCourseId });
        using var createResponse = await client.SendAsync(createRequest);
        Assert.That(createResponse.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var created = await createResponse.Content.ReadFromJsonAsync<LaboratoryResponse>();
        Assert.That(created, Is.Not.Null);

        var metadataPath = $"{Route}{created!.Id}/metadata";
        using var saveRequest = CreateMetadataRequest("POST", metadataPath, new
        {
            objective = "Početni cilj laboratorije",
            difficulty = 0,
            type = 0,
            tags = new[] { "osnove" }
        });
        using var saveResponse = await client.SendAsync(saveRequest);
        Assert.That(saveResponse.StatusCode, Is.EqualTo(HttpStatusCode.Created));

        using var loadRequest = CreateMetadataRequest("GET", metadataPath);
        using var loadResponse = await client.SendAsync(loadRequest);
        Assert.That(loadResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var loaded = await loadResponse.Content.ReadFromJsonAsync<LaboratoryMetadataDetailResponse>();
        Assert.That(loaded, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(loaded!.Title, Is.EqualTo("LAB-02 draft"));
            Assert.That(loaded.Objective, Is.EqualTo("Početni cilj laboratorije"));
            Assert.That(loaded.Tags, Is.EqualTo(new[] { "osnove" }));
        });

        using var renameRequest = CreateMetadataRequest(
            "PATCH", $"{Route}{created.Id}/title", new { title = "Izmenjen LAB-02 draft" });
        using var renameResponse = await client.SendAsync(renameRequest);
        Assert.That(renameResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        using var editRequest = CreateMetadataRequest("PATCH", metadataPath, new
        {
            objective = "Izmenjeni cilj laboratorije",
            difficulty = 1,
            type = 3,
            tags = new[] { "izmena", "bezbednost" }
        });
        using var editResponse = await client.SendAsync(editRequest);
        Assert.That(editResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        using var reloadRequest = CreateMetadataRequest("GET", metadataPath);
        using var reloadResponse = await client.SendAsync(reloadRequest);
        Assert.That(reloadResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var reloaded = await reloadResponse.Content.ReadFromJsonAsync<LaboratoryMetadataDetailResponse>();
        Assert.That(reloaded, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(reloaded!.Title, Is.EqualTo("Izmenjen LAB-02 draft"));
            Assert.That(reloaded.Objective, Is.EqualTo("Izmenjeni cilj laboratorije"));
            Assert.That(reloaded.Tags, Is.EqualTo(new[] { "izmena", "bezbednost" }));
        });

        Assert.That(await metadataRepository.GetByLaboratoryIdAsync(created.Id), Is.Not.Null);
    }
    [Test]
    public async Task PostLabs_WhenStudentCreates_Returns403AndStoresNothing()
    {
        // LAB-03: ana je upisana na kurs, ali student ne pravi laboratorije.
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(CreateJsonRequest("POST", Route, Student, new { title = "Studentski pokusaj", courseId = CourseId }));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await StoredCountAsync(factory), Is.EqualTo(0));
    }

    // ---------- POST: vezivanje za kurs (LAB-03) ----------

    [Test]
    public async Task PostLabs_WhenTeacherCreatesOnOwnCourse_Returns201WithCourse()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();

        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Lab na kursu");

        Assert.That(created.CourseId, Is.EqualTo(CourseId));
        var repository = factory.Services.GetRequiredService<ILaboratoryRepository>();
        Assert.That((await repository.GetByIdAsync(created.Id))!.CourseId, Is.EqualTo(CourseId));
    }

    [TestCase(null)]
    [TestCase("00000000-0000-0000-0000-000000000000")]
    public async Task PostLabs_WithoutCourse_Returns400AndStoresNothing(string? courseId)
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(CreateJsonRequest("POST", Route, Teacher, new { title = "Bez kursa", courseId }));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain(LabErrorCodes.InvalidCourse));
        Assert.That(await StoredCountAsync(factory), Is.EqualTo(0));
    }

    [Test]
    public async Task PostLabs_WhenTeacherIsNotMemberOfCourse_Returns403AndStoresNothing()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(CreateJsonRequest("POST", Route, OtherTeacher, new { title = "Tudji kurs", courseId = CourseId }));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await StoredCountAsync(factory), Is.EqualTo(0));
    }

    [Test]
    public async Task PostLabs_WhenTeacherSwapsCourseId_Returns403AndStoresNothing()
    {
        // marko je nastavnik na CourseId; zamenom ID-a u telu ne moze da pravi na drugom kursu.
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(CreateJsonRequest("POST", Route, Teacher, new { title = "Zamenjen kurs", courseId = OtherCourseId }));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await StoredCountAsync(factory), Is.EqualTo(0));
    }

    [Test]
    public async Task PostLabs_DenialIsSameForExistingAndUnknownCourse()
    {
        // Odgovor ne sme da otkrije da li kurs postoji.
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        Guid unknownCourse = Guid.NewGuid();

        using var existing = await client.SendAsync(CreateJsonRequest("POST", Route, OtherTeacher, new { title = "Lab", courseId = CourseId }));
        using var unknown = await client.SendAsync(CreateJsonRequest("POST", Route, OtherTeacher, new { title = "Lab", courseId = unknownCourse }));
        string existingBody = await existing.Content.ReadAsStringAsync();
        string unknownBody = await unknown.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(existing.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(unknown.StatusCode, Is.EqualTo(existing.StatusCode));
            Assert.That(unknownBody, Is.EqualTo(existingBody));
            Assert.That(existingBody, Does.Not.Contain(CourseId.ToString()));
            Assert.That(unknownBody, Does.Not.Contain(unknownCourse.ToString()));
        });
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase(null)]
    public async Task PostLabs_WhenTitleIsMissingOrBlank_Returns400AndStoresNothing(string? invalidTitle)
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(CreateJsonRequest("POST", Route, Teacher, new { title = invalidTitle, courseId = CourseId }));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain(LabErrorCodes.InvalidTitle));
        Assert.That(await StoredCountAsync(factory), Is.EqualTo(0));
    }

    [Test]
    public async Task PostLabs_WhenTitleIsTooLong_Returns400AndStoresNothing()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(CreateJsonRequest("POST", Route, Teacher, new { title = new string('a', 201), courseId = CourseId }));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await StoredCountAsync(factory), Is.EqualTo(0));
    }

    [TestCase("{ not json", "application/json")]
    [TestCase("", "application/json")]
    [TestCase("[]", "application/json")]
    [TestCase("{\"title\":\"Lab\"}", "text/plain")]
    public async Task PostLabs_WhenBodyIsMalformed_Returns400WithoutInternalDetails(string body, string contentType)
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        using var request = CreateRequest("POST", Route, Teacher);
        request.Content = new StringContent(body, Encoding.UTF8, contentType);

        using var response = await client.SendAsync(request);
        string responseBody = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.Multiple(() =>
        {
            Assert.That(responseBody, Does.Contain(LabErrorCodes.InvalidBody));
            Assert.That(responseBody, Does.Not.Contain("Exception"));
            Assert.That(responseBody, Does.Not.Contain(" at "));
        });
        Assert.That(await StoredCountAsync(factory), Is.EqualTo(0));
    }

    [Test]
    public async Task PostLabs_WhenClientSendsOwnId_ServerIgnoresItAndAssignsNewId()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        Guid clientSuppliedId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        Guid clientSuppliedCreator = Guid.Parse("22222222-2222-2222-2222-222222222222");

        using var response = await client.SendAsync(CreateJsonRequest("POST", Route, Teacher, new
        {
            id = clientSuppliedId,
            title = "RBAC i kontrola pristupa",
            courseId = CourseId,
            createdBy = clientSuppliedCreator,
            status = "Archived",
            createdAt = "2000-01-01T00:00:00Z",
        }));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var created = await response.Content.ReadFromJsonAsync<LaboratoryResponse>();
        Assert.That(created, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(created!.Id, Is.Not.EqualTo(Guid.Empty));
            Assert.That(created.Id, Is.Not.EqualTo(clientSuppliedId));
            Assert.That(created.CreatedBy, Is.Not.EqualTo(clientSuppliedCreator));
            Assert.That(created.Status, Is.EqualTo("Draft"));
            Assert.That(created.CreatedAt.Year, Is.Not.EqualTo(2000));
            Assert.That(created.Title, Is.EqualTo("RBAC i kontrola pristupa"));
        });

        // Klijentski ID nije zavrsio ni u skladistu.
        var repository = factory.Services.GetRequiredService<ILaboratoryRepository>();
        Assert.That(await repository.GetByIdAsync(clientSuppliedId), Is.Null);
        Assert.That(await repository.GetByIdAsync(created!.Id), Is.Not.Null);
    }

    // Klijent pokusava da sam zada Id, autora i status, i to u razlicitim oblicima:
    // camelCase, PascalCase i status kao broj. Server mora sve da ignorise.
    [TestCase("{\"title\":\"Lab\",\"courseId\":\"cccccccc-cccc-cccc-cccc-cccccccccccc\",\"id\":\"11111111-1111-1111-1111-111111111111\",\"createdBy\":\"22222222-2222-2222-2222-222222222222\",\"status\":\"Archived\"}")]
    [TestCase("{\"Title\":\"Lab\",\"CourseId\":\"cccccccc-cccc-cccc-cccc-cccccccccccc\",\"Id\":\"11111111-1111-1111-1111-111111111111\",\"CreatedBy\":\"22222222-2222-2222-2222-222222222222\",\"Status\":\"Archived\"}")]
    [TestCase("{\"title\":\"Lab\",\"courseId\":\"cccccccc-cccc-cccc-cccc-cccccccccccc\",\"id\":\"11111111-1111-1111-1111-111111111111\",\"createdBy\":\"22222222-2222-2222-2222-222222222222\",\"status\":1}")]
    public async Task PostLabs_WhenClientSetsIdCreatorOrStatus_StoredLabHasServerValues(string body)
    {
        Guid clientSuppliedId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        Guid clientSuppliedCreator = Guid.Parse("22222222-2222-2222-2222-222222222222");
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        using var request = CreateRequest("POST", Route, Teacher);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var created = await response.Content.ReadFromJsonAsync<LaboratoryResponse>();
        Assert.That(created, Is.Not.Null);

        // Proverava se ono sto je stvarno sacuvano, ne samo odgovor servera.
        var repository = factory.Services.GetRequiredService<ILaboratoryRepository>();
        Laboratory? stored = await repository.GetByIdAsync(created!.Id);
        Assert.That(stored, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(stored!.Id, Is.Not.EqualTo(clientSuppliedId));
            Assert.That(stored.CreatedBy, Is.EqualTo(UserGuid("marko")));
            Assert.That(stored.CreatedBy, Is.Not.EqualTo(clientSuppliedCreator));
            Assert.That(stored.Status, Is.EqualTo(LabStatus.Draft));
        });
        Assert.That(await repository.GetByIdAsync(clientSuppliedId), Is.Null);
        Assert.That(await StoredCountAsync(factory), Is.EqualTo(1));
    }

    [Test]
    public async Task PostLabs_TwoCreatesWithSameTitle_GetDifferentIds()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();

        LaboratoryResponse first = await CreateLabAsync(client, Teacher, "Isti naslov");
        LaboratoryResponse second = await CreateLabAsync(client, Teacher, "Isti naslov");

        Assert.That(second.Id, Is.Not.EqualTo(first.Id));
    }

    [Test]
    public async Task PostLabs_ThroughAliasRoute_UsesSameChecks()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();

        using var teacher = await client.SendAsync(CreateJsonRequest("POST", "/api/labs", Teacher, new { title = "Preko aliasa", courseId = CourseId }));
        using var student = await client.SendAsync(CreateJsonRequest("POST", "/api/labs", Student, new { title = "Preko aliasa", courseId = CourseId }));

        Assert.Multiple(() =>
        {
            Assert.That(teacher.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            Assert.That(teacher.Headers.Location?.OriginalString, Does.StartWith("/api/laboratories/"));
            Assert.That(student.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    // ---------- GET /{id}: citanje ----------

    [Test]
    public async Task GetLabById_WhenOwnerReads_Returns200WithSameData()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Analiza logova");

        using var response = await client.SendAsync(CreateRequest("GET", $"{Route}{created.Id}", Teacher));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var read = await response.Content.ReadFromJsonAsync<LaboratoryResponse>();
        Assert.That(read, Is.EqualTo(created));
    }

    [Test]
    public async Task GetLabById_WhenIdDoesNotExist_Returns404WithoutInternalDetails()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        Guid missingId = Guid.NewGuid();

        using var response = await client.SendAsync(CreateRequest("GET", $"{Route}{missingId}", Teacher));
        string body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.Multiple(() =>
        {
            Assert.That(body, Does.Contain(LabErrorCodes.NotFound));
            Assert.That(body, Does.Not.Contain(missingId.ToString()));
            Assert.That(body, Does.Not.Contain("Exception"));
            Assert.That(body, Does.Not.Contain(" at "));
        });
    }

    [Test]
    public async Task GetLabById_WhenLabBelongsToAnotherTeacher_Returns404SameAsMissing()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Tudji nacrt");

        using var foreign = await client.SendAsync(CreateRequest("GET", $"{Route}{created.Id}", OtherTeacher));
        using var missing = await client.SendAsync(CreateRequest("GET", $"{Route}{Guid.NewGuid()}", OtherTeacher));
        string foreignBody = await foreign.Content.ReadAsStringAsync();
        string missingBody = await missing.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(foreign.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(foreignBody, Is.EqualTo(missingBody));
            Assert.That(foreignBody, Does.Not.Contain("Tudji nacrt"));
            Assert.That(foreignBody, Does.Not.Contain(created.Id.ToString()));
        });
    }

    [Test]
    public async Task GetLabById_WhenStudentReadsDraft_Returns404SameAsMissing()
    {
        // LAB-03 (KT2): student kursa vise ne staje na 403; nacrt mu se ne otvara (LAB-04),
        // a odgovor je isti kao za nepostojecu laboratoriju.
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Nacrt nije za studente");

        using var draft = await client.SendAsync(CreateRequest("GET", $"{Route}{created.Id}", Student));
        using var missing = await client.SendAsync(CreateRequest("GET", $"{Route}{Guid.NewGuid()}", Student));
        string draftBody = await draft.Content.ReadAsStringAsync();
        string missingBody = await missing.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(draft.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(draftBody, Is.EqualTo(missingBody));
            Assert.That(draftBody, Does.Not.Contain("Nacrt nije za studente"));
            Assert.That(draftBody, Does.Not.Contain(created.Id.ToString()));
        });
    }

    [Test]
    public async Task GetLabById_WhenAnonymous_Returns401()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Bez identiteta");

        using var response = await client.SendAsync(CreateRequest("GET", $"{Route}{created.Id}", null));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [TestCase("not-a-guid")]
    [TestCase("00000000-0000-0000-0000-00000000000Z")]
    [TestCase("1%27%20OR%20%271%27%3D%271")]
    public async Task GetLabById_WhenIdIsNotAGuid_Returns404(string rawId)
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(CreateRequest("GET", $"{Route}{rawId}", Teacher));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    // ---------- GET /{id}: provera konteksta pri otvaranju (LAB-03) ----------
    // KT2: student kursa prolazi RequireLabAccess(Read); kurs i objavljenost odlucuje LaboratoryService.

    [Test]
    public async Task GetLabById_WhenCourseTeacherOpens_Returns200WithCourse()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Otvaranje na kursu");

        using var response = await client.SendAsync(CreateRequest("GET", $"{Route}{created.Id}", Teacher));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var read = await response.Content.ReadFromJsonAsync<LaboratoryResponse>();
        Assert.That(read!.CourseId, Is.EqualTo(CourseId));
    }

    [Test]
    public async Task GetLabById_WhenTeacherOfOtherCourseOpens_Returns404SameAsMissing()
    {
        // jelena prolazi globalnu proveru (Teacher), ali je nastavnica na drugom kursu.
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        factory.Services.GetRequiredService<InMemoryCourseMembership>()
            .Set(OtherCourseId, UserGuid("jelena"), CourseRole.Teacher);
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Lab drugog kursa");

        using var foreign = await client.SendAsync(CreateRequest("GET", $"{Route}{created.Id}", OtherTeacher));
        using var missing = await client.SendAsync(CreateRequest("GET", $"{Route}{Guid.NewGuid()}", OtherTeacher));
        string foreignBody = await foreign.Content.ReadAsStringAsync();
        string missingBody = await missing.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(foreign.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(missing.StatusCode, Is.EqualTo(foreign.StatusCode));
            Assert.That(foreignBody, Is.EqualTo(missingBody));
            Assert.That(foreignBody, Does.Not.Contain("Lab drugog kursa"));
            Assert.That(foreignBody, Does.Not.Contain(created.Id.ToString()));
            Assert.That(foreignBody, Does.Not.Contain(CourseId.ToString()));
        });
    }

    // ---------- GET /{id}: student kursa i objavljena laboratorija (LAB-03, KT2) ----------

    [Test]
    public async Task GetLabById_WhenCourseStudentOpensPublishedLab_Returns200()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Objavljena vezba");
        Publish(factory, created, CourseId);

        using var response = await client.SendAsync(CreateRequest("GET", $"{Route}{created.Id}", Student));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var read = await response.Content.ReadFromJsonAsync<LaboratoryResponse>();
        Assert.That(read!.Id, Is.EqualTo(created.Id));
    }

    [Test]
    public async Task GetLabById_WhenStudentOfOtherCourseOpensPublishedLab_Returns404SameAsMissing()
    {
        // luka je student drugog kursa i zna ID objavljene laboratorije.
        const string OtherStudent = "luka:Student";
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        factory.Services.GetRequiredService<InMemoryCourseMembership>()
            .Set(OtherCourseId, UserGuid("luka"), CourseRole.Student);
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Objavljena vezba");
        Publish(factory, created, CourseId);

        using var foreign = await client.SendAsync(CreateRequest("GET", $"{Route}{created.Id}", OtherStudent));
        using var missing = await client.SendAsync(CreateRequest("GET", $"{Route}{Guid.NewGuid()}", OtherStudent));
        string foreignBody = await foreign.Content.ReadAsStringAsync();
        string missingBody = await missing.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(foreign.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(foreignBody, Is.EqualTo(missingBody));
            Assert.That(foreignBody, Does.Not.Contain("Objavljena vezba"));
        });
    }

    [Test]
    public async Task GetLabById_WhenStudentIsAnonymous_Returns401()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Objavljena vezba");
        Publish(factory, created, CourseId);

        using var response = await client.SendAsync(CreateRequest("GET", $"{Route}{created.Id}", null));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task GetLabById_WhenTeacherAuthorOpensDraft_Returns200()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Nacrt nastavnika");

        using var response = await client.SendAsync(CreateRequest("GET", $"{Route}{created.Id}", Teacher));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task GetLabById_WhenCourseTeacherAuthorUsesStudentPlatformRole_OpensOwnDraft()
    {
        // Odlucuje uloga na kursu (specifikacija, pogl. 2): marko je na kursu nastavnik i autor,
        // pa otvara svoj nacrt i kad salje platformsku ulogu Student.
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Nacrt nastavnika");

        using var response = await client.SendAsync(CreateRequest("GET", $"{Route}{created.Id}", "marko:Student"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task GetLabById_WhenCourseStudentOpensArchivedContent_Returns404SameAsMissing()
    {
        // LAB-03 (review #304): povucen (Archived) javni sadrzaj nije objavljen za studenta.
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Povucena vezba");
        Publish(factory, created, CourseId, LabVisibilityState.Archived);

        using var archived = await client.SendAsync(CreateRequest("GET", $"{Route}{created.Id}", Student));
        using var missing = await client.SendAsync(CreateRequest("GET", $"{Route}{Guid.NewGuid()}", Student));
        string archivedBody = await archived.Content.ReadAsStringAsync();
        string missingBody = await missing.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(archived.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(archivedBody, Is.EqualTo(missingBody));
            Assert.That(archivedBody, Does.Not.Contain("Povucena vezba"));
        });
    }

    // Upisuje javni sadrzaj laboratorije (LabVisibility, isti izvor kao katalog); podrazumevano objavljen.
    private static void Publish(WebApplicationFactory<Program> factory, LaboratoryResponse lab, Guid courseId,
        LabVisibilityState state = LabVisibilityState.Published) =>
        factory.Services.GetRequiredService<InMemoryLabPublicContentReader>().Save(LabPublicContent.Create(
            lab.Id, courseId, lab.CreatedBy, state, lab.Title, "Cilj vezbe", []).RequireSuccess());

    // ---------- PATCH /{id}/title: preimenovanje ----------

    [Test]
    public async Task PatchLabTitle_WhenTeacherRenamesLab_UpdatesTitleAndKeepsSameId()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Stari naslov");

        using var patch = await client.SendAsync(CreateJsonRequest("PATCH", $"{Route}{created.Id}/title", Teacher, new { title = "Novi naslov" }));

        Assert.That(patch.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var updated = await patch.Content.ReadFromJsonAsync<LaboratoryResponse>();
        Assert.That(updated, Is.Not.Null);
        Assert.That(updated, Is.EqualTo(created with { Title = "Novi naslov" }));

        // Izmena je sacuvana: ponovno citanje vraca novi naslov pod istim ID-em.
        var read = await client.SendAsync(CreateRequest("GET", $"{Route}{created.Id}", Teacher));
        Assert.That(await read.Content.ReadFromJsonAsync<LaboratoryResponse>(), Is.EqualTo(updated));
    }

    [Test]
    public async Task PatchLabTitle_RenamedTwice_IdStaysTheSame()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Verzija 1");

        foreach (string title in new[] { "Verzija 2", "Verzija 3" })
        {
            using var patch = await client.SendAsync(CreateJsonRequest("PATCH", $"{Route}{created.Id}/title", Teacher, new { title }));
            var updated = await patch.Content.ReadFromJsonAsync<LaboratoryResponse>();
            Assert.That(updated!.Id, Is.EqualTo(created.Id));
        }

        Assert.That(await StoredCountAsync(factory), Is.EqualTo(1));
    }

    [Test]
    public async Task PatchLabTitle_WhenStudentRenames_Returns403AndKeepsTitle()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Originalni naslov");

        using var patch = await client.SendAsync(CreateJsonRequest("PATCH", $"{Route}{created.Id}/title", Student, new { title = "Hakovano" }));

        Assert.That(patch.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await StoredTitleAsync(factory, created.Id), Is.EqualTo("Originalni naslov"));
    }

    [Test]
    public async Task PatchLabTitle_WhenAnotherTeacherRenames_Returns404AndKeepsTitle()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Originalni naslov");

        using var patch = await client.SendAsync(CreateJsonRequest("PATCH", $"{Route}{created.Id}/title", OtherTeacher, new { title = "Tudja izmena" }));

        Assert.That(patch.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await StoredTitleAsync(factory, created.Id), Is.EqualTo("Originalni naslov"));
    }

    // Tudja laboratorija namerno vraca 404, a ne 403: odgovor mora biti isti kao za nepostojecu,
    // da napadac pogadjanjem ID-eva ne moze da sazna koje laboratorije postoje (IDOR, SEC-01).
    // Vazi i za drugog nastavnika istog kursa: menja samo autor laboratorije.
    [TestCase(false)]
    [TestCase(true)]
    public async Task PatchLabTitle_ForeignLab_ReturnsSameResponseAsMissingAndKeepsTitle(bool otherTeacherOnSameCourse)
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        if (otherTeacherOnSameCourse)
        {
            factory.Services.GetRequiredService<InMemoryCourseMembership>()
                .Set(CourseId, UserGuid("jelena"), CourseRole.Teacher);
        }

        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Originalni naslov");

        using var foreign = await client.SendAsync(CreateJsonRequest("PATCH", $"{Route}{created.Id}/title", OtherTeacher, new { title = "Tudja izmena" }));
        using var missing = await client.SendAsync(CreateJsonRequest("PATCH", $"{Route}{Guid.NewGuid()}/title", OtherTeacher, new { title = "Tudja izmena" }));
        string foreignBody = await foreign.Content.ReadAsStringAsync();
        string missingBody = await missing.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(foreign.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(missing.StatusCode, Is.EqualTo(foreign.StatusCode));
            Assert.That(foreignBody, Is.EqualTo(missingBody));
            Assert.That(foreignBody, Does.Not.Contain("Originalni naslov"));
            Assert.That(foreignBody, Does.Not.Contain(created.Id.ToString()));
        });
        Assert.That(await StoredTitleAsync(factory, created.Id), Is.EqualTo("Originalni naslov"));
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase(null)]
    public async Task PatchLabTitle_WhenTitleIsInvalid_Returns400AndKeepsTitle(string? invalidTitle)
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Originalni naslov");

        using var patch = await client.SendAsync(CreateJsonRequest("PATCH", $"{Route}{created.Id}/title", Teacher, new { title = invalidTitle }));

        Assert.That(patch.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await patch.Content.ReadAsStringAsync(), Does.Contain(LabErrorCodes.InvalidTitle));
        Assert.That(await StoredTitleAsync(factory, created.Id), Is.EqualTo("Originalni naslov"));
    }

    [TestCase("{ not json", "application/json")]
    [TestCase("", "application/json")]
    [TestCase("[]", "application/json")]
    [TestCase("{\"title\":\"Novi naslov\"}", "text/plain")]
    public async Task PatchLabTitle_WhenBodyIsMalformed_Returns400AndKeepsTitle(string body, string contentType)
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Originalni naslov");
        using var request = CreateRequest("PATCH", $"{Route}{created.Id}/title", Teacher);
        request.Content = new StringContent(body, Encoding.UTF8, contentType);

        using var response = await client.SendAsync(request);
        string responseBody = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.Multiple(() =>
        {
            Assert.That(responseBody, Does.Contain(LabErrorCodes.InvalidBody));
            Assert.That(responseBody, Does.Not.Contain("Exception"));
            Assert.That(responseBody, Does.Not.Contain(" at "));
        });
        Assert.That(await StoredTitleAsync(factory, created.Id), Is.EqualTo("Originalni naslov"));
    }

    [Test]
    public async Task PatchLabTitle_WhenLabDoesNotExist_Returns404()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();

        using var patch = await client.SendAsync(CreateJsonRequest("PATCH", $"{Route}{Guid.NewGuid()}/title", Teacher, new { title = "Novi naslov" }));

        Assert.That(patch.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await StoredCountAsync(factory), Is.EqualTo(0));
    }

    [Test]
    public async Task PatchLabTitle_CannotChangeIdCreatorOrCourseThroughBody()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Stari naslov");

        using var patch = await client.SendAsync(CreateJsonRequest("PATCH", $"{Route}{created.Id}/title", Teacher, new
        {
            id = Guid.NewGuid(),
            courseId = OtherCourseId,
            createdBy = Guid.NewGuid(),
            status = "Archived",
            title = "Novi naslov",
        }));

        var updated = await patch.Content.ReadFromJsonAsync<LaboratoryResponse>();
        Assert.That(updated, Is.EqualTo(created with { Title = "Novi naslov" }));
    }

    // ---------- Poruke o greskama ne otkrivaju interne detalje ----------

    // Za svaki tip odbijanja (400, 401, 403, 404) proverava se da odgovor:
    //  - ima samo poznata polja (kod i poruka, ili standardni ProblemDetails),
    //  - ne sadrzi tip izuzetka, stack trace ni imena internih klasa,
    //  - ne vraca nazad unos klijenta ni podatke o tudjoj laboratoriji ili kursu,
    //  - nista ne menja u skladistu.
    [TestCase(ErrorScenario.InvalidTitle, HttpStatusCode.BadRequest)]
    [TestCase(ErrorScenario.InvalidCourse, HttpStatusCode.BadRequest)]
    [TestCase(ErrorScenario.InvalidBody, HttpStatusCode.BadRequest)]
    [TestCase(ErrorScenario.Unauthenticated, HttpStatusCode.Unauthorized)]
    [TestCase(ErrorScenario.ForbiddenRole, HttpStatusCode.Forbidden)]
    [TestCase(ErrorScenario.ForbiddenCourse, HttpStatusCode.Forbidden)]
    [TestCase(ErrorScenario.NotFoundMissing, HttpStatusCode.NotFound)]
    [TestCase(ErrorScenario.NotFoundForeign, HttpStatusCode.NotFound)]
    public async Task ErrorResponses_DoNotRevealInternalDetailsOrInput(ErrorScenario scenario, HttpStatusCode expectedStatus)
    {
        const string secretTitle = "Tajni nacrt nastavnika";
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse lab = await CreateLabAsync(client, Teacher, secretTitle);
        string probe = $"probe-{Guid.NewGuid():N}";
        Guid missingId = Guid.NewGuid();

        HttpRequestMessage? scenarioRequest = scenario switch
        {
            ErrorScenario.InvalidTitle => CreateJsonRequest("POST", Route, Teacher, new { title = probe + new string('x', 201), courseId = CourseId }),
            ErrorScenario.InvalidCourse => CreateJsonRequest("POST", Route, Teacher, new { title = probe, courseId = (Guid?)null }),
            ErrorScenario.InvalidBody => CreateRawRequest("POST", Route, Teacher, "{\"title\":\"" + probe),
            ErrorScenario.Unauthenticated => CreateRequest("GET", $"{Route}{lab.Id}", null),
            ErrorScenario.ForbiddenRole => CreateJsonRequest("PATCH", $"{Route}{lab.Id}/title", Student, new { title = probe }),
            ErrorScenario.ForbiddenCourse => CreateJsonRequest("POST", Route, OtherTeacher, new { title = probe, courseId = CourseId }),
            ErrorScenario.NotFoundMissing => CreateRequest("GET", $"{Route}{missingId}", Teacher),
            ErrorScenario.NotFoundForeign => CreateJsonRequest("PATCH", $"{Route}{lab.Id}/title", OtherTeacher, new { title = probe }),
            _ => null,
        };
        Assert.That(scenarioRequest, Is.Not.Null, $"Nepoznat scenario: {scenario}");
        using HttpRequestMessage request = scenarioRequest!;

        using var response = await client.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(expectedStatus));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Does.EndWith("json"));
        using JsonDocument json = JsonDocument.Parse(body);
        Assert.That(json.RootElement.ValueKind, Is.EqualTo(JsonValueKind.Object));
        Assert.Multiple(() =>
        {
            foreach (JsonProperty property in json.RootElement.EnumerateObject())
            {
                Assert.That(AllowedErrorFields, Does.Contain(property.Name), $"Neocekivano polje u odgovoru: {property.Name}");
            }

            foreach (string marker in InternalMarkers)
            {
                Assert.That(body, Does.Not.Contain(marker));
            }

            Assert.That(body, Does.Not.Contain(probe));
            Assert.That(body, Does.Not.Contain(secretTitle));
            Assert.That(body, Does.Not.Contain(lab.Id.ToString()));
            Assert.That(body, Does.Not.Contain(CourseId.ToString()));
            Assert.That(body, Does.Not.Contain(missingId.ToString()));
        });

        // Odbijen zahtev nista ne menja.
        Assert.That(await StoredCountAsync(factory), Is.EqualTo(1));
        Assert.That(await StoredTitleAsync(factory, lab.Id), Is.EqualTo(secretTitle));
    }

    // ---------- PATCH /{id}/title: pravilo vezano za kurs (LAB-03, KT2) ----------
    // Platformski Student i dalje dobija 403 iz globalne provere (PatchLabTitle_WhenStudentRenames_Returns403AndKeepsTitle).

    [Test]
    public async Task PatchLabTitle_WhenCourseTeacherIsNotAuthor_Returns404SameAsMissingAndKeepsTitle()
    {
        // jelena je nastavnica ISTOG kursa, ali nije autor.
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        factory.Services.GetRequiredService<InMemoryCourseMembership>()
            .Set(CourseId, UserGuid("jelena"), CourseRole.Teacher);
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Originalni naslov");

        using var foreign = await client.SendAsync(CreateJsonRequest("PATCH", $"{Route}{created.Id}/title", OtherTeacher, new { title = "Tudja izmena" }));
        using var missing = await client.SendAsync(CreateJsonRequest("PATCH", $"{Route}{Guid.NewGuid()}/title", OtherTeacher, new { title = "Tudja izmena" }));
        string foreignBody = await foreign.Content.ReadAsStringAsync();
        string missingBody = await missing.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(foreign.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(foreignBody, Is.EqualTo(missingBody));
            Assert.That(foreignBody, Does.Not.Contain("Originalni naslov"));
        });
        Assert.That(await StoredTitleAsync(factory, created.Id), Is.EqualTo("Originalni naslov"));
    }

    [Test]
    public async Task PatchLabTitle_WhenTeacherRoleUserIsStudentOnCourse_Returns404AndKeepsTitle()
    {
        // petar prolazi globalnu proveru (platformski Teacher), ali je na kursu laboratorije student.
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        factory.Services.GetRequiredService<InMemoryCourseMembership>()
            .Set(CourseId, UserGuid("petar"), CourseRole.Student);
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Originalni naslov");

        using var patch = await client.SendAsync(CreateJsonRequest("PATCH", $"{Route}{created.Id}/title", "petar:Teacher", new { title = "Studentska izmena" }));

        Assert.That(patch.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await StoredTitleAsync(factory, created.Id), Is.EqualTo("Originalni naslov"));
    }

    [Test]
    public async Task PatchLabTitle_WhenAuthorLeftCourse_Returns404AndKeepsTitle()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Originalni naslov");
        factory.Services.GetRequiredService<InMemoryCourseMembership>()
            .Set(CourseId, UserGuid("marko"), CourseRole.None);

        using var patch = await client.SendAsync(CreateJsonRequest("PATCH", $"{Route}{created.Id}/title", Teacher, new { title = "Novi naslov" }));

        Assert.That(patch.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await StoredTitleAsync(factory, created.Id), Is.EqualTo("Originalni naslov"));
    }

    [Test]
    public async Task PatchLabTitle_WhenAnonymous_Returns401AndKeepsTitle()
    {
        using var factory = new LaboratoriesHostFactory("Development");
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Originalni naslov");

        using var patch = await client.SendAsync(CreateJsonRequest("PATCH", $"{Route}{created.Id}/title", null, new { title = "Anonimna izmena" }));

        Assert.That(patch.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await StoredTitleAsync(factory, created.Id), Is.EqualTo("Originalni naslov"));
    }

    // ---------- Audit odbijanja kroz HTTP (LAB-03, KT2) ----------
    // Centralni IAuditWriter se zamenjuje beleznim; odgovor korisniku ostaje isti.

    [Test]
    public async Task Audit_WhenOpenIsDeniedOverHttp_RecordsAccessDeniedAndKeepsSame404()
    {
        var writer = new RecordingAuditWriter();
        using var factory = new LaboratoriesHostFactory("Development", services => UseAuditWriter(services, writer));
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Tudji nacrt");

        using var denied = await client.SendAsync(CreateRequest("GET", $"{Route}{created.Id}", OtherTeacher));
        using var missing = await client.SendAsync(CreateRequest("GET", $"{Route}{Guid.NewGuid()}", OtherTeacher));
        string deniedBody = await denied.Content.ReadAsStringAsync();
        string missingBody = await missing.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(deniedBody, Is.EqualTo(missingBody));
            Assert.That(deniedBody, Does.Not.Contain("not_course_member"));
        });
        Assert.That(writer.Lab03Denials(), Is.EqualTo(new[] { ("laboratory.read", "lab03.not_course_member") }));
    }

    [Test]
    public async Task Audit_WhenRenameIsDeniedOverHttp_RecordsAccessDeniedAndKeeps404()
    {
        var writer = new RecordingAuditWriter();
        using var factory = new LaboratoriesHostFactory("Development", services => UseAuditWriter(services, writer));
        using var client = factory.CreateClient();
        factory.Services.GetRequiredService<InMemoryCourseMembership>()
            .Set(CourseId, UserGuid("jelena"), CourseRole.Teacher);
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Originalni naslov");

        using var patch = await client.SendAsync(CreateJsonRequest("PATCH", $"{Route}{created.Id}/title", OtherTeacher, new { title = "Tudja izmena" }));

        Assert.That(patch.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await patch.Content.ReadAsStringAsync(), Does.Not.Contain("not_owner"));
        Assert.That(writer.Lab03Denials(), Is.EqualTo(new[] { ("laboratory.rename", "lab03.not_owner") }));
    }

    [Test]
    public async Task Audit_WhenCreateIsDeniedOverHttp_RecordsAccessDeniedAndKeeps403()
    {
        var writer = new RecordingAuditWriter();
        using var factory = new LaboratoriesHostFactory("Development", services => UseAuditWriter(services, writer));
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(CreateJsonRequest("POST", Route, OtherTeacher, new { title = "Tudji kurs", courseId = CourseId }));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Not.Contain("not_course_teacher"));
        Assert.That(writer.Lab03Denials(), Is.EqualTo(new[] { ("laboratory.create", "lab03.not_course_teacher") }));
    }

    [Test]
    public async Task Audit_WhenTeacherAuthorWorks_RecordsNoLab03Denial()
    {
        var writer = new RecordingAuditWriter();
        using var factory = new LaboratoriesHostFactory("Development", services => UseAuditWriter(services, writer));
        using var client = factory.CreateClient();
        LaboratoryResponse created = await CreateLabAsync(client, Teacher, "Moja vezba");

        using var read = await client.SendAsync(CreateRequest("GET", $"{Route}{created.Id}", Teacher));
        using var patch = await client.SendAsync(CreateJsonRequest("PATCH", $"{Route}{created.Id}/title", Teacher, new { title = "Novi naslov" }));

        Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(patch.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(writer.Lab03Denials(), Is.Empty);
    }

    private static void UseAuditWriter(IServiceCollection services, RecordingAuditWriter writer)
    {
        services.RemoveAll<Platform.Audit.Contracts.IAuditWriter>();
        services.AddSingleton<Platform.Audit.Contracts.IAuditWriter>(writer);
    }

    // Pamti sve audit dogadjaje; Lab03Denials vraca samo access.denied sa lab03.* politikom.
    private sealed class RecordingAuditWriter : Platform.Audit.Contracts.IAuditWriter
    {
        private readonly List<Platform.Audit.Contracts.AuditEventDraft> _drafts = new();

        public ValueTask<Platform.Audit.Contracts.AuditWriteResult> WriteAsync(
            Platform.Audit.Contracts.AuditEventDraft draft, CancellationToken cancellationToken = default)
        {
            lock (_drafts)
            {
                _drafts.Add(draft);
            }

            return ValueTask.FromResult(Platform.Audit.Contracts.AuditWriteResult.Recorded(Guid.NewGuid()));
        }

        public (string Action, string PolicyId)[] Lab03Denials()
        {
            lock (_drafts)
            {
                return _drafts
                    .Where(d => d.EventType == Platform.Audit.Contracts.AuditEventTypes.AccessDenied
                        && d.Details is not null
                        && d.Details.TryGetValue("policyId", out string? policyId)
                        && policyId.StartsWith("lab03.", StringComparison.Ordinal))
                    .Select(d => (d.Details!["action"], d.Details["policyId"]))
                    .ToArray();
            }
        }
    }

    // ---------- Neocekivana greska ----------

    [Test]
    public async Task WhenStorageIsUnavailable_Returns500WithoutInternalDetails()
    {
        using var factory = new LaboratoriesHostFactory("Development", services =>
            services.AddSingleton<ILaboratoryRepository, UnavailableResultRepository>());
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(CreateJsonRequest("POST", Route, Teacher, new { title = "Pad skladista", courseId = CourseId }));
        string body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError));
        Assert.Multiple(() =>
        {
            Assert.That(body, Does.Not.Contain("Pad skladista"));
            Assert.That(body, Does.Not.Contain("Unavailable"));
            Assert.That(body, Does.Not.Contain("Repository"));
            Assert.That(body, Does.Not.Contain("Exception"));
            Assert.That(body, Does.Not.Contain(" at "));
            Assert.That(body, Does.Contain("traceId"));
        });
    }

    // ---------- Pomocne metode ----------

    private static async Task<LaboratoryResponse> CreateLabAsync(HttpClient client, string user, string title)
    {
        using var response = await client.SendAsync(CreateJsonRequest("POST", Route, user, new { title, courseId = CourseId }));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var created = await response.Content.ReadFromJsonAsync<LaboratoryResponse>();
        Assert.That(created, Is.Not.Null);
        return created!;
    }

    private static async Task<int> StoredCountAsync(WebApplicationFactory<Program> factory) =>
        (await factory.Services.GetRequiredService<ILaboratoryRepository>().ListAsync()).Count;

    private static async Task<string?> StoredTitleAsync(WebApplicationFactory<Program> factory, Guid id) =>
        (await factory.Services.GetRequiredService<ILaboratoryRepository>().GetByIdAsync(id))?.Title;

    private static HttpRequestMessage CreateRequest(string method, string path, string? testUser)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (testUser is not null)
        {
            request.Headers.Add(TestUserHeader, testUser);
        }

        return request;
    }

    private static HttpRequestMessage CreateJsonRequest(string method, string path, string? testUser, object body)
    {
        HttpRequestMessage request = CreateRequest(method, path, testUser);
        request.Content = JsonContent.Create(body);
        return request;
    }

    private static HttpRequestMessage CreateRawRequest(string method, string path, string? testUser, string body)
    {
        HttpRequestMessage request = CreateRequest(method, path, testUser);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return request;
    }

    // Polja koja odgovor o gresci sme da ima: nas ApiErrorResponse (code, message)
    // ili standardni ProblemDetails (type, title, status) sa ID-em zahteva za podrsku.
    private static readonly string[] AllowedErrorFields =
        ["code", "message", "type", "title", "status", "traceId", "correlationId"];

    // Tragovi internih detalja koji nikad ne smeju da stignu do klijenta.
    private static readonly string[] InternalMarkers =
        ["Exception", " at ", "StackTrace", "Platform.", "System.", "Microsoft.", "Npgsql"];

    public enum ErrorScenario
    {
        InvalidTitle,
        InvalidCourse,
        InvalidBody,
        Unauthenticated,
        ForbiddenRole,
        ForbiddenCourse,
        NotFoundMissing,
        NotFoundForeign,
    }

    private sealed class LaboratoriesHostFactory(
        string environment, Action<IServiceCollection>? testServices = null) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            builder.ConfigureLogging(logging => logging.ClearProviders());
            if (testServices is not null)
            {
                builder.ConfigureTestServices(testServices);
            }
        }

        // LAB-03: clanstvo na test kursu za svaki host.
        protected override IHost CreateHost(IHostBuilder builder)
        {
            IHost host = base.CreateHost(builder);
            var membership = host.Services.GetRequiredService<InMemoryCourseMembership>();
            membership.Set(CourseId, UserGuid("marko"), CourseRole.Teacher);
            membership.Set(CourseId, UserGuid("ana"), CourseRole.Student);
            return host;
        }
    }

    // Isti Guid koji LaboratoryService dobija iz X-Test-User zaglavlja (CallerId).
    private static Guid UserGuid(string userId) => CallerId.From(new TestUser(userId))!.Value;

    private sealed class TestUser(string userId) : IIdentityContext
    {
        public bool IsAuthenticated => true;
        public string? UserId { get; } = userId;
        public PlatformRole? Role => null;
    }

    // Skladiste koje nije dostupno: svaka operacija vraca neuspesan rezultat (Result pattern),
    // bez bacanja izuzetaka, kao UnavailableLaboratoryRepository van Development okruzenja.
    private sealed class UnavailableResultRepository : ILaboratoryRepository
    {
        public Task<RepositoryResult> AddAsync(Laboratory laboratory, CancellationToken cancellationToken = default) =>
            Task.FromResult(RepositoryResult.Unavailable);
        public Task<Laboratory?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult<Laboratory?>(null);
        public Task<IReadOnlyList<Laboratory>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Laboratory>>([]);
        public Task<RepositoryResult> UpdateAsync(Laboratory laboratory, CancellationToken cancellationToken = default) =>
            Task.FromResult(RepositoryResult.Unavailable);
        public Task<RepositoryResult<LabRevision>> AddRevisionAsync(Guid laboratoryId, CancellationToken cancellationToken = default) =>
            Task.FromResult(RepositoryResult<LabRevision>.Unavailable);
        public Task<RepositoryResult<IReadOnlyList<LabRevision>>> GetRevisionsAsync(Guid laboratoryId, CancellationToken cancellationToken = default) =>
            Task.FromResult(RepositoryResult<IReadOnlyList<LabRevision>>.Unavailable);
    }
}