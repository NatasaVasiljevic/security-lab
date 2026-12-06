using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.Api.Security.RevisionAuthorization;
using Platform.Audit.Composition;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Persistence;
using Platform.Laboratories.Domain.Models;
using Platform.Laboratories.Infrastructure.Composition;
using Platform.Laboratories.Infrastructure.Persistence;
using Platform.LaboratoryPersistence.Composition;
using Platform.LaboratoryPersistence.Infrastructure.Persistence;
using Platform.LabLocalization.Infrastructure.Persistence;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Membership;
using Platform.LabVisibility.Infrastructure.Persistence;
using Platform.Laboratories.Domain.Enums;
using Testcontainers.PostgreSql;
using Platform.Identity.Testing;
using Platform.Identity.Services.Sessions;

namespace Platform.Laboratories.IntegrationTests;

/// <summary>
/// LAB-07 (П): obe jezičke varijante prikazuju istu reviziju i isti evaluator.
/// Revizije nastaju i objavljuju se kroz REV rute nad stvarnim PostgreSQL-om; prava proverava IAccessDecision.
/// </summary>
[TestFixture, Category("Integration"), Category("LAB-07"), NonParallelizable]
public sealed class LabLocalizationHttpTests
{
    private const string Evaluator = "event-set-v1";

    private readonly PostgreSqlContainer database = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("lab07_http").WithUsername("lab07_tests").WithPassword(Guid.NewGuid().ToString("N")).Build();
    private WebApplicationFactory<Program> host = null!;
    private Guid teacher, otherTeacher, student, course, lab;
    private HttpClient teacherClient = null!, otherTeacherClient = null!, studentClient = null!, outsiderClient = null!;
    private string studentToken = null!;

    [OneTimeSetUp]
    public async Task Start()
    {
        await database.StartAsync();
        host = CreateHost();
        using var scope = host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<LaboratoryDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<LaboratoriesDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<RevisionSecurityDbContext>().Database.MigrateAsync();
        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(database.GetConnectionString());
        // LAB-07: prevodi su u PostgreSQL-u, u sopstvenoj šemi lab_localization.
        await PostgresLabLocalizationRepository.MigrateAsync(database.GetConnectionString());
        await using var visibility = await scope.ServiceProvider
            .GetRequiredService<IDbContextFactory<LabVisibilityDbContext>>().CreateDbContextAsync();
        await visibility.Database.MigrateAsync();
    }

