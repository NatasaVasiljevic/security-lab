using System.Text.Json;
using FluentResults;

namespace Platform.Coursework.Demo;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args is [LiveAttemptApi.ChildArgument]) return await LiveAttemptApi.RunAsync();
        var attemptDemo = args is ["--attempt-demo"];
        if (args.Length != 0 && !attemptDemo)
        {
            Console.Error.WriteLine("Run from the repository root using scripts/demo-coursework-live.ps1, optionally with -AttemptDemo.");
            return 2;
        }
        var root = Path.GetFullPath(Directory.GetCurrentDirectory());
        if (!File.Exists(Path.Combine(root, "backend", "Platform.Api", "Platform.Api.csproj")))
        { Console.Error.WriteLine("The repository root is required."); return 2; }
        var bootstrap = Environment.GetEnvironmentVariable("COURSEWORK_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(bootstrap))
        { Console.Error.WriteLine("Use the isolated launcher or an explicitly dedicated COURSEWORK_TEST_POSTGRES server."); return 2; }

        var runId = Guid.TryParseExact(Environment.GetEnvironmentVariable("COURSEWORK_LIVE_RUN_ID"), "N", out var id)
            ? id.ToString("N") : Guid.NewGuid().ToString("N");
        var report = new LiveReport(runId, attemptDemo);
        var results = Path.Combine(root, "TestResults", "coursework-live-" + report.RunId);
        Directory.CreateDirectory(results);
        var evidence = Path.Combine(results, attemptDemo ? "live-attempts.json" : "live-administration.json");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var interrupt = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; interrupt.Cancel(); };
        Console.CancelKeyPress += cancel;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, interrupt.Token);
        DemoFixture? fixture = null;
        LiveApiProcess? api = null;
        AttemptDemoStub? stub = null;
        async Task<bool> RunAsync()
        {
            report.Stage = "prepare-isolated-provider-state";
            fixture = new DemoFixture(root, bootstrap, report.RunId);
            if (!await fixture.InitializeAsync(linked.Token, stage => report.Stage = stage, includeAdministration: !attemptDemo))
                return report.Fail("FixtureSetupFailed");
            if (attemptDemo)
            {
                report.Stage = "start-loopback-att-stub";
                stub = new AttemptDemoStub(fixture);
                await stub.StartAsync(linked.Token);
            }
            report.Stage = "start-https-kestrel-api";
            api = new LiveApiProcess(fixture, stub);
            var started = await api.StartAsync(linked.Token);
            if (started != ApiStartResult.Started) return report.Fail(started.ToString());
            return stub is not null
                ? await LiveAttemptScenario.RunAsync(fixture, api, stub, report, linked.Token)
                : await LiveScenario.RunAsync(fixture, api, report, linked.Token);
        }

        var run = await Result.Try<bool>(RunAsync, fault => new Error(fault.GetType().Name));
        report.Succeeded = run.IsSuccess && run.ValueOrDefault;
        if (run.IsFailed) report.Fail(linked.IsCancellationRequested ? "DemoCancelled" : run.Errors[0].Message);
        Console.CancelKeyPress -= cancel;

        // Report each cleanup result without exposing inputs or diagnostic details from providers.
        async ValueTask<bool> Cleanup(string component, Func<ValueTask> dispose)
        {
            var result = await Result.Try(dispose, fault => new Error(fault.GetType().Name));
            if (result.IsFailed) report.CleanupErrors.Add($"{component}: {result.Errors[0].Message}");
            return result.IsSuccess;
        }
        if (api is not null) await Cleanup("API", api.DisposeAsync);
        if (stub is not null) await Cleanup("ATT stub", stub.DisposeAsync);
        if (fixture is not null)
        {
            report.IsolatedStateRemoved = await Cleanup("Fixture", fixture.DisposeAsync);
        }
        report.FinishedAt = DateTimeOffset.UtcNow;
        if (report.CleanupErrors.Count != 0) report.Succeeded = false;
        var saved = await Result.Try(() => File.WriteAllTextAsync(evidence, JsonSerializer.Serialize(report,
            new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true })));
        if (saved.IsFailed)
        {
            Console.Error.WriteLine("Live demonstration evidence could not be saved.");
            return 1;
        }
        if (!report.Succeeded)
        {
            Console.Error.WriteLine($"Live demonstration failed at {report.Stage} ({report.FailureType ?? "CleanupFailed"}).");
            if (attemptDemo && api is not null)
                foreach (var item in api.AttemptDiagnostics)
                    Console.Error.WriteLine("ACC-04 diagnostic: " + item);
        }
        var passed = report.Checks.Count(c => c.Passed);
        Console.WriteLine($"LIVE {report.Scenario} {(report.Succeeded ? "PASS" : "FAIL")}: {passed}/{report.Checks.Count} checks; HTTP={report.Checks.Count(c => c.Kind == "http")}. Evidence: {evidence}");
        return report.Succeeded ? 0 : 1;
    }
}

internal sealed class LiveReport(string runId, bool attemptDemo)
{
    public int SchemaVersion { get; } = 1;
    public string RunId { get; } = runId;
    public string Scenario { get; } = attemptDemo ? "ACC04" : "ADM08";
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? FinishedAt { get; set; }
    public string Mode { get; } = "Real HTTPS/Kestrel and disposable PostgreSQL providers";
    public string[] Providers { get; } = attemptDemo
        ? ["Identity/session", "Platform.Access", "local HTTPS ATT stub", "synthetic course membership"]
        : ["Identity/session", "ACC-01 catalog", "Platform.Access", "ADM-08 PostgreSQL", "central Audit"];
    public string[] UnclosedBoundaries { get; } = ["Actual ATT read/CAS provider", "Actual ACC-02 persistence on main", "Unmapped administrative audit types", "Human contract acceptance"];
    public string Stage { get; set; } = "initializing";
    public bool Succeeded { get; set; }
    public bool IsolatedStateRemoved { get; set; }
    public bool OriginalDelegateCookieReused { get; set; }
    public int ApiRestarts { get; set; }
    public string? FailureType { get; set; }
    public List<string> CleanupErrors { get; } = [];
    public List<LiveCheck> Checks { get; } = [];

    public bool Fail(string reason) { FailureType ??= reason; return false; }

    public bool Check(string name, bool passed, string kind = "state", int[]? expected = null, int? actual = null)
    {
        Stage = name;
        Checks.Add(new(name, kind, expected, actual, passed));
        Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name}" + (actual is null ? "" : $" : HTTP {actual}"));
        return passed || Fail("CheckFailed");
    }
}
internal sealed record LiveCheck(string Name, string Kind, int[]? ExpectedStatus, int? ActualStatus, bool Passed);
