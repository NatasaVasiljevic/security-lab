using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Platform.Access.AspNet;
using Platform.Api.Interfaces.Identity;
using Platform.Api.Modules.Access.Development;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Development;

namespace Platform.Access.Tests;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class Acc08DevelopmentEndpointTests
{
    private sealed class InnerSubjectProvider : IAccessSubjectProvider
    {
        public SubjectRef? Subject { get; init; }

        public ValueTask<SubjectRef?> GetSubjectAsync(
            HttpContext httpContext,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Subject);
    }

    [Test]
    public async Task ACC08_ValidPersonaMapsToSeedAccount()
    {
        var inner = new InnerSubjectProvider
        {
            Subject = new SubjectRef("99999999-9999-9999-9999-999999999999", AccountState.Active)
        };
        var provider = new Acc08DevelopmentSubjectProvider(inner);
        var context = DemoContext("student-a");

        var subject = await provider.GetSubjectAsync(context);

        Assert.That(subject, Is.Not.Null);
        Assert.That(subject!.Id, Is.EqualTo(AccessDevelopmentSeed.StudentA.ToString("D")));
        Assert.That(subject.State, Is.EqualTo(AccountState.Active));
    }

    [Test]
    public async Task ACC08_InvalidPersonaReturnsNoSubject()
    {
        var provider = new Acc08DevelopmentSubjectProvider(new InnerSubjectProvider());
        var subject = await provider.GetSubjectAsync(DemoContext("unknown-persona"));

        Assert.That(subject, Is.Null);
    }

    [Test]
    public async Task ACC08_NonDemoRouteFallsBackToInnerProvider()
    {
        var innerSubject = new SubjectRef(
            "99999999-9999-9999-9999-999999999999",
            AccountState.Active);
        var provider = new Acc08DevelopmentSubjectProvider(new InnerSubjectProvider
        {
            Subject = innerSubject
        });
        var context = new DefaultHttpContext();
        context.SetEndpoint(new Endpoint(
            null,
            new EndpointMetadataCollection(),
            "non-demo"));

        var subject = await provider.GetSubjectAsync(context);

        Assert.That(subject, Is.SameAs(innerSubject));
    }

    [TestCase("false")]
    [TestCase("0")]
    [TestCase("yes")]
    [TestCase("")]
    [TestCase(null)]
    public void ACC08_DemoDisabledWithoutExplicitTrue(string? flag)
    {
        var environment = new FakeEnvironment("Development");
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(flag is null
                ? new Dictionary<string, string?>()
                : new Dictionary<string, string?>
                {
                    [Acc08DevelopmentEndpoints.DevelopmentSourcesKey] = flag
                })
            .Build();

        Assert.That(
            Acc08DevelopmentEndpoints.Enabled(environment, configuration),
            Is.False);
    }

    [Test]
    public void ACC08_DemoEnabledOnlyInDevelopmentWithFlag()
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [Acc08DevelopmentEndpoints.DevelopmentSourcesKey] = "TRUE"
            })
            .Build();

        Assert.That(
            Acc08DevelopmentEndpoints.Enabled(new FakeEnvironment("Development"), configuration),
            Is.True);
        Assert.That(
            Acc08DevelopmentEndpoints.Enabled(new FakeEnvironment("Production"), configuration),
            Is.False);
    }

    private static DefaultHttpContext DemoContext(string persona)
    {
        var context = new DefaultHttpContext();
        context.Request.RouteValues["persona"] = persona;
        context.SetEndpoint(new Endpoint(
            null,
            new EndpointMetadataCollection(new Acc08DevelopmentEndpointMetadata()),
            "acc08-demo"));
        return context;
    }

    private sealed class FakeEnvironment(string name)
        : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Platform.Access.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
