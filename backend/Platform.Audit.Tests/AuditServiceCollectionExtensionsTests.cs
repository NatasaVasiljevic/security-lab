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
}
