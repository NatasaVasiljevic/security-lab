using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using NUnit.Framework;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.Access;
using Platform.Api.Modules.Access.Api;
using Platform.Api.Modules.Administration.Api;

namespace Platform.Coursework.Tests;

[TestFixture]
public sealed class CourseworkStartupTests
{
    [TestCase(null, false, false)]
    [TestCase("false", false, false)]
    [TestCase("true", true, false)]
    [TestCase("invalid", false, true)]
    public void ReadFlagReturnsExpectedResult(string? value, bool enabled, bool invalid)
    {
        const string key = AttemptEndpoints.EnabledSetting;
        var builder = new ConfigurationBuilder();
        if (value is not null) builder.AddInMemoryCollection(new Dictionary<string, string?> { [key] = value });

        var result = CourseworkRegistration.ReadFlag(builder.Build(), key);

        Assert.That(result.Enabled, Is.EqualTo(enabled));
        Assert.That(result.Error, Is.EqualTo(invalid ? $"Invalid boolean setting: {key}." : null));
    }

    [Test]
    public async Task DraftPolicyDeniesAndLogsCorrelationWhenAProviderIsNotRegistered()
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        var logger = new FakeLogger<RuntimeDraftPolicy>();
        var policy = new RuntimeDraftPolicy(services.GetRequiredService<IServiceScopeFactory>(), logger);
        const string correlation = "missing-attempt-provider";
        var request = new AccessRequest(new(Guid.NewGuid().ToString("D"), AccountState.Active),
            AttemptPolicy.Update, new("attempt", Guid.NewGuid().ToString("D")), correlation);

        Assert.That(await policy.EvaluateAsync(request), Is.False);
        Assert.That(logger.Collector.GetSnapshot().Any(entry => entry.Level == LogLevel.Warning &&
            entry.GetStructuredStateValue("CorrelationId") == correlation), Is.True);
    }

    [TestCase("Kt1Demo:Enabled")]
    [TestCase(AttemptEndpoints.EnabledSetting)]
    [TestCase(AdministrationEndpoints.EnabledSetting)]
    public async Task InvalidFeatureFlagStopsApiWithExitCodeOne(string setting)
    {
        var directory = Directory.CreateTempSubdirectory("coursework-startup-");
        try
        {
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                WorkingDirectory = directory.FullName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
            start.ArgumentList.Add("--urls");
            start.ArgumentList.Add("http://127.0.0.1:0");
            start.Environment["DOTNET_ENVIRONMENT"] = "Development";
            start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
            start.Environment["CourseworkAttempts__Enabled"] = "false";
            start.Environment["CourseworkAdministration__Enabled"] = "false";
            start.Environment[setting.Replace(":", "__")] = "invalid";

            using var process = Process.Start(start);
            Assert.That(process, Is.Not.Null);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var output = process!.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                _ = await output;
                Assert.That(process.ExitCode, Is.EqualTo(1));
                Assert.That(await error, Does.Contain($"Invalid boolean setting: {setting}."));
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
