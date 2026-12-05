using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Platform.Authoring.Application;

using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Authoring.Tests.Fakes;
using Platform.Authoring.Tests.Support;

using Microsoft.Extensions.Configuration;

using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;

using ISessionManager = Platform.Identity.Interfaces.Sessions.ISessionManager;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Testing;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;

using System.Net.Http.Json;
using Platform.Api.Modules.Laboratories.Domain;

using Platform.Authoring.Domain;
using Platform.Authoring.Infrastructure;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Platform.Identity.Persistence;

namespace Platform.Authoring.Tests.Api;

[TestFixture]
public sealed class AuthoringHttpRequests
{
    [Test]
    public async Task Author_ListsTemplates_Returns200AndTemplateList()
    {
        const string authorId = "11111111-1111-1111-1111-111111111111";

        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                //Test session belongs to the account who has authoring access rights
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AuthoringTests:SessionUserId"] = authorId,
                    ["Authoring:AuthorAccountIds:0"] = authorId
                });
            });
        });

        using var client = factory.CreateClient();

        //sending cookies which existing TestSessionManager recognizes
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");

        using var response = await client.GetAsync("/api/authoring/templates");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var templates = body.RootElement.GetProperty("templates");

        Assert.That(templates.ValueKind, Is.EqualTo(JsonValueKind.Array));
        var expectedTemplateId = Guid.Parse("a1000000-0000-4000-8000-000000000001");

        Assert.That(templates.EnumerateArray().Any(template =>
            template.GetProperty("id").GetGuid() == expectedTemplateId && template.GetProperty("title").GetString() == "Access control and ownership"), Is.True);
    }

    [Test]
    public async Task Templates_WithoutSession_Returns401()
    {
        using var factory = new AuthoringHostFactory();
        using var client = factory.CreateClient();

        //request is sent without session cookie
        using var response = await client.GetAsync("/api/authoring/templates");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Templates_WithNonAuthorSession_Returns403()
    {
        const string studentId = "22222222-2222-2222-2222-222222222222";
        const string authorId = "11111111-1111-1111-1111-111111111111";

        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                //user has an active session, but no proper rights
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AuthoringTests:SessionUserId"] = studentId,
                    ["Authoring:AuthorAccountIds:0"] = authorId
                });
            });
        });

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");

        using var response = await client.GetAsync("/api/authoring/templates");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task Author_CreatesDraft_Returns201AndStoresContent()
    {
        var authorId = Guid.NewGuid();
        var requestedLabId = Guid.NewGuid();
        var repository = new InMemoryDraftRepository();

        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                //the session belongs to an account with authoring rights
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AuthoringTests:SessionUserId"] = authorId.ToString("D"),
                    ["Authoring:AuthorAccountIds:0"] = authorId.ToString("D")
                });
            });

            builder.ConfigureTestServices(services =>
            {
                //use an isolated repository so we can inspect the saved draft
                services.RemoveAll<IDraftRepository>();
                services.AddSingleton<IDraftRepository>(repository);
            });
        });

        using var client = factory.CreateCsrfClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");

        //the client supplies content, the server determines identity and ID
        using var response = await client.PostAsJsonAsync("/api/authoring/drafts", new{labId = requestedLabId, title = "My new Laboratory", goal = "Practice access control", type = "AccessControl"});

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var draft = body.RootElement;
        var draftId = draft.GetProperty("id").GetGuid();
        var storedDraft = (await repository.GetAsync(draftId)).Value();

        Assert.That(storedDraft, Is.Not.Null);

        //the API returns the laboratory identity assigned to the stored draft
        var labId = draft.GetProperty("labId").GetGuid();
        Assert.That(labId, Is.EqualTo(requestedLabId));
        Assert.That(labId, Is.EqualTo(storedDraft!.LabId));

        Assert.That(draftId, Is.Not.EqualTo(Guid.Empty));
        Assert.That(draft.GetProperty("ownerId").GetGuid(), Is.EqualTo(authorId));
        Assert.That(draft.GetProperty("status").GetString(), Is.EqualTo("Draft"));
        Assert.That(draft.GetProperty("version").GetInt32(), Is.EqualTo(1));

        Assert.That(repository.Count, Is.EqualTo(1));
        Assert.That(storedDraft!.OwnerId, Is.EqualTo(authorId));
        Assert.That(storedDraft.SourceTemplateId, Is.Null);
        Assert.That(storedDraft.Content.Title, Is.EqualTo("My new Laboratory"));
        Assert.That(storedDraft.Content.Goal, Is.EqualTo("Practice access control"));
        Assert.That(storedDraft.Content.Type.ToString(), Is.EqualTo("AccessControl"));
    }

    //an author session whose drafts go to the given repository and whose laboratories come from the given directory
    private static HttpClient AuthorClient(
        AuthoringHostFactory baseFactory, Guid authorId, IDraftRepository repository, ILaboratoryDirectory directory)
    {
        var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AuthoringTests:SessionUserId"] = authorId.ToString("D"),
                    ["Authoring:AuthorAccountIds:0"] = authorId.ToString("D")
                });
            });

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDraftRepository>();
                services.AddSingleton<IDraftRepository>(repository);
                services.RemoveAll<ILaboratoryDirectory>();
                services.AddSingleton(directory);
            });
        });

        var client = factory.CreateCsrfClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");
        return client;
    }

    private static async Task<string> ErrorOf(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("error").GetString()!;
    }

    [Test]
    public async Task CreatingDraft_ForUnknownLaboratory_Returns404AndStoresNothing()
    {
        var authorId = Guid.NewGuid();
        var repository = new InMemoryDraftRepository();
        using var baseFactory = new AuthoringHostFactory();
        using var client = AuthorClient(baseFactory, authorId, repository, FakeLaboratoryDirectory.Empty());

        using var response = await client.PostAsJsonAsync("/api/authoring/drafts",
            new { labId = Guid.NewGuid(), title = "Lab", goal = "Goal", type = "AccessControl" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await ErrorOf(response), Is.EqualTo("laboratory_not_found"));
        Assert.That(repository.Count, Is.Zero);
    }

    [TestCase(null)]
    [TestCase("00000000-0000-0000-0000-000000000000")]
    public async Task CreatingDraft_WithoutAUsableLabId_Returns400AndStoresNothing(string? labId)
    {
        var authorId = Guid.NewGuid();
        var repository = new InMemoryDraftRepository();
        using var baseFactory = new AuthoringHostFactory();
        using var client = AuthorClient(baseFactory, authorId, repository, FakeLaboratoryDirectory.AllowAll());

        using var response = await client.PostAsJsonAsync("/api/authoring/drafts",
            new { labId, title = "Lab", goal = "Goal", type = "AccessControl" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(repository.Count, Is.Zero);
    }

    [Test]
    public async Task CreatingSecondDraft_ForTheSameLaboratory_Returns409()
    {
        var authorId = Guid.NewGuid();
        var labId = Guid.NewGuid();
        var repository = new InMemoryDraftRepository();
        using var baseFactory = new AuthoringHostFactory();
        using var client = AuthorClient(baseFactory, authorId, repository, FakeLaboratoryDirectory.Empty().Allow(authorId, labId));

        using var first = await client.PostAsJsonAsync("/api/authoring/drafts",
            new { labId, title = "Lab", goal = "Goal", type = "AccessControl" });
        using var second = await client.PostAsJsonAsync("/api/authoring/drafts",
            new { labId, title = "Lab again", goal = "Goal", type = "AccessControl" });

        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(repository.Count, Is.EqualTo(1));
    }

    [Test]
    public async Task CopyingTemplate_ForAKnownLaboratory_KeepsThatLabId()
    {
        var authorId = Guid.NewGuid();
        var labId = Guid.NewGuid();
        var repository = new InMemoryDraftRepository();
        using var baseFactory = new AuthoringHostFactory();
        using var client = AuthorClient(baseFactory, authorId, repository, FakeLaboratoryDirectory.Empty().Allow(authorId, labId));

        using var response = await client.PostAsJsonAsync(
            $"/api/authoring/templates/{BuiltInTemplates.AccessControlId}/drafts", new { labId });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(body.RootElement.GetProperty("labId").GetGuid(), Is.EqualTo(labId));
    }

    [Test]
    public async Task CopyingTemplate_ForUnknownLaboratory_Returns404_AndWithoutBody_Returns400()
    {
        var authorId = Guid.NewGuid();
        var repository = new InMemoryDraftRepository();
        using var baseFactory = new AuthoringHostFactory();
        using var client = AuthorClient(baseFactory, authorId, repository, FakeLaboratoryDirectory.Empty());
        var url = $"/api/authoring/templates/{BuiltInTemplates.AccessControlId}/drafts";

        using var unknown = await client.PostAsJsonAsync(url, new { labId = Guid.NewGuid() });
        using var noBody = await client.PostAsync(url, null);

        Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await ErrorOf(unknown), Is.EqualTo("laboratory_not_found"));
        Assert.That(noBody.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(repository.Count, Is.Zero);
    }

    [Test]
    public async Task Author_ReadsOwnDraft_Returns200AndSavedContent()
    {
        var authorId = Guid.NewGuid();

        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AuthoringTests:SessionUserId"] = authorId.ToString("D"),
                    ["Authoring:AuthorAccountIds:0"] = authorId.ToString("D")
                });
            });
        });

        using var client = factory.CreateCsrfClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");

        //create the draft through the normal API before reading it
        using var createResponse = await client.PostAsJsonAsync("/api/authoring/drafts", new{labId = Guid.NewGuid(), title = "Laboratory to reopen", goal = "Practice access control", type = "AccessControl"});

        Assert.That(createResponse.StatusCode, Is.EqualTo(HttpStatusCode.Created));

        using var createdBody = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
        var draftId = createdBody.RootElement.GetProperty("id").GetGuid();

        //the same authenticated author opens the saved draft
        using var response = await client.GetAsync($"/api/authoring/drafts/{draftId}");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var draft = body.RootElement;

        Assert.That(draft.GetProperty("id").GetGuid(), Is.EqualTo(draftId));
        Assert.That(draft.GetProperty("ownerId").GetGuid(), Is.EqualTo(authorId));
        Assert.That(draft.GetProperty("title").GetString(), Is.EqualTo("Laboratory to reopen"));
        Assert.That(draft.GetProperty("goal").GetString(), Is.EqualTo("Practice access control"));
        Assert.That(draft.GetProperty("type").GetString(), Is.EqualTo("AccessControl"));
        Assert.That(draft.GetProperty("status").GetString(), Is.EqualTo("Draft"));
        Assert.That(draft.GetProperty("version").GetInt32(), Is.EqualTo(1));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Author_ReadsForeignOrMissingDraft_Returns404(bool draftExists)
    {
        var authorId = Guid.NewGuid();
        var otherAuthorId = Guid.NewGuid();
        var draftId = Guid.NewGuid();
        var repository = new InMemoryDraftRepository();

        //in one case the draft belongs to another author, in the other the requested ID doesn't exist
        if(draftExists)
        {
            var content = LabContent.Create("Private draft", "Private goal", LabType.AccessControl).Value();
            await repository.AddAsync(LabDraft.Create(draftId, otherAuthorId, content).Value());
        }

        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AuthoringTests:SessionUserId"] = authorId.ToString("D"),
                    ["Authoring:AuthorAccountIds:0"] = authorId.ToString("D")
                });
            });

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDraftRepository>();
                services.AddSingleton<IDraftRepository>(repository);
            });
        });

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");

        using var response = await client.GetAsync($"/api/authoring/drafts/{draftId}");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        //both cases return the same error and expose no draft content
        Assert.That(body.RootElement.GetProperty("error").GetString(), Is.EqualTo("draft_not_found"));

        Assert.That(body.RootElement.TryGetProperty("title", out _), Is.False);
        Assert.That(body.RootElement.TryGetProperty("goal", out _), Is.False);
        Assert.That(repository.Count, Is.EqualTo(draftExists ? 1 : 0));
    }

    [TestCase(0)]
    [TestCase(2)]
    public async Task Author_ListsDrafts_ReturnsOnlyOwnDrafts(int ownDraftCount)
    {
        var authorId = Guid.NewGuid();
        var otherAuthorId = Guid.NewGuid();
        var repository = new InMemoryDraftRepository();
        var expectedIds = new List<Guid>();

        //a foreign draft must never appear in the author's list
        await repository.AddAsync(LabDraft.Create(Guid.NewGuid(), otherAuthorId, LabContent.Create("Foreign draft", "", LabType.AccessControl).Value()).Value());

        for(var index = 0; index < ownDraftCount; index++)
        {
            var draftId = Guid.NewGuid();
            expectedIds.Add(draftId);
            await repository.AddAsync(LabDraft.Create(draftId, authorId, LabContent.Create($"My draft {index + 1}", "Practice access control", LabType.AccessControl).Value()).Value());
        }

        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AuthoringTests:SessionUserId"] = authorId.ToString("D"),
                    ["Authoring:AuthorAccountIds:0"] = authorId.ToString("D")
                });
            });

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDraftRepository>();
                services.AddSingleton<IDraftRepository>(repository);
            });
        });

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");

        using var response = await client.GetAsync($"/api/authoring/drafts");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var items = body.RootElement.GetProperty("drafts");
        Assert.That(items.ValueKind, Is.EqualTo(JsonValueKind.Array));

        var returnedIds = items.EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToList();
        //the response contains exactly this author's drafts
        Assert.That(returnedIds, Is.EquivalentTo(expectedIds));
        Assert.That(items.EnumerateArray().All(item => item.GetProperty("ownerId").GetGuid() == authorId), Is.True);
    }

    [TestCase("", "AccessControl")]
    [TestCase("   ", "AccessControl")]
    [TestCase("Laboratory", "UnknownType")]
    [TestCase("Laboratory", "999")]
    [TestCase("Laboratory", null)]
    public async Task Author_CreatesDraftWithInvalidContent_Returns400AndStoresNothing(string title, string? type)
    {
        var authorId = Guid.NewGuid();
        var repository = new InMemoryDraftRepository();

        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AuthoringTests:SessionUserId"] = authorId.ToString("D"),
                    ["Authoring:AuthorAccountIds:0"] = authorId.ToString("D")
                });
            });

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDraftRepository>();
                services.AddSingleton<IDraftRepository>(repository);
            });
        });

        using var client = factory.CreateCsrfClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");

        //each test case supplies an invalid title or laboratory type
        using var response = await client.PostAsJsonAsync("/api/authoring/drafts", new{labId = Guid.NewGuid(), title, goal = "Practice access control", type});

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));

        //rejected content must NOT create a draft
        Assert.That(repository.Count, Is.Zero);
    }

    [TestCase("POST", "", false, HttpStatusCode.Unauthorized)]
    [TestCase("POST", "", true, HttpStatusCode.Forbidden)]
    [TestCase("GET", "", false, HttpStatusCode.Unauthorized)]
    [TestCase("GET", "", true, HttpStatusCode.Forbidden)]
    [TestCase("GET", "/11111111-1111-4111-8111-111111111111", false, HttpStatusCode.Unauthorized)]
    [TestCase("GET", "/11111111-1111-4111-8111-111111111111", true, HttpStatusCode.Forbidden)]
    [TestCase("PUT", "/11111111-1111-4111-8111-111111111111", false, HttpStatusCode.Unauthorized)]
    [TestCase("PUT", "/11111111-1111-4111-8111-111111111111", true, HttpStatusCode.Forbidden)]
    public async Task DraftEndpoints_WithoutAuthorAccess_AreRejected(string method, string suffix, bool sendSession, HttpStatusCode expectedStatus)
    {
        var authorId = Guid.NewGuid();
        var studentId = Guid.NewGuid();
        var repository = new InMemoryDraftRepository();

        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                //the session user and the authorized author are different accounts
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AuthoringTests:SessionUserId"] = studentId.ToString("D"),
                    ["Authoring:AuthorAccountIds:0"] = authorId.ToString("D")
                });
            });

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDraftRepository>();
                services.AddSingleton<IDraftRepository>(repository);
            });
        });

        using var client = factory.CreateCsrfClient();

        //one case has no session. the other has a valid non-author session
        if(sendSession)
        {
            client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");
        }

        //use valid content and CSRF protection so the test checks access denial
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/authoring/drafts" + suffix);

        if(method == "POST" || method == "PUT")
        {
            request.Content = JsonContent.Create(new{labId = Guid.NewGuid(), title = "Laboratory", goal = "Practice access control", type = "AccessControl", expectedVersion = 1});
        }

        using var response = await client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(expectedStatus));
        Assert.That(repository.Count, Is.Zero);
    }

    [Test]
    public async Task Author_CreatesDraftWithoutCsrf_Returns403AndStoresNothing()
    {
        var authorId = Guid.NewGuid();
        var repository = new InMemoryDraftRepository();

        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AuthoringTests:SessionUserId"] = authorId.ToString("D"),
                    ["Authoring:AuthorAccountIds:0"] = authorId.ToString("D")
                });
            });

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDraftRepository>();
                services.AddSingleton<IDraftRepository>(repository);
            });
        });

        //a regular client sends the session cookie without obtaining a CSRF token
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");

        using var response = await client.PostAsJsonAsync("/api/authoring/drafts", new{labId = Guid.NewGuid(), title = "Laboratory", goal = "Practice access control", type = "AccessControl"});

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(repository.Count, Is.Zero);
    }

    [Test]
    public async Task Assistant_CreatesDraftFromExistingTemplate()
    {
        var templateId = Guid.Parse("a1000000-0000-4000-8000-000000000001");
        var assistantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        
        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            //supply the caller ID thorugh the configuration read by DevelopmentSubjectResolver
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Identity:DevSubjectId"] = assistantId.ToString("D")
                });
            });
        });
        using var client = factory.CreateCsrfClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/authoring/templates/{templateId}/drafts")
        {
            Content = JsonContent.Create(new { labId = Guid.NewGuid() })
        };

        using var response = await client.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var draft = body.RootElement;
        var draftId = draft.GetProperty("id").GetGuid();

        //check the same repository that DraftService writes to
        var repository = factory.Services.GetRequiredService<IDraftRepository>();
        var storedDraft = (await repository.GetAsync(draftId)).Value();

        Assert.Multiple(() =>
        {
            Assert.That(draftId, Is.Not.EqualTo(Guid.Empty));
            Assert.That(draftId, Is.Not.EqualTo(templateId));
            Assert.That(draft.GetProperty("sourceTemplateId").GetGuid(), Is.EqualTo(templateId));
            Assert.That(draft.GetProperty("ownerId").GetGuid(), Is.EqualTo(assistantId));
            Assert.That(draft.GetProperty("title").GetString(), Is.EqualTo("Access control and ownership"));
            Assert.That(storedDraft, Is.Not.Null);

            //a template copy returns the laboratory identity of the stored draft
            var labId = draft.GetProperty("labId").GetGuid();
            Assert.That(labId, Is.Not.EqualTo(Guid.Empty));
            Assert.That(labId, Is.EqualTo(storedDraft!.LabId));
        });
    }

    [Test]
    public async Task Assistant_RequestingUnknownTemplate_404WithoutCreatingDraft()
    {
        var repository = new InMemoryDraftRepository();
        var unknownTemplateId = Guid.Parse("99999999-9999-4999-8999-999999999999");

        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            //use the same authorized caller as in the successful creation test
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Identity:DevSubjectId"] = "11111111-1111-1111-1111-111111111111"
                });
            });

            //Replace API"s draft repository with the existing Authoring test fake
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDraftRepository>();
                services.AddSingleton<IDraftRepository>(repository);
            });
        });

        using var client = factory.CreateCsrfClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/authoring/templates/{unknownTemplateId}/drafts")
        {
            Content = JsonContent.Create(new { labId = Guid.NewGuid() })
        };

        using var response = await client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(repository.Count, Is.Zero);
    }

    [Test]
    public async Task Student_RequestingExistingTemplate_403WithoutCreatingDraft()
    {
        var repository = new InMemoryDraftRepository();
        var templateId = Guid.Parse("a1000000-0000-4000-8000-000000000001");

        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            //resolve the student as a known caller so the access policy can deny the action
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Identity:DevSubjectId"] = "22222222-2222-2222-2222-222222222222"
                });
            });

            //use the test repository to check whether a draft is stored
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDraftRepository>();
                services.AddSingleton<IDraftRepository>(repository);
            });
        });

        using var client = factory.CreateCsrfClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/authoring/templates/{templateId}/drafts")
        {
            Content = JsonContent.Create(new { labId = Guid.NewGuid() })
        };

        using var response = await client.SendAsync(request);
        
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(repository.Count, Is.Zero);
    }

    [Test]
    public async Task Assistant_DeniedByCentralAccess_DoesNotCreateDraft()
    {
        const string assistantId = "11111111-1111-1111-1111-111111111111";
        var templateId = Guid.Parse("a1000000-0000-4000-8000-000000000001");
        var repository = new InMemoryDraftRepository();
        var access = new DenyingAccessDecision();

        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Identity:DevSubjectId"] = assistantId,
                    ["Authoring:AuthorAccountIds:0"] = assistantId
                });
            });

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IAccessDecision>();
                services.AddSingleton<IAccessDecision>(access);
                services.RemoveAll<IDraftRepository>();
                services.AddSingleton<IDraftRepository>(repository);
            });
        });

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");
        // US-15: this host refuses every Access decision, also GET /api/auth/csrf, so the pair is issued in the host.
        CsrfPair.Issue(factory.Services, AuthoringHostFactory.SessionToken).ApplyTo(client.DefaultRequestHeaders);
        using var response = await client.PostAsync($"/api/authoring/templates/{templateId}/drafts", JsonContent.Create(new { labId = Guid.NewGuid() }));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(repository.Count, Is.Zero);
        Assert.That(access.Request, Is.Not.Null);
        
        var decisionRequest = access.Request!;

        Assert.That(decisionRequest.Subject?.Id, Is.EqualTo(assistantId));
        Assert.That(decisionRequest.Action, Is.EqualTo(AuthoringActions.TemplateCopy));
        Assert.That(decisionRequest.Resource, Is.EqualTo(new ResourceRef(AuthoringActions.TemplateResourceType, templateId.ToString("D"))));
    }

    [Test]
    public async Task DraftOwner_ComesFromSession_WhenDevelopmentSubjectDiffers()
    {
        var templateId = Guid.Parse("a1000000-0000-4000-8000-000000000001");
        var assistantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var studentId = Guid.Parse("22222222-2222-2222-2222-222222222222");

        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Identity:DevSubjectId"] = studentId.ToString("D"),
                    ["AuthoringTests:SessionUserId"] = assistantId.ToString("D"),
                    ["Authoring:AuthorAccountIds:0"] = assistantId.ToString("D")
                });
            });
        });

        using var client = factory.CreateCsrfClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");
        using var response = await client.PostAsync($"/api/authoring/templates/{templateId}/drafts", JsonContent.Create(new { labId = Guid.NewGuid() }));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var draftId = body.RootElement.GetProperty("id").GetGuid();
        var repository = factory.Services.GetRequiredService<IDraftRepository>();
        var storedDraft = (await repository.GetAsync(draftId)).Value();
        Assert.That(body.RootElement.GetProperty("ownerId").GetGuid(), Is.EqualTo(assistantId));
        Assert.That(storedDraft, Is.Not.Null);
        Assert.That(storedDraft!.OwnerId, Is.EqualTo(assistantId));
    }

    [TestCase(AccountStatus.Blocked)]
    [TestCase(AccountStatus.Archived)]
    public async Task Templates_CopyAfterAccountDeactivation_Returns401WithoutCreatingDraft(AccountStatus newStatus)
    {
        var authorId = Guid.NewGuid();
        var templateId = Guid.Parse("a1000000-0000-4000-8000-000000000001");
        var sessionToken = Guid.NewGuid().ToString("N");
        var repository = new InMemoryDraftRepository();

        //each test case uses its own temporary database
        var databaseOptions = new DbContextOptionsBuilder<PlatformIdentityDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Authoring:AuthorAccountIds:0"] = authorId.ToString("D"),
                    ["ConnectionStrings:Identity"] = ""
                });
            });

            builder.ConfigureTestServices(services =>
            {
                //replace the fake session manager with the real implementation
                services.RemoveAll<ISessionManager>();
                services.AddScoped<ISessionManager, SessionManager>();

                //the real manager reads accounts and sessions from the test database
                services.RemoveAll<PlatformIdentityDbContext>();
                services.AddScoped<PlatformIdentityDbContext>(_ => new PlatformIdentityDbContext(databaseOptions));
                services.RemoveAll<IDraftRepository>();
                services.AddSingleton<IDraftRepository>(repository);
            });
        });

        //create an active account and a session that expires in one hour
        using(var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
            var now = DateTimeOffset.UtcNow;

            db.Accounts.Add(new UserAccount(authorId, $"{authorId:N}@example.test"));
            db.Sessions.Add(new Session(
                id: Guid.NewGuid(),
                userId: authorId,
                tokenHash: SHA256.HashData(Encoding.UTF8.GetBytes(sessionToken)),
                sessionHandle: Guid.NewGuid(),
                authLevel: AuthLevel.Active,
                createdAt: now,
                expiresAt: now.AddHours(1)
            ));
            await db.SaveChangesAsync();
        }

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={sessionToken}");

        //first prove that this session gives the active author access
        using var before = await client.GetAsync("/api/authoring/templates");
        Assert.That(before.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        //change the account status after issuing the session
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
            var account = await db.Accounts.SingleAsync(a => a.Id == authorId);
            account.Status = newStatus;
            await db.SaveChangesAsync();
        }

        //reuse the same session cookie to attempt draft selection
        using var response = await client.PostAsync($"/api/authoring/templates/{templateId}/drafts", JsonContent.Create(new { labId = Guid.NewGuid() }));
        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(repository.Count, Is.Zero);
        });
    }

    [TestCase(2, HttpStatusCode.OK)]
    [TestCase(1, HttpStatusCode.Conflict)]
    [TestCase(0, HttpStatusCode.BadRequest)]
    public async Task Author_UpdatesOwnDraft_ChecksVersionAndSavedContent(int expectedVersion, HttpStatusCode expectedStatus)
    {
        var authorId = Guid.NewGuid();
        var draftId = Guid.NewGuid();
        var templateId = Guid.NewGuid();
        var repository = new InMemoryDraftRepository();

        var draft = LabDraft.Create(draftId, authorId, LabContent.Create("Initial title", "", LabType.AccessControl).Value(), sourceTemplateId: templateId).Value();

        //prepare a draft whose current saved version is 2
        draft.Edit(LabContent.Create("Current saved title", "", LabType.AccessControl).Value(), expectedVersion: 1).Value();
        await repository.AddAsync(draft);

        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AuthoringTests:SessionUserId"] = authorId.ToString("D"),
                    ["Authoring:AuthorAccountIds:0"] = authorId.ToString("D")
                });
            });

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDraftRepository>();
                services.AddSingleton<IDraftRepository>(repository);
            });
        });

        using var client = factory.CreateCsrfClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");

        using var response = await client.PutAsJsonAsync($"/api/authoring/drafts/{draftId}", new{title = "Updated title", goal = "Updated goal", type = "LogAnalysis", expectedVersion});
        Assert.That(response.StatusCode, Is.EqualTo(expectedStatus));

        var stored = (await repository.GetAsync(draftId)).Value();
        Assert.That(stored, Is.Not.Null);

        //successful updates advance the version; reject updated preserve content
        var updateSucceeded = expectedStatus == HttpStatusCode.OK;
        Assert.That(stored!.Content.Title, Is.EqualTo(updateSucceeded ? "Updated title" : "Current saved title"));
        Assert.That(stored.Content.Goal, Is.EqualTo(updateSucceeded ? "Updated goal" : ""));
        Assert.That(stored.Content.Type, Is.EqualTo(updateSucceeded ? LabType.LogAnalysis : LabType.AccessControl));
        Assert.That(stored.Version, Is.EqualTo(updateSucceeded ? 3 : 2));

        //editing preserves ownership, identity and template origin
        Assert.That(stored.Id, Is.EqualTo(draftId));
        Assert.That(stored.OwnerId, Is.EqualTo(authorId));
        Assert.That(stored.SourceTemplateId, Is.EqualTo(templateId));
        //successful and rejected updates preserve the laboratory identity
        Assert.That(stored.LabId, Is.EqualTo(draft.LabId));

        if(updateSucceeded)
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

            Assert.That(body.RootElement.GetProperty("version").GetInt32(), Is.EqualTo(3));
            Assert.That(body.RootElement.GetProperty("title").GetString(), Is.EqualTo("Updated title"));
            Assert.That(body.RootElement.GetProperty("labId").GetGuid(), Is.EqualTo(draft.LabId));
        }
    }

    [TestCase(false, true, DraftStatus.Draft, HttpStatusCode.NotFound)]
    [TestCase(true, false, DraftStatus.Draft, HttpStatusCode.NotFound)]
    [TestCase(true, true, DraftStatus.InReview, HttpStatusCode.Conflict)]
    public async Task DraftUpdate_UnavailableOrNonEditableDraft_IsRejected(bool draftExists, bool isOwner, DraftStatus status, HttpStatusCode expectedStatus)
    {
        var authorId = Guid.NewGuid();
        var ownerId = isOwner ? authorId : Guid.NewGuid();
        var draftId = Guid.NewGuid();
        var repository = new InMemoryDraftRepository();

        var originalContent = LabContent.Create("Saved title", "Saved goal", LabType.AccessControl).Value();

        if(draftExists)
        {
            //rehydrate allows the test to prepare a draft already in preview
            var draft = LabDraft.Rehydrate(draftId, ownerId, null, status, originalContent, 1, Guid.NewGuid()).Value();
            await repository.AddAsync(draft);
        }

        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AuthoringTests:SessionUserId"] = authorId.ToString("D"),
                    ["Authoring:AuthorAccountIds:0"] = authorId.ToString("D")
                });
            });

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDraftRepository>();
                services.AddSingleton<IDraftRepository>(repository);
            });
        });

        using var client = factory.CreateCsrfClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");

        using var response = await client.PutAsJsonAsync($"/api/authoring/drafts/{draftId}", new{title = "Attempted change", goal = "Attempted goal", type = "LogAnalysis", expectedVersion = 1});
        Assert.That(response.StatusCode, Is.EqualTo(expectedStatus));

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var expectedError = expectedStatus == HttpStatusCode.NotFound ? "draft_not_found" : "draft_not_editable";

        Assert.That(body.RootElement.GetProperty("error").GetString(), Is.EqualTo(expectedError));
        Assert.That(repository.Count, Is.EqualTo(draftExists ? 1 : 0));

        //a rejected update preserves all previously saved data
        if(draftExists)
        {
            var stored = (await repository.GetAsync(draftId)).Value();
            Assert.That(stored, Is.Not.Null);
            Assert.That(stored!.Content, Is.EqualTo(originalContent));
            Assert.That(stored.OwnerId, Is.EqualTo(ownerId));
            Assert.That(stored.Status, Is.EqualTo(status));
            Assert.That(stored.Version, Is.EqualTo(1));
        }
    }

    [TestCase(false, "Updated draft", "AccessControl", HttpStatusCode.Forbidden)]
    [TestCase(true, "", "AccessControl", HttpStatusCode.BadRequest)]
    [TestCase(true, "Updated draft", "UnknownType", HttpStatusCode.BadRequest)]
    public async Task DraftUpdate_InvalidRequest_PreservesStoredDraft(bool sendCsrf, string title, string type, HttpStatusCode expectedStatus)
    {
        var authorId = Guid.NewGuid();
        var repository = new InMemoryDraftRepository();
        var originalContent = LabContent.Create("Original draft", "Original goal", LabType.AccessControl).Value();

        var original = LabDraft.Create(Guid.NewGuid(), authorId, originalContent).Value();
        await repository.AddAsync(original);

        using var baseFactory = new AuthoringHostFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AuthoringTests:SessionUserId"] = authorId.ToString("D"),
                    ["Authoring:AuthorAccountIds:0"] = authorId.ToString("D")
                });
            });

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDraftRepository>();
                services.AddSingleton<IDraftRepository>(repository);
            });
        });

        //only the CSRF case omits the token. other cases test input validation
        using var client = sendCsrf ? factory.CreateCsrfClient() : factory.CreateClient();

        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookie.Name}={AuthoringHostFactory.SessionToken}");

        using var response = await client.PutAsJsonAsync($"/api/authoring/drafts/{original.Id}", new{title, goal = "Updated goal", type, expectedVersion = 1});

        Assert.That(response.StatusCode, Is.EqualTo(expectedStatus));
        //a rejected request must preserve content, ownership and identifiers
        var stored = (await repository.GetAsync(original.Id)).Value();
        Assert.That(stored, Is.Not.Null);
        Assert.That(repository.Count, Is.EqualTo(1));
        Assert.That(stored!.Content, Is.EqualTo(originalContent));
        Assert.That(stored.Version, Is.EqualTo(1));
        Assert.That(stored.OwnerId, Is.EqualTo(authorId));
        Assert.That(stored.LabId, Is.EqualTo(original.LabId));
        Assert.That(stored.Status, Is.EqualTo(DraftStatus.Draft));
    }

    private sealed class DenyingAccessDecision : IAccessDecision
    {
        public AccessRequest? Request {get; private set;}

        public ValueTask<AccessDecision> DecideAsync(AccessRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            return ValueTask.FromResult(AccessDecision.Deny(AccessDenialReason.PolicyDenied, request.CorrelationId));
        }
    }

    private sealed class AuthoringHostFactory : WebApplicationFactory<Program>
    {
        public const string SessionToken = "authoring-test-session";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISessionManager>();
                services.AddScoped<ISessionManager, TestSessionManager>();

                //LAB is not under test here: every laboratory exists and belongs to the caller
                services.RemoveAll<ILaboratoryDirectory>();
                services.AddSingleton<ILaboratoryDirectory>(FakeLaboratoryDirectory.AllowAll());
            });
        }
    }

    private sealed class TestSessionManager(IConfiguration configuration) : ISessionManager
    {
        public Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default)
        {
            var sessionUserId = configuration["AuthoringTests:SessionUserId"] ?? configuration["Identity:DevSubjectId"];

            if(token == AuthoringHostFactory.SessionToken && Guid.TryParse(sessionUserId, out var userId))
            {
                return Task.FromResult<ValidateSession?>(new ValidateSession(Guid.NewGuid(), userId, AuthLevel.Active));
            }

            return Task.FromResult<ValidateSession?>(null);
        }


        public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
    }
}