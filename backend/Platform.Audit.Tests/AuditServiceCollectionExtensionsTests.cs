using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;

namespace Platform.Audit.Tests;

[TestFixture]
public sealed class AuditServiceCollectionExtensionsTests
{
    [Test]
    public void AddAudit_WithoutConfiguration_RegistersWriterAndDoesNotThrow()
    {
        var services = new ServiceCollection();

        Assert.DoesNotThrow(() => services.AddAudit(configuration: null!));

        Assert.That(services.Any(descriptor => descriptor.ServiceType == typeof(ITrustedAuditWriter)), Is.True);
    }

    [Test]
    public Task AddAudit_WithNullConfiguration_WriteReturnsUnavailable() =>
        AssertWriteReturnsUnavailableAsync(null!);

    [Test]
    public Task AddAudit_WithEmptyConfiguration_WriteReturnsUnavailable() =>
        AssertWriteReturnsUnavailableAsync(new ConfigurationBuilder().Build());

    private static async Task AssertWriteReturnsUnavailableAsync(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddAudit(configuration);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<ITrustedAuditWriter>();

        var result = await writer.WriteAsync(
            new AuditEventDraft(AuditEventTypes.AuthLoginThrottled, AuditOutcome.Denied),
            AuditDraftExamples.AnonymousContext);

        Assert.That(result.Status, Is.EqualTo(AuditWriteStatus.Unavailable));
    }
}