    // Production host nad izolovanom bazom. Drugi host nad istom bazom glumi restart API-ja.
    private WebApplicationFactory<Program> CreateHost() =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Identity"] = database.GetConnectionString(),
                    ["ConnectionStrings:Laboratories"] = database.GetConnectionString(),
                    ["ConnectionStrings:Authoring"] = database.GetConnectionString(),
                    // Pravi EF reader Tima 6: vidljivost se čita iz lab_visibility, kao u aplikaciji.
                    ["ConnectionStrings:LabVisibility"] = database.GetConnectionString()
                }));
            // Isti razlog kao u RevisionHttpWorkflowTests: minimalni host cita neke connection string-ove
            // pre odlozene test konfiguracije, pa se stvarni adapteri vezuju za izolovanu bazu.
            builder.ConfigureTestServices(services =>
            {
                var connection = database.GetConnectionString();
                services.AddDbContext<PlatformIdentityDbContext>(options => options.UseNpgsql(connection,
                    postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "identity")));
                services.AddLaboratoriesPersistence(connection);
                services.AddRevisionSecurityPersistence(connection);
                services.AddAuditPersistence(connection);
                services.AddLaboratoryPersistence(new ConfigurationBuilder().AddInMemoryCollection(
                    new Dictionary<string, string?> { ["ConnectionStrings:Authoring"] = connection }).Build());
                services.AddScoped<ILaboratoryRepository, PostgresLaboratoryRepository>();
                // #299: van Development-a i Testing-a ICourseMembership čita ACC-02; ovaj test zadaje
                // članstvo direktno, pa eksplicitno koristi in-memory članstvo.
                services.RemoveAll<ICourseMembership>();
                services.AddSingleton<ICourseMembership>(sp => sp.GetRequiredService<InMemoryCourseMembership>());
            });
        });

    [SetUp]
    public async Task Seed()
    {
        teacher = Guid.NewGuid(); otherTeacher = Guid.NewGuid(); student = Guid.NewGuid(); course = Guid.NewGuid();
        var outsider = Guid.NewGuid();
        using var scope = host.Services.CreateScope();
        var identity = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        foreach (var user in new[] { teacher, otherTeacher, student, outsider })
            identity.Accounts.Add(new UserAccount(user, $"{user:N}@example.test"));
        teacherClient = Client(AddSession(identity, teacher));
        otherTeacherClient = Client(AddSession(identity, otherTeacher));
        studentToken = AddSession(identity, student);
        studentClient = Client(studentToken);
        outsiderClient = Client(AddSession(identity, outsider));
        await identity.SaveChangesAsync();

        var membership = host.Services.GetRequiredService<InMemoryCourseMembership>();
        membership.Set(course, teacher, CourseRole.Teacher);
        membership.Set(course, otherTeacher, CourseRole.Teacher);
        membership.Set(course, student, CourseRole.Student);

        lab = await AddLaboratory();
        await SetVisibility(nameof(LabVisibilityState.Published));
        var revisions = scope.ServiceProvider.GetRequiredService<LaboratoriesDbContext>();
        // Kurs dozvoljava da autor sam objavi; nezavisno odobrenje pokrivaju REV-05 testovi.
        revisions.CoursePublishPolicies.Add(((CoursePublishPolicy.CreationResult.Success)
            CoursePublishPolicy.Create(course, false)).Value);
        await revisions.SaveChangesAsync();
        var security = scope.ServiceProvider.GetRequiredService<RevisionSecurityDbContext>();
        foreach (var action in new[] { RevisionActions.Create, RevisionActions.Read, RevisionActions.Submit, RevisionActions.Approve })
            security.Permissions.Add(new RevisionCoursePermission
                { UserId = teacher, CourseId = course, Action = action, IsActive = true });
        await security.SaveChangesAsync();
    }

    [TearDown]
    public void CloseClients()
    {
        teacherClient.Dispose(); otherTeacherClient.Dispose(); studentClient.Dispose(); outsiderClient.Dispose();
    }

    [OneTimeTearDown]
    public async Task Stop()
    {
        if (host is not null) await host.DisposeAsync();
        await database.DisposeAsync();
    }

    // ------------------------------------------------------------------ čitanje

    [Test]
    public async Task SerbianAndEnglish_ShowTheSameRevisionAndEvaluator()
    {
        var revision = await PublishRevision("Analiza logova", english: "Log analysis");

        var serbian = await ReadContent(studentClient, "?lang=sr");
        var english = await ReadContent(studentClient, "?lang=en");

        Assert.Multiple(() =>
        {
            Assert.That(serbian.RevisionId, Is.EqualTo(revision));
            Assert.That(english.RevisionId, Is.EqualTo(serbian.RevisionId));
            Assert.That(serbian.EvaluatorVersion, Is.EqualTo(Evaluator));
            Assert.That(english.EvaluatorVersion, Is.EqualTo(serbian.EvaluatorVersion));
            Assert.That((serbian.Language, serbian.Title), Is.EqualTo(("sr", "Analiza logova")));
            Assert.That((english.Language, english.Title), Is.EqualTo(("en", "Log analysis")));
        });
    }

    [Test]
    public async Task SerbianText_IsTheTextOfThePublishedRevision()
    {
        // Bez ijednog ručnog unosa: naslov, cilj i pitanje revizije su srpski tekst.
        await PublishRevision("Analiza logova");

        var content = await ReadContent(studentClient, "?lang=sr");

        Assert.That((content.Title, content.Description, content.Instructions),
            Is.EqualTo(("Analiza logova", Goal, Question)));
    }

    [TestCase("?lang=en")]
    [TestCase("?lang=")]
    [TestCase("")]
    public async Task MissingTranslationOrLanguage_ReturnsSerbianTextOfTheSameRevision(string query)
    {
        var revision = await PublishRevision("Analiza logova");

        var content = await ReadContent(studentClient, query);

        Assert.Multiple(() =>
        {
            Assert.That(content.RevisionId, Is.EqualTo(revision));
            Assert.That(content.EvaluatorVersion, Is.EqualTo(Evaluator));
            Assert.That((content.Language, content.Title), Is.EqualTo(("sr", "Analiza logova")));
        });
    }

    [TestCase("?lang=xx")]
    [TestCase("?lang=1")]
    [TestCase("?lang=sr,en")]
    [TestCase("?lang=sr&lang=en")]
    public async Task InvalidLanguage_Returns400(string query)
    {
        await PublishRevision();

        using var response = await studentClient.GetAsync(ContentUrl(lab) + query);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await ErrorCode(response), Is.EqualTo("INVALID_LANGUAGE"));
    }

    [Test]
    public async Task NewPublishedRevision_ReplacesTheOldOneInBothLanguages()
    {
        await PublishRevision("Prva verzija", english: "First version");
        var second = await PublishRevision("Druga verzija", english: "Second version");

        var serbian = await ReadContent(studentClient, "?lang=sr");
        var english = await ReadContent(studentClient, "?lang=en");

        Assert.Multiple(() =>
        {
            Assert.That(serbian.RevisionId, Is.EqualTo(second));
            Assert.That(english.RevisionId, Is.EqualTo(second));
            Assert.That(serbian.Title, Is.EqualTo("Druga verzija"));
            Assert.That(english.Title, Is.EqualTo("Second version"));
        });
    }

    [Test]
    public async Task DraftTranslation_IsNotVisibleUntilTheRevisionIsPublished()
    {
        var (draft, hash) = await CreateDraft("Tekst nacrta");
        await AddTranslation(draft, "en", "Draft text");
        using (var before = await studentClient.GetAsync(ContentUrl(lab) + "?lang=en"))
        {
            Assert.That(before.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(await before.Content.ReadAsStringAsync(), Does.Not.Contain("Draft text"));
        }

        await Publish(draft, hash);

        var content = await ReadContent(studentClient, "?lang=en");
        Assert.That((content.RevisionId, content.Title), Is.EqualTo((draft, "Draft text")));
    }

    [Test]
    public async Task NewDraft_DoesNotReplaceThePublishedRevision()
    {
        var published = await PublishRevision("Objavljeno");
        var (draft, _) = await CreateDraft("Tekst nacrta");
        await AddTranslation(draft, "en", "Draft text");

        var serbian = await ReadContent(studentClient, "?lang=sr");
        var english = await ReadContent(studentClient, "?lang=en");

        Assert.Multiple(() =>
        {
            Assert.That((serbian.RevisionId, serbian.Title), Is.EqualTo((published, "Objavljeno")));
            Assert.That((english.RevisionId, english.Language), Is.EqualTo((published, "sr")));
        });
    }

    [Test]
    public async Task NonexistentLaboratory_Returns404()
    {
        using var response = await studentClient.GetAsync(ContentUrl(Guid.NewGuid()) + "?lang=sr");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await ErrorCode(response), Is.EqualTo("NOT_FOUND"));
    }

    [Test]
    public async Task ReadWithoutRightToTheLaboratory_IsIndistinguishableFromNonexistentLaboratory()
    {
        await PublishRevision();
        using var nonexistent = await outsiderClient.GetAsync(ContentUrl(Guid.NewGuid()));
        var expected = await nonexistent.Content.ReadAsStringAsync();

        foreach (var client in new[] { outsiderClient, otherTeacherClient })
        {
            // Neispravan jezik ne sme da otkrije postojanje laboratorije.
            foreach (var query in new[] { "", "?lang=xx" })
            {
                using var response = await client.GetAsync(ContentUrl(lab) + query);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
                Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo(expected));
            }
        }
    }

    [Test]
    public async Task LaboratoryAuthor_ReadsPublishedContent()
    {
        var revision = await PublishRevision();

        Assert.That((await ReadContent(teacherClient, "?lang=sr")).RevisionId, Is.EqualTo(revision));
    }

    [Test]
    public async Task ArchivedLaboratory_IsHiddenFromStudent_ButAuthorStillReadsIt()
    {
        var revision = await PublishRevision("Analiza logova", english: "Log analysis");
        await ArchiveLaboratory();

        await AssertHiddenFromStudent();
        Assert.That((await ReadContent(teacherClient, "?lang=en")).RevisionId, Is.EqualTo(revision));
    }

    [TestCase(nameof(LabVisibilityState.Draft))]
    [TestCase(nameof(LabVisibilityState.Archived))]
    public async Task WithdrawnPublicContent_IsHiddenFromStudent_ButAuthorStillReadsIt(string state)
    {
        var revision = await PublishRevision("Analiza logova", english: "Log analysis");
        await SetVisibility(state);

        await AssertHiddenFromStudent();
        Assert.That((await ReadContent(teacherClient, "?lang=en")).RevisionId, Is.EqualTo(revision));
    }

    // Reader vraća null i za nepostojeći i za neispravan zapis; stanje nije potvrđeno, pa student ne vidi
    // sadržaj ni kada REV ima objavljenu reviziju.
    [TestCase("Bogus")]
    [TestCase(null)]
    public async Task UnconfirmedVisibility_IsHiddenFromStudent_EvenWithPublishedRevision(string? storedState)
    {
        var revision = await PublishRevision("Analiza logova", english: "Log analysis");
        await SetVisibility(storedState);

        await AssertHiddenFromStudent();
        Assert.That((await ReadContent(teacherClient, "?lang=en")).RevisionId, Is.EqualTo(revision));
    }

    [Test]
    public async Task PublishedPublicContent_KeepsContentVisibleToStudent()
    {
        var revision = await PublishRevision("Analiza logova", english: "Log analysis");

        Assert.That((await ReadContent(studentClient, "?lang=en")).RevisionId, Is.EqualTo(revision));
    }

    // ------------------------------------------------------------------ dodavanje prevoda

    [Test]
    public async Task StudentAddsTranslation_Returns403_StoresNothingAndIsAudited()
    {
        var (draft, hash) = await CreateDraft();

        using var response = await PostTranslation(studentClient, lab, draft, "en", "Student text");
        await Publish(draft, hash);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That((await ReadContent(studentClient, "?lang=en")).Language, Is.EqualTo("sr"));
        var correlation = response.Headers.GetValues("X-Correlation-ID").Single();
        Assert.That(await Denials(student, correlation), Is.EqualTo(new[] { ("lab.localization.translate", "policy_denied") }));
    }

    [Test]
    public async Task TeacherWhoIsNotAuthorOrMember_CannotAddTranslation()
    {
        var (draft, _) = await CreateDraft();

        foreach (var client in new[] { otherTeacherClient, outsiderClient })
        {
            using var response = await PostTranslation(client, lab, draft, "en", "Log analysis");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        }
    }

    [Test]
    public async Task NonexistentRevision_CannotBeTranslated()
    {
        // Isti odgovor kao za tuđu reviziju, da se ID-jevi ne mogu pogađati.
        using var response = await PostTranslation(teacherClient, lab, Guid.NewGuid(), "en", "Log analysis");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task RevisionOfAnotherLaboratory_Returns404()
    {
        var (draft, _) = await CreateDraft();
        var otherLab = await AddLaboratory();

        foreach (var target in new[] { otherLab, Guid.NewGuid() })
        {
            using var response = await PostTranslation(teacherClient, target, draft, "en", "Log analysis");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }
    }

    [Test]
    public async Task PublishedRevision_CannotBeTranslated_Returns409()
    {
        // Objavljen tekst se menja samo novom revizijom koja prolazi REV pregled.
        var published = await PublishRevision();

        using var response = await PostTranslation(teacherClient, lab, published, "en", "Log analysis");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(await ErrorCode(response), Is.EqualTo("REVISION_NOT_DRAFT"));
        Assert.That((await ReadContent(studentClient, "?lang=en")).Language, Is.EqualTo("sr"));
    }

    // Objava i prevod istovremeno: druga konekcija drži isto zaključavanje kao REV objava (FOR UPDATE u
    // ReviewService). Prevod je već prošao proveru nacrta van transakcije i mora da sačeka objavu.
    [TestCase(true)]
    [TestCase(false)]
    public async Task TranslationRacingPublication_NeverLandsOnAPublishedRevision(bool publicationCommits)
    {
        var (draft, _) = await CreateDraft();
        await using var rev = new NpgsqlConnection(database.GetConnectionString());
        await rev.OpenAsync();
        await using var publication = await rev.BeginTransactionAsync();
        await Sql(rev, publication, """SELECT 1 FROM laboratories."LabRevisions" WHERE "Id" = @id FOR UPDATE""", draft);

        var pending = PostTranslation(teacherClient, lab, draft, "en", "Racing text");
        await WaitUntilTranslationWaitsForLock();
        Assert.That(pending.IsCompleted, Is.False, "Upis prevoda nije sačekao objavu.");

        if (publicationCommits)
        {
            await Sql(rev, publication, $"""UPDATE laboratories."LabRevisions" SET "Status" = {(int)LabRevisionStatus.Published} WHERE "Id" = @id""", draft);
            await publication.CommitAsync();
        }
        else
        {
            await publication.RollbackAsync();
        }

        using var response = await pending;
        var stored = await StoredTranslations(draft);
        if (publicationCommits)
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(await ErrorCode(response), Is.EqualTo("REVISION_NOT_DRAFT"));
            Assert.That(stored, Is.Zero);
        }
        else
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created), await response.Content.ReadAsStringAsync());
            Assert.That(stored, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task ExistingTranslation_IsNotOverwritten()
    {
        var (draft, hash) = await CreateDraft();
        await AddTranslation(draft, "en", "Log analysis");

        using var response = await PostTranslation(teacherClient, lab, draft, "en", "New title");
        await Publish(draft, hash);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(await ErrorCode(response), Is.EqualTo("CONFLICT"));
        Assert.That((await ReadContent(studentClient, "?lang=en")).Title, Is.EqualTo("Log analysis"));
    }

    [TestCase("xx", "Title", "INVALID_LANGUAGE")]
    [TestCase(null, "Title", "INVALID_LANGUAGE")]
    [TestCase("sr", "Naslov", "INVALID_LANGUAGE")]
    [TestCase("en", "", "INVALID_TITLE")]
    public async Task InvalidTranslation_Returns400(string? language, string title, string code)
    {
        var (draft, _) = await CreateDraft();

        using var response = await PostTranslation(teacherClient, lab, draft, language, title);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await ErrorCode(response), Is.EqualTo(code));
    }

    [Test]
    public async Task RequestWithoutSession_Returns401()
    {
        var (draft, _) = await CreateDraft();
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        using var read = await client.GetAsync(ContentUrl(lab));
        using var write = await PostTranslation(client, lab, draft, "en", "Log analysis");

        Assert.Multiple(() =>
        {
            Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(write.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        });
    }

    // ------------------------------------------------------------------ trajnost i audit prevoda

    [Test]
    public async Task Translation_SurvivesApiRestart()
    {
        var revision = await PublishRevision("Analiza logova", english: "Log analysis");

        // Novi API proces nad istom bazom: ništa iz memorije prvog hosta nije dostupno.
        // Članstvo je u ovom testu memorijsko (u aplikaciji dolazi iz ACC-02), pa se zadaje i novom procesu.
        await using var restarted = CreateHost();
        restarted.Services.GetRequiredService<InMemoryCourseMembership>().Set(course, student, CourseRole.Student);
        using var client = Client(restarted, studentToken);
        using var response = await client.GetAsync(ContentUrl(lab) + "?lang=en");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        var content = (await response.Content.ReadFromJsonAsync<Content>())!;
        Assert.That((content.RevisionId, content.Language, content.Title, content.EvaluatorVersion),
            Is.EqualTo((revision, "en", "Log analysis", Evaluator)));
    }

    [Test]
    public async Task Translation_IsStoredInPostgreSql()
    {
        var (draft, _) = await CreateDraft();
        await AddTranslation(draft, "en", "Log analysis");

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync();
        await using var sql = new NpgsqlCommand(
            "SELECT title FROM lab_localization.translations WHERE revision_id = @revision AND language = 'en'", connection);
        sql.Parameters.AddWithValue("revision", draft);
        Assert.That(await sql.ExecuteScalarAsync(), Is.EqualTo("Log analysis"));
    }

    [Test]
    public async Task AddedTranslation_IsAuditedWithTrustedActorAndWithoutText()
    {
        var (draft, _) = await CreateDraft();

        using var response = await PostTranslation(teacherClient, lab, draft, "en", "Secret title text");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var correlation = response.Headers.GetValues("X-Correlation-ID").Single();
        var records = await TranslationRecords(correlation);
        Assert.That(records, Has.Count.EqualTo(1));
        var record = records.Single();
        Assert.Multiple(() =>
        {
            Assert.That(record.Actor, Is.EqualTo(teacher));
            Assert.That(record.Course, Is.EqualTo(course));
            Assert.That(record.Resource, Is.EqualTo(draft.ToString("D")));
            Assert.That(record.Details, Does.Contain(lab.ToString("D")).And.Contain("\"en\""));
            Assert.That(record.Details, Does.Not.Contain("Secret title text"));
        });
    }

    [Test]
    public async Task RefusedOrConflictingTranslation_IsNotAuditedAsSuccess()
    {
        var (draft, _) = await CreateDraft();
        await AddTranslation(draft, "en", "Log analysis");

        using var conflict = await PostTranslation(teacherClient, lab, draft, "en", "Second");
        using var denied = await PostTranslation(studentClient, lab, draft, "en", "Student text");
        using var invalid = await PostTranslation(teacherClient, lab, draft, "en", "");

        foreach (var response in new[] { conflict, denied, invalid })
        {
            var correlation = response.Headers.GetValues("X-Correlation-ID").Single();
            Assert.That(await TranslationRecords(correlation), Is.Empty, response.StatusCode.ToString());
        }
    }

    // ------------------------------------------------------------------ pomoćno

    private sealed record TranslationRecord(Guid Actor, Guid? Course, string? Resource, string Details);

    private async Task<List<TranslationRecord>> TranslationRecords(string correlation)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync();
        await using var sql = new NpgsqlCommand("""
            SELECT actor_id, course_id, resource_id, details::text
            FROM audit.audit_events
            WHERE event_type = 'laboratory.translation.added' AND outcome = 'Success' AND correlation_id = @correlation
            """, connection);
        sql.Parameters.AddWithValue("correlation", correlation);
        await using var reader = await sql.ExecuteReaderAsync();
        var records = new List<TranslationRecord>();
        while (await reader.ReadAsync())
            records.Add(new TranslationRecord(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1),
                reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3)));
        return records;
    }

    private const string Goal = "Pronađi neuspešne prijave";
    private const string Question = "Koji događaj nije uspeo?";

    private sealed record Content(
        Guid RevisionId, string EvaluatorVersion, string Language, string Title, string Description, string Instructions);

    private static string ContentUrl(Guid laboratoryId) => $"/api/laboratories/{laboratoryId}/content";

    private async Task<Content> ReadContent(HttpClient client, string query)
    {
        using var response = await client.GetAsync(ContentUrl(lab) + query);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<Content>())!;
    }

    private static Task<HttpResponseMessage> PostTranslation(HttpClient client, Guid laboratoryId, Guid revision,
        string? language, string title) =>
        client.PostAsJsonAsync($"/api/laboratories/{laboratoryId}/revisions/{revision}/translations",
            new { language, title, description = "Description", instructions = "Instructions" });

    private async Task AddTranslation(Guid revision, string language, string title)
    {
        using var response = await PostTranslation(teacherClient, lab, revision, language, title);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created), await response.Content.ReadAsStringAsync());
    }

    private static async Task<string?> ErrorCode(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    private async Task<Guid> AddLaboratory()
    {
        using var scope = host.Services.CreateScope();
        var laboratory = Laboratory.Create(course, "Localized laboratory", teacher).Laboratory!;
        await scope.ServiceProvider.GetRequiredService<ILaboratoryRepository>().AddAsync(laboratory);
        return laboratory.Id;
    }

    private static async Task Sql(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, Guid id)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<long> StoredTranslations(Guid revision)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM lab_localization.translations WHERE revision_id = @id", connection);
        command.Parameters.AddWithValue("id", revision);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    // Čeka dok upis prevoda ne stane na zaključavanju revizije (FOR SHARE), najviše 10 sekundi.
    private async Task WaitUntilTranslationWaitsForLock()
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync();
        for (var attempt = 0; attempt < 200; attempt++)
        {
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query LIKE '%FOR SHARE%'",
                connection);
            if ((long)(await command.ExecuteScalarAsync())! > 0) return;
            await Task.Delay(50);
        }
        Assert.Fail("Upis prevoda nije stigao do zaključavanja revizije.");
    }

    // Student ne sme ni da sazna da laboratorija postoji: isti odgovor kao za nepostojeću.
    private async Task AssertHiddenFromStudent()
    {
        using var nonexistent = await studentClient.GetAsync(ContentUrl(Guid.NewGuid()) + "?lang=en");
        foreach (var query in new[] { "?lang=sr", "?lang=en" })
        {
            using var response = await studentClient.GetAsync(ContentUrl(lab) + query);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo(await nonexistent.Content.ReadAsStringAsync()));
        }
    }

    private async Task ArchiveLaboratory()
    {
        using var scope = host.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<ILaboratoryRepository>();
        var current = (await repository.GetByIdAsync(lab))!;
        var archived = Laboratory.Rehydrate(current.Id, current.CourseId, current.Title, LabStatus.Archived,
            current.CreatedBy, current.CreatedAt).Laboratory!;
        Assert.That(await repository.UpdateAsync(archived), Is.EqualTo(RepositoryResult.Ok));
    }

    // Upisuje red u lab_visibility.lab_public_content; null briše red (laboratorija bez zapisa vidljivosti).
    private async Task SetVisibility(string? state)
    {
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<LabVisibilityDbContext>>()
            .CreateDbContextAsync();
        var row = await db.PublicContents.SingleOrDefaultAsync(value => value.LabId == lab);
        if (state is null)
        {
            if (row is not null) db.PublicContents.Remove(row);
        }
        else if (row is null)
        {
            db.PublicContents.Add(new LabPublicContentRow
                { LabId = lab, CourseId = course, AuthorId = teacher, State = state, Title = "Analiza logova", Goal = Goal });
        }
        else
        {
            row.State = state;
        }
        await db.SaveChangesAsync();
    }

    // Prevod se dodaje dok je revizija nacrt, pa se revizija objavljuje.
    private async Task<Guid> PublishRevision(string title = "Analiza logova", string? english = null)
    {
        var (id, hash) = await CreateDraft(title);
        if (english is not null)
            await AddTranslation(id, "en", english);
        await Publish(id, hash);
        return id;
    }

    private async Task Publish(Guid id, string hash)
    {
        await Command(id, hash, "submit", 1);
        await Command(id, hash, "approve", 2);
    }

    private async Task<(Guid Id, string Hash)> CreateDraft(string title = "Analiza logova")
    {
        using var response = await teacherClient.PostAsJsonAsync("/api/revisions/", new
        {
            laboratoryId = lab, courseId = course,
            definition = new { type = "LogAnalysis", title, goal = Goal, question = Question,
                events = new[] { new { id = "event-1", timestamp = DateTimeOffset.UnixEpoch, message = "Failed login" } },
                evaluator = new { kind = "event-set", version = 1, expectedEventIds = new[] { "event-1" } } }
        });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created), await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("id").GetGuid(), body.GetProperty("contentHash").GetString()!);
    }

    private async Task Command(Guid id, string hash, string action, int version)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/revisions/{id}/{action}")
            { Content = JsonContent.Create(new { rowVersion = version.ToString(), contentHash = hash, comment = (string?)null }) };
        request.Headers.Add("Idempotency-Key", $"{action}-{id:N}");
        using var response = await teacherClient.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
    }

    private async Task<List<(string Action, string Reason)>> Denials(Guid actor, string correlation)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync();
        await using var sql = new NpgsqlCommand("""
            SELECT details->>'action', details->>'denialReason'
            FROM audit.audit_events
            WHERE event_type = 'access.denied' AND actor_id = @actor AND correlation_id = @correlation
            """, connection);
        sql.Parameters.AddWithValue("actor", actor);
        sql.Parameters.AddWithValue("correlation", correlation);
        await using var reader = await sql.ExecuteReaderAsync();
        var denials = new List<(string, string)>();
        while (await reader.ReadAsync()) denials.Add((reader.GetString(0), reader.GetString(1)));
        return denials;
    }

    private HttpClient Client(string token) => Client(host, token);

    private static HttpClient Client(WebApplicationFactory<Program> target, string token)
    {
        var client = target.CreateCsrfClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={token}");
        return client;
    }

    private static string AddSession(PlatformIdentityDbContext db, Guid user)
    {
        var token = Guid.NewGuid().ToString("N");
        db.Sessions.Add(new Session(Guid.NewGuid(), user, SHA256.HashData(Encoding.UTF8.GetBytes(token)),
            Guid.NewGuid(), AuthLevel.Active, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1)));
        return token;
    }
}
