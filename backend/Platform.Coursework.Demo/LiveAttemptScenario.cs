using Platform.Api.Modules.Access;
using static Platform.Coursework.Demo.LiveScenario;

namespace Platform.Coursework.Demo;

internal static class LiveAttemptScenario
{
    public static async Task<bool> RunAsync(DemoFixture fixture, LiveApiProcess api, AttemptDemoStub stub,
        LiveReport report, CancellationToken ct)
    {
        var draft = $"/api/resource-attempts/{stub.DraftId:D}";
        var submitted = $"/api/resource-attempts/{stub.SubmittedId:D}";
        using var anonymous = new LiveSession(api, report);
        if (await anonymous.SendAsync("Anonymous draft read is denied", HttpMethod.Get, draft, null, [401], ct) is null) return false;

        using var owner = new LiveSession(api, report);
        using var other = new LiveSession(api, report);
        if (!await owner.LoginAsync("Owner signs in through Identity", fixture.RootA, fixture.Password, ct)) return false;
        if (!await other.LoginAsync("Other student on the same demo course signs in", fixture.Delegate, fixture.Password, ct)) return false;

        var initialReply = await owner.SendAsync("Owner reads their draft", HttpMethod.Get, draft, null, [200], ct);
        if (initialReply is null) return false;
        if (initialReply.Parse<AttemptView>() is not { } initial) return report.Fail("InvalidAttemptResponse");
        if (!report.Check("Initial draft matches the seeded attempt", initial.Id == stub.DraftId && initial.Version == 1)) return false;
        const string revisedAnswer = "Edited during the ACC-04 demo";
        var updatedReply = await owner.SendAsync("Owner saves own draft with CSRF token", HttpMethod.Put, draft + "/answer",
            new UpdateDraftRequest(revisedAnswer, initial.Version), [200], ct);
        if (updatedReply is null) return false;
        if (updatedReply.Parse<AttemptView>() is not { } updated) return report.Fail("InvalidAttemptResponse");
        if (!report.Check("Saving advances the version and returns the edited answer",
            updated == new AttemptView(stub.DraftId, revisedAnswer, initial.Version + 1))) return false;
        var reloadedReply = await owner.SendAsync("Owner reloads the saved draft", HttpMethod.Get, draft, null, [200], ct);
        if (reloadedReply is null) return false;
        if (reloadedReply.Parse<AttemptView>() is not { } reloaded) return report.Fail("InvalidAttemptResponse");
        if (!report.Check("Reload returns the saved answer and version", reloaded == updated)) return false;

        if (await owner.SendAsync("A stale version cannot overwrite the newer draft", HttpMethod.Put, draft + "/answer",
            new UpdateDraftRequest("Stale demo edit", initial.Version), [409], ct) is null) return false;
        var foreign = await other.SendAsync("A student cannot read another student's draft", HttpMethod.Get, draft, null, [404], ct);
        if (foreign is null) return false;
        var missing = await other.SendAsync("A missing attempt returns the same status", HttpMethod.Get,
            $"/api/resource-attempts/{Guid.NewGuid():D}", null, [404], ct);
        if (missing is null) return false;
        if (!report.Check("Foreign and missing attempt responses have the same body", foreign.Body == missing.Body)) return false;
        if (await other.SendAsync("A student cannot save another student's draft", HttpMethod.Put, draft + "/answer",
            new UpdateDraftRequest("Another student's demo edit", updated.Version), [404], ct) is null) return false;
        if (await owner.SendAsync("A submitted attempt cannot be edited as a draft", HttpMethod.Put, submitted + "/answer",
            new UpdateDraftRequest("Edit after submission", 1), [404], ct) is null) return false;

        var finalReply = await owner.SendAsync("Owner reads the draft after the denied writes", HttpMethod.Get, draft, null, [200], ct);
        if (finalReply is null) return false;
        if (finalReply.Parse<AttemptView>() is not { } final) return report.Fail("InvalidAttemptResponse");
        if (!report.Check("Denied writes leave the saved answer and version unchanged", final == updated && stub.WriteCount == 1)) return false;
        report.Stage = "complete";
        return true;
    }
}
