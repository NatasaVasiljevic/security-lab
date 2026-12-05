using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Platform.Access.Contracts;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Resources;
using Platform.Api.Modules.Access;
using Platform.Api.Modules.Access.Integration;

namespace Platform.Access.Tests;

[TestFixture]
public sealed class AttemptResourceResolverTests
{
    [Test]
    public async Task ACC08_AttemptDecision_UsesOneAttSnapshotAcrossResolvers()
    {
        var snapshot = new AttemptSnapshot(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            AttemptState.InProgress,
            4);
        var handler = new AttemptHandler(snapshot);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://att.example/") };
        var store = new HttpAttemptStore(client);
        var reviewAuthorization = new AttemptReviewAuthorization();
        var attributes = new AttemptResourceAttributeResolver(new AttemptStoreScopeFactory(store), reviewAuthorization);
        var resources = new AttemptResourceResolver(
            new AttemptResourceResolver.Original(new EmptyResourceDescriptorResolver(), false),
            attributes);
        var resource = new ResourceRef("attempt", snapshot.Id.ToString("D"));

        var descriptor = await attributes.ResolveAsync(resource, CancellationToken.None);
        var owner = await resources.ResolveOwnerIdAsync(resource);
        var course = await resources.ResolveCourseIdAsync(resource);

        Assert.Multiple(() =>
        {
            Assert.That(descriptor?.OwnerId, Is.EqualTo(snapshot.OwnerId));
            Assert.That(descriptor?.CourseId, Is.EqualTo(snapshot.CourseId));
            Assert.That(owner, Is.EqualTo(snapshot.OwnerId));
            Assert.That(course, Is.EqualTo(snapshot.CourseId));
            Assert.That(handler.RequestCount, Is.EqualTo(1));
        });

        await attributes.ResolveAsync(resource, CancellationToken.None);
        Assert.That(handler.RequestCount, Is.EqualTo(2),
            "A later decision must load a fresh ATT snapshot.");
    }

    private sealed class AttemptHandler(AttemptSnapshot snapshot) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(snapshot)
            };
            response.Headers.Add(HttpAttemptStore.ContractHeader, HttpAttemptStore.Contract);
            return Task.FromResult(response);
        }
    }

    private sealed class AttemptStoreScopeFactory(HttpAttemptStore store) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new AttemptStoreScope(store);
    }

    private sealed class AttemptStoreScope(HttpAttemptStore store) : IServiceScope
    {
        public IServiceProvider ServiceProvider { get; } = new AttemptStoreProvider(store);

        public void Dispose() { }
    }

    private sealed class AttemptStoreProvider(HttpAttemptStore store) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(HttpAttemptStore) ? store : null;
    }
}
