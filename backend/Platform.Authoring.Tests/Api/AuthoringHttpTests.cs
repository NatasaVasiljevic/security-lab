using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Platform.Authoring.Application;

using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Authoring.Tests.Fakes;

using Microsoft.Extensions.Configuration;

using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Services.Identity;

using ISessionManager = Platform.Identity.Interfaces.Sessions.ISessionManager;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Testing;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.Authoring.Tests.Api;

[TestFixture]
public sealed class AuthoringHttpRequests
{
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
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/authoring/templates/{templateId}/drafts");

        using var response = await client.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var draft = body.RootElement;
        var draftId = draft.GetProperty("id").GetGuid();

        //check the same repository that DraftService writes to
        var repository = factory.Services.GetRequiredService<IDraftRepository>();
        var storedDraft = await repository.GetAsync(draftId);

        Assert.Multiple(() =>
        {
            Assert.That(draftId, Is.Not.EqualTo(Guid.Empty));
            Assert.That(draftId, Is.Not.EqualTo(templateId));
            Assert.That(draft.GetProperty("sourceTemplateId").GetGuid(), Is.EqualTo(templateId));
            Assert.That(draft.GetProperty("ownerId").GetGuid(), Is.EqualTo(assistantId));
            Assert.That(draft.GetProperty("title").GetString(), Is.EqualTo("Access control and ownership"));
            Assert.That(storedDraft, Is.Not.Null);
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
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/authoring/templates/{unknownTemplateId}/drafts");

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
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/authoring/templates/{templateId}/drafts");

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
        using var response = await client.PostAsync($"/api/authoring/templates/{templateId}/drafts", null);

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
        using var response = await client.PostAsync($"/api/authoring/templates/{templateId}/drafts", null);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var draftId = body.RootElement.GetProperty("id").GetGuid();
        var repository = factory.Services.GetRequiredService<IDraftRepository>();
        var storedDraft = await repository.GetAsync(draftId);
        Assert.That(body.RootElement.GetProperty("ownerId").GetGuid(), Is.EqualTo(assistantId));
        Assert.That(storedDraft, Is.Not.Null);
        Assert.That(storedDraft!.OwnerId, Is.EqualTo(assistantId));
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