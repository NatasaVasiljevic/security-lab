using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Moq;
using Platform.Identity.Enums.PasswordReset;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Options.PasswordReset;

namespace Platform.Identity.Tests.Integration.Persistence.PasswordReset;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordResetLinkConfigurationTests
    : IntegrationTestBase
{
    [Test]
    public void Resolve_ValidConfiguration_ShouldBindExpectedValues()
    {
        // Arrange
        using WebApplicationFactory<Program> host =
            Factory.WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration(
                    (context, configuration) =>
                    {
                        configuration.AddInMemoryCollection(
                            CreateConfiguration("587"));
                    });
            });

        using IServiceScope scope =
            host.Services.CreateScope();

        // Act
        PasswordResetLinkOptions settings =
            scope.ServiceProvider
                .GetRequiredService<IOptions<PasswordResetLinkOptions>>()
                .Value;

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                settings.FrontendUrl,
                Is.EqualTo(
                    "https://scutum.example.test/reset-password"));

            Assert.That(
                settings.Smtp.Host,
                Is.EqualTo("smtp.example.test"));

            Assert.That(
                settings.Smtp.Port,
                Is.EqualTo(587));

            Assert.That(
                settings.Smtp.Username,
                Is.EqualTo("smtp-test-user"));

            Assert.That(
                settings.Smtp.Password,
                Is.EqualTo("smtp-test-secret"));

            Assert.That(
                settings.Smtp.FromAddress,
                Is.EqualTo("no-reply@example.test"));
        });
    }

    [TestCase("invalid")]
    [TestCase("2147483648")]
    [TestCase("0")]
    [TestCase("65536")]
    public async Task SendAsync_InvalidConfiguredPort_ShouldReturnInvalidConfiguration(
        string port)
    {
        // Arrange
        Mock<IPasswordResetRecipientReader> reader =
            new(MockBehavior.Strict);

        Mock<IPasswordResetMailTransport> transport =
            new(MockBehavior.Strict);

        using WebApplicationFactory<Program> host =
            Factory.WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration(
                    (context, configuration) =>
                    {
                        configuration.AddInMemoryCollection(
                            CreateConfiguration(port));
                    });

                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IPasswordResetRecipientReader>();
                    services.RemoveAll<IPasswordResetMailTransport>();

                    services.AddSingleton(reader.Object);
                    services.AddSingleton(transport.Object);
                });
            });

        using IServiceScope scope =
            host.Services.CreateScope();

        IPasswordResetLinkSender sender =
            scope.ServiceProvider
                .GetRequiredService<IPasswordResetLinkSender>();

        IResetTokenGenerator generator =
            scope.ServiceProvider
                .GetRequiredService<IResetTokenGenerator>();

        TimeProvider clock =
            scope.ServiceProvider
                .GetRequiredService<TimeProvider>();

        string token = generator.GenerateToken();

        // Act
        PasswordResetLinkDeliveryResult result =
            await sender.SendAsync(
                Guid.NewGuid(),
                token,
                clock.GetUtcNow().AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.InvalidConfiguration));

        Assert.That(result.IsSuccessful, Is.False);

        reader.VerifyNoOtherCalls();
        transport.VerifyNoOtherCalls();
    }

    private static Dictionary<string, string?> CreateConfiguration(
        string port) =>
        new()
        {
            ["PasswordReset:FrontendUrl"] =
                "https://scutum.example.test/reset-password",

            ["PasswordReset:Smtp:Host"] =
                "smtp.example.test",

            ["PasswordReset:Smtp:Port"] =
                port,

            ["PasswordReset:Smtp:Username"] =
                "smtp-test-user",

            ["PasswordReset:Smtp:Password"] =
                "smtp-test-secret",

            ["PasswordReset:Smtp:FromAddress"] =
                "no-reply@example.test"
        };
}