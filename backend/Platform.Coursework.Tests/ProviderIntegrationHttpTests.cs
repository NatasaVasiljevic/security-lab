using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Platform.Access.Domain.Constants;
using Platform.Api.Modules.Access;
using Platform.Api.Modules.Access.Integration;
using Platform.Api.Modules.Administration;
using Platform.Api.Modules.Administration.Api;
using Platform.Api.Modules.Administration.Integration;
using Platform.Api.Modules.Kt1;
using Platform.Audit.Contracts;
using Platform.Identity.Enums;
using SharedMembership = Platform.Access.Domain.Models.CourseMembership;
using SharedRole = Platform.Access.Domain.Enums.CourseRole;
using MembershipStatus = Platform.Access.Domain.Enums.MembershipStatus;

namespace Platform.Coursework.Tests;

public sealed partial class AdministrationHttpTests
{
    private RootProvisioner Provisioner() => new(connection, factory.Services.GetRequiredService<ITrustedCourseDirectory>(),
        factory.Services.GetRequiredService<IdentityAdministrationAccounts>());
    private async Task RemoveFirstRoot()
        => await Sql("DELETE FROM coursework_admin.grants WHERE course_id=@id; DELETE FROM coursework_admin.course_settings WHERE course_id=@id",("id",DemoStore.Course));

    [Test]
    public async Task OperatorBootstrapUsesActualCatalogAndIdentityAndIsIdempotent()
    {
        await RemoveFirstRoot();
        var first = await Provisioner().BootstrapAsync(DemoStore.Course,DemoStore.Admin);
        var again = await Provisioner().BootstrapAsync(DemoStore.Course,DemoStore.Admin);
        Assert.That(first.Status, Is.EqualTo(RootProvisionStatus.Created));
        Assert.That(again.Status, Is.EqualTo(RootProvisionStatus.Existing));
        Assert.That(first.GrantId, Is.Not.Null);
        Assert.That(again.GrantId,Is.EqualTo(first.GrantId));
        Assert.That(await Sql("SELECT count(*) FROM coursework_admin.outbox WHERE action='course.root.bootstrap'"),Is.EqualTo(1L));
        Assert.That(await Sql("SELECT administrative_label FROM coursework_admin.course_settings WHERE course_id=@id",("id",DemoStore.Course)),Is.EqualTo("Catalog name A"));
        var (root,_) = await Login(DemoStore.Admin);
        Assert.That((await root.GetAsync(Path())).StatusCode,Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await root.PutAsJsonAsync(Path()+"/settings",new RenameCourseRequest("Local administrative label",1))).StatusCode,Is.EqualTo(HttpStatusCode.OK));
        await using var catalog=CoursesDb();
        Assert.That((await catalog.Courses.SingleAsync(c=>c.Id==DemoStore.Course)).Name,Is.EqualTo("Catalog name A"));
    }

    [TestCase("missing-course"),TestCase("archived-course"),TestCase("missing-account"),TestCase("blocked-account")]
    public async Task BootstrapRejectsUntrustedOrInactiveProviderRecords(string mode)
    {
        await RemoveFirstRoot();
        if (mode == "archived-course")
        {
            await using var catalog = CoursesDb();
            var course = await catalog.Courses.SingleAsync(c => c.Id == DemoStore.Course);
            Assert.That(course.Archive(DemoStore.Admin).IsSuccess, Is.True);
            await catalog.SaveChangesAsync();
        }
        if(mode=="blocked-account") { await using var db=IdentityDb(); await db.Accounts.Where(a=>a.Id==DemoStore.Admin).ExecuteUpdateAsync(s=>s.SetProperty(a=>a.Status,AccountStatus.Blocked)); }
        var result = await Provisioner().BootstrapAsync(
            mode == "missing-course" ? Guid.NewGuid() : DemoStore.Course,
            mode == "missing-account" ? Guid.NewGuid() : DemoStore.Admin);
        Assert.That(result.Status, Is.EqualTo(RootProvisionStatus.InactiveCourseOrAccount));
        Assert.That(await Sql("SELECT count(*) FROM coursework_admin.course_settings WHERE course_id=@id",("id",DemoStore.Course)),Is.Zero);
    }

    [Test]
    public async Task BootstrapCannotReplaceAnExistingRoot()
    {
        var result = await Provisioner().BootstrapAsync(DemoStore.Course, DemoStore.DelegateUser);
        Assert.That(result.Status, Is.EqualTo(RootProvisionStatus.RootConflict));
        Assert.That(result.GrantId, Is.Null);
    }

    [Test]
    public async Task BootstrapAuditFailureRollsBackBothRootAndSettings()
    {
        await RemoveFirstRoot();
        await Sql("""
            ALTER TABLE coursework_admin.outbox
            ADD CONSTRAINT reject_test_audit CHECK (false) NOT VALID;
            """);
        var result = await Provisioner().BootstrapAsync(DemoStore.Course, DemoStore.Admin);
        Assert.That(result.Status, Is.EqualTo(RootProvisionStatus.Unavailable));
        Assert.That(await Sql("SELECT count(*) FROM coursework_admin.course_settings WHERE course_id=@id",("id",DemoStore.Course)),Is.Zero);
    }

    [Test]
    public async Task ConcurrentBootstrapCreatesOneRootAndOneEvent()
    {
        await RemoveFirstRoot();
        var results = await Task.WhenAll(
            Provisioner().BootstrapAsync(DemoStore.Course, DemoStore.Admin).AsTask(),
            Provisioner().BootstrapAsync(DemoStore.Course, DemoStore.DelegateUser).AsTask());
        Assert.That(results.Select(x => x.Status), Is.EquivalentTo(new[] { RootProvisionStatus.Created, RootProvisionStatus.RootConflict }));
        Assert.That(await Sql("SELECT count(*) FROM coursework_admin.grants WHERE course_id=@id AND is_root",("id",DemoStore.Course)),Is.EqualTo(1L));
        Assert.That(await Sql("SELECT count(*) FROM coursework_admin.outbox WHERE action='course.root.bootstrap'"),Is.EqualTo(1L));
    }

    [TestCase("archived"),TestCase("deleted"),TestCase("outage")]
    public async Task CatalogChangesDenyExistingCookieWithoutRevealingCourseExistence(string mode)
    {
        var(root,cookie)=await Login(DemoStore.Admin);
        Assert.That((await root.GetAsync(Path())).StatusCode,Is.EqualTo(HttpStatusCode.OK));
        await using(var c=CoursesDb())
        {
            if(mode=="outage") await c.Database.ExecuteSqlRawAsync("ALTER TABLE courses.\"Courses\" RENAME TO unavailable_courses");
            else
            {
                var course = await c.Courses.SingleAsync(c => c.Id == DemoStore.Course);
                if (mode == "deleted")
                    course.IsDeleted = true;
                else
                    Assert.That(course.Archive(DemoStore.Admin).IsSuccess, Is.True);
                await c.SaveChangesAsync();
            }
        }
        var replay=Client(cookie);
        var present=await replay.GetAsync(Path()); var missing=await replay.GetAsync(Path(Guid.NewGuid()));
        Assert.That(present.StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await missing.Content.ReadAsStringAsync(),Is.EqualTo(await present.Content.ReadAsStringAsync()));
        Assert.That((await replay.PutAsJsonAsync(Path()+"/settings",new RenameCourseRequest("no",1))).StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
    }

    [TestCase(false, TestName = "ArchivedCourseAtPreflightCommitsDenialWithoutChangingSettings")]
    [TestCase(true, TestName = "UnavailableCatalogAtPreflightCommitsDenialWithoutChangingSettings")]
    public async Task CatalogFailureAtPreflightCommitsDenialWithoutChangingSettings(bool catalogUnavailable)
    {
        var (root, _) = await Login(DemoStore.Admin);
        var allowed = 0;
        factory.AfterAllow = async request =>
        {
            // Let the real middleware decision pass, then change the catalog before Execute.
            if (request.Action != AdministrationPolicy.Rename || ++allowed != 1) return;
            if (catalogUnavailable)
            {
                await Sql("ALTER TABLE courses.\"Courses\" RENAME TO unavailable_courses");
                return;
            }
            await using var catalog = CoursesDb();
            var course = await catalog.Courses.SingleAsync(c => c.Id == DemoStore.Course);
            Assert.That(course.Archive(DemoStore.Admin).IsSuccess, Is.True);
            await catalog.SaveChangesAsync();
        };

        using var response = await root.PutAsJsonAsync(Path() + "/settings", new RenameCourseRequest("must not be stored", 1));
        Assert.That(allowed, Is.EqualTo(1));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("""{"code":"RESOURCE_UNAVAILABLE"}"""));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        var correlation = response.Headers.GetValues("X-Correlation-ID").Single();
        Assert.That(await Sql("SELECT count(*) FROM coursework_admin.outbox"), Is.EqualTo(1L));
        Assert.That(await Sql("""
            SELECT count(*) FROM coursework_admin.outbox
            WHERE correlation_id = @correlation AND actor_id = @actor AND action = @action
              AND target_id = @course AND course_id = @course AND outcome = 'DENY'
              AND reason = 'COURSE_UNAVAILABLE' AND policy_version = 'adm08:v1'
              AND version_before IS NULL AND version_after IS NULL
            """, ("correlation", correlation), ("actor", DemoStore.Admin), ("action", AdministrationPolicy.Rename),
            ("course", DemoStore.Course)), Is.EqualTo(1L));
        Assert.That(await Sql("""
            SELECT count(*) FROM coursework_admin.course_settings
            WHERE course_id = @course AND administrative_label = 'Administrative label A' AND version = 1
            """, ("course", DemoStore.Course)), Is.EqualTo(1L));
    }

    [Test]
    public async Task CourseArchivedDuringMutationRollsBackBeforeCommit()
    {
        var(root,_)=await Login(DemoStore.Admin); int n=0;
        factory.AfterAllow = async request =>
        {
            if (request.Action != AdministrationPolicy.Rename || ++n != 2) return;
            await using var catalog = CoursesDb();
            var course = await catalog.Courses.SingleAsync(c => c.Id == DemoStore.Course);
            Assert.That(course.Archive(DemoStore.Admin).IsSuccess, Is.True);
            await catalog.SaveChangesAsync();
        };
        Assert.That((await root.PutAsJsonAsync(Path()+"/settings",new RenameCourseRequest("no",1))).StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await Sql("SELECT version FROM coursework_admin.course_settings WHERE course_id=@id",("id",DemoStore.Course)),Is.EqualTo(1));
        Assert.That(await Sql("SELECT count(*) FROM coursework_admin.outbox WHERE outcome='ALLOW'"),Is.Zero);
        Assert.That(await Sql("SELECT count(*) FROM coursework_admin.outbox WHERE outcome='DENY' AND reason='COURSE_UNAVAILABLE'"),Is.EqualTo(1L));
    }

    private async Task<AuditRelayResult> Relay()
    {
        await using var scope=factory.Services.CreateAsyncScope();
        return await new AdministrationAuditRelay(connection,scope.ServiceProvider.GetRequiredService<ITrustedAuditWriter>()).RunOnceAsync();
    }

    [Test]
    public async Task AuditRelayReportsUnavailableWhenTheBatchCannotStart()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var relay = new AdministrationAuditRelay("not a connection string",
            scope.ServiceProvider.GetRequiredService<ITrustedAuditWriter>());
        var result = await relay.RunOnceAsync();
        Assert.That(result.Status, Is.EqualTo(AuditRelayStatus.Unavailable));
        Assert.That(result.Acknowledged, Is.Zero);
    }

    [Test]
    public async Task RealCentralAuditAcknowledgesDelegationAndRevocationAndDeduplicatesCrashRetry()
    {
        var(root,_)=await Login(DemoStore.Admin); var grant=await Delegate(root);
        await root.PostAsJsonAsync(Path()+$"/delegations/{grant.Id}/revoke",new RevokeRequest(1));
        var first=await Relay(); Assert.That(first.Acknowledged,Is.EqualTo(2)); Assert.That(first.Failed,Is.Zero);
        Assert.That((await Relay()).Acknowledged,Is.Zero);
        Assert.That(await Sql("SELECT count(*) FROM audit.audit_events WHERE event_type LIKE 'course.delegation.%'"),Is.EqualTo(4L));
        Assert.That(await Sql("SELECT count(*) FROM audit.audit_events WHERE event_type LIKE 'course.delegation.%' AND actor_id=@actor",("actor",DemoStore.Admin)),Is.EqualTo(4L));
        await Sql("DELETE FROM coursework_admin.outbox_deliveries"); // simulate lost local receipts after successful central append
        Assert.That((await Relay()).Acknowledged,Is.EqualTo(2));
        Assert.That(await Sql("SELECT count(*) FROM audit.audit_events WHERE event_type LIKE 'course.delegation.%'"),Is.EqualTo(4L));
        Assert.That(await Sql("SELECT count(*) FROM coursework_admin.outbox"),Is.EqualTo(2L));
    }
    [Test]
    public async Task AuditOutageLeavesDeliveryUnacknowledgedAndRetrySucceeds()
    {
        var(root,_)=await Login(DemoStore.Admin); await Delegate(root);
        await Sql("ALTER TABLE audit.audit_events RENAME TO unavailable_events");
        var failed=await Relay(); Assert.That(failed.Acknowledged,Is.Zero); Assert.That(failed.Failed,Is.EqualTo(1));
        Assert.That(await Sql("SELECT count(*) FROM coursework_admin.outbox_deliveries"),Is.Zero);
        await Sql("ALTER TABLE audit.unavailable_events RENAME TO audit_events");
        Assert.That((await Relay()).Acknowledged,Is.EqualTo(1));
    }
    [Test]
    public async Task UnmappedSettingsEventsAreRetainedWithoutInventingCentralTypes()
    {
        var(root,_)=await Login(DemoStore.Admin);
        await root.PutAsJsonAsync(Path()+"/settings",new RenameCourseRequest("local label",1));
        var relay=await Relay(); Assert.That(relay.Acknowledged,Is.Zero); Assert.That(relay.RetainedWithoutCatalogMapping,Is.EqualTo(1));
        Assert.That(await Sql("SELECT count(*) FROM coursework_admin.outbox_deliveries"),Is.Zero);
    }

    private async Task EnableAttemptBoundary(bool membership=true)
    { await factory.DisposeAsync(); factory=new(connection,attempts:true,membershipProvider:membership); }
    private static string AttemptPath(Guid? id=null)=>$"/api/resource-attempts/{id??DemoStore.DraftAttempt}";

    [Test]
    public async Task Acc04ApiHasExplicitRequirementsAndDefaultDisabledRoutesRemainAbsent()
    {
        await EnableAttemptBoundary();
        var endpoints=factory.Services.GetServices<Microsoft.AspNetCore.Routing.EndpointDataSource>().SelectMany(s=>s.Endpoints)
            .Where(e=>e.Metadata.GetMetadata<Platform.Api.Modules.Access.Api.AttemptEndpointMetadata>() is not null).ToArray();
        Assert.That(endpoints.Length,Is.EqualTo(3));
        Assert.That(endpoints.All(e=>e.Metadata.GetOrderedMetadata<Platform.Access.Middleware.IAccessRequirementMetadata>().Count==1),Is.True);
        Assert.That(endpoints.All(e=>e.Metadata.GetMetadata<Platform.Access.Middleware.AllowPublicAttribute>() is null &&
            e.Metadata.GetMetadata<Platform.Access.Middleware.DelegatedAuthorizationAttribute>() is null),Is.True);
        await factory.DisposeAsync(); factory=new(connection);
        Assert.That((await Client().GetAsync(AttemptPath())).StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task Acc04OtherCourseTeacherAndAdministrativeRootCannotReadStudentAnswer()
    {
        await EnableAttemptBoundary();
        foreach(var id in new[]{DemoStore.ForeignTeacher,DemoStore.Admin})
        {
            var(client,_)=await Login(id);
            Assert.That((await client.GetAsync(AttemptPath(AttemptProviderDouble.ReviewAttempt)+"/review")).StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await client.GetAsync(AttemptPath())).StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
        }
        Assert.That(factory.Attempts.Reads,Is.Zero);
    }

    [TestCase(false), TestCase(true)]
    public async Task Acc04FinalSessionFailureDoesNotDispatchAProviderWrite(bool offline)
    {
        await EnableAttemptBoundary(); var(owner,_)=await Login(DemoStore.Ana); int n=0;
        factory.AfterAllow=async request=>
        {
            if(request.Action!=AttemptPolicy.Update || ++n!=2)return;
            if (offline) { await Sql("ALTER TABLE identity.sessions RENAME TO unavailable_sessions"); return; }
            await using var db=IdentityDb();
            await db.Sessions.Where(s=>s.UserId==DemoStore.Ana).ExecuteUpdateAsync(s=>s.SetProperty(v=>v.RevokedAt,DateTimeOffset.UtcNow));
        };
        using var rejected = await owner.PutAsJsonAsync(AttemptPath()+"/answer",new UpdateDraftRequest("no",1));
        Assert.That(rejected.StatusCode, Is.EqualTo(offline ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Unauthorized));
        Assert.That(await rejected.Content.ReadAsStringAsync(), Does.Contain(offline ? "DEPENDENCY_UNAVAILABLE" : "AUTHENTICATION_REQUIRED"));
        Assert.That(factory.Attempts.DraftWriteRequests, Is.Zero);
        Assert.That(factory.Attempts.Writes,Is.Zero);
    }
    [Test]
    public async Task Acc04ConcurrentSameVersionWritesHaveOneWinner()
    {
        await EnableAttemptBoundary(); var(owner,cookie)=await Login(DemoStore.Ana); var second=Client(cookie);
        var responses=await Task.WhenAll(owner.PutAsJsonAsync(AttemptPath()+"/answer",new UpdateDraftRequest("one",1)),
            second.PutAsJsonAsync(AttemptPath()+"/answer",new UpdateDraftRequest("two",1)));
        Assert.That(responses.Count(r=>r.StatusCode==HttpStatusCode.OK),Is.EqualTo(1));
        Assert.That(responses.Count(r=>r.StatusCode==HttpStatusCode.Conflict),Is.EqualTo(1));
        Assert.That(factory.Attempts.Writes,Is.EqualTo(1)); Assert.That(factory.Attempts.Receipts.Count,Is.EqualTo(1));
    }

    [Test]
    public async Task Acc04ValidSyntheticCookieDoesNotAuthenticateTheRealSessionApi()
    {
        await factory.DisposeAsync(); factory=new(connection,environment:"Development",kt1:true,attempts:true);
        var synthetic=Client(); synthetic.DefaultRequestHeaders.Add("X-Kt1-Demo","1");
        var login=await synthetic.PostAsync("/api/kt1/session/ana",null);
        Assert.That(login.StatusCode,Is.EqualTo(HttpStatusCode.OK));
        var cookie=login.Headers.GetValues("Set-Cookie").Single(x=>x.StartsWith("SecurityLab.CourseworkKt1=",StringComparison.Ordinal)).Split(';')[0];
        Assert.That((await Client(cookie).GetAsync(AttemptPath())).StatusCode,Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Acc04RealSessionUsesSharedMembershipAndAttContractForOwnerReadAndCasWrite()
    {
        await EnableAttemptBoundary(); var(owner,_)=await Login(DemoStore.Ana);
        Assert.That((await owner.GetAsync(AttemptPath())).StatusCode,Is.EqualTo(HttpStatusCode.OK));
        var update=await owner.PutAsJsonAsync(AttemptPath()+"/answer",new UpdateDraftRequest("stored by ATT contract double",1));
        Assert.That(update.StatusCode,Is.EqualTo(HttpStatusCode.OK),await update.Content.ReadAsStringAsync());
        var read=await owner.GetFromJsonAsync<AttemptView>(AttemptPath());
        Assert.That(read!.Answer,Is.EqualTo("stored by ATT contract double")); Assert.That(read.Version,Is.EqualTo(2));
        Assert.That((await owner.PutAsJsonAsync(AttemptPath()+"/answer",new UpdateDraftRequest("stale",1))).StatusCode,Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(factory.Attempts.Writes,Is.EqualTo(1)); Assert.That(factory.Attempts.Receipts.Count,Is.EqualTo(1));
        TestContext.Out.WriteLine("ACC04_CONTRACT_FLOW: real Identity login -> shared membership contract double -> ATT HTTP contract double -> snapshot-bound read -> CAS write -> stale 409.");
    }
    [TestCase(false),TestCase(true)]
    public async Task Acc04AnonymousAndForgedHeadersCannotReadOrWrite(bool forged)
    {
        await EnableAttemptBoundary(); var client=Client();
        if(forged)client.DefaultRequestHeaders.Add("X-Test-User",DemoStore.Ana.ToString());
        Assert.That((await client.GetAsync(AttemptPath())).StatusCode,Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That((await client.PutAsJsonAsync(AttemptPath()+"/answer",new UpdateDraftRequest("no",1))).StatusCode,Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(factory.Attempts.Writes,Is.Zero);
    }
    [TestCase(false),TestCase(true)]
    public async Task Acc04ForeignAndMissingStayIdenticalIncludingAttOutage(bool outage)
    {
        await EnableAttemptBoundary(); var(other,_)=await Login(DemoStore.Marko); factory.Attempts.Offline=outage;
        var foreign=await other.GetAsync(AttemptPath()); var missing=await other.GetAsync(AttemptPath(Guid.NewGuid()));
        Assert.That(foreign.StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await missing.Content.ReadAsStringAsync(),Is.EqualTo(await foreign.Content.ReadAsStringAsync()));
        Assert.That((await other.PutAsJsonAsync(AttemptPath()+"/answer",new UpdateDraftRequest("no",1))).StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(factory.Attempts.Writes,Is.Zero);
    }
    [Test]
    public async Task Acc04MissingMembershipProviderFailsClosedInsteadOfUsingDemoMembership()
    {
        await EnableAttemptBoundary(false); var(owner,_)=await Login(DemoStore.Ana);
        Assert.That((await owner.GetAsync(AttemptPath())).StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await owner.PutAsJsonAsync(AttemptPath()+"/answer",new UpdateDraftRequest("no",1))).StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(factory.Attempts.Writes,Is.Zero);
    }
    [TestCase(false),TestCase(true)]
    public async Task Acc04MembershipRevocationOrOutageTakesEffectWithoutRelogin(bool outage)
    {
        await EnableAttemptBoundary(); var(owner,cookie)=await Login(DemoStore.Ana);
        Assert.That((await owner.GetAsync(AttemptPath())).StatusCode,Is.EqualTo(HttpStatusCode.OK));
        var reads = factory.Attempts.Reads;
        factory.Members.Offline = outage;
        factory.Members.Left = !outage;
        var membership = await factory.Services.GetRequiredService<SharedMembershipAdapter>()
            .FindMembershipAsync(DemoStore.Ana, DemoStore.Course);
        Assert.That(membership.Status, Is.EqualTo(outage ? PortStatus.Unavailable : PortStatus.Ok));
        Assert.That(membership.Value?.IsActive, Is.EqualTo(outage ? (bool?)null : false));
        var replay=Client(cookie);
        Assert.That((await replay.GetAsync(AttemptPath())).StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await replay.PutAsJsonAsync(AttemptPath()+"/answer",new UpdateDraftRequest("no",1))).StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(factory.Attempts.Reads, Is.EqualTo(reads));
        Assert.That(factory.Attempts.DraftWriteRequests, Is.Zero);
    }
    [Test]
    public async Task Acc04CourseTeacherCanReviewOnlyAnAttemptAwaitingManualReview()
    {
        await EnableAttemptBoundary(); var(teacher,_)=await Login(DemoStore.Teacher);
        Assert.That((await teacher.GetAsync(AttemptPath(AttemptProviderDouble.ReviewAttempt)+"/review")).StatusCode,Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await teacher.GetAsync(AttemptPath()+"/review")).StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await teacher.GetAsync(AttemptPath(DemoStore.AnaAttempt)+"/review")).StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await teacher.GetAsync(AttemptPath(DemoStore.CompletedAttempt)+"/review")).StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await teacher.PutAsJsonAsync(AttemptPath()+"/answer",new UpdateDraftRequest("no",1))).StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(factory.Attempts.Reads,Is.EqualTo(1));
        Assert.That(factory.Attempts.Writes,Is.Zero);
    }

    [Test]
    public async Task DelegatedAssistantCannotReviewAndTeacherLosesAccessOnNextRequest()
    {
        await EnableAttemptBoundary();
        var path = AttemptPath(AttemptProviderDouble.ReviewAttempt) + "/review";
        factory.Members.DelegatedAssistant = true;
        var (assistant, _) = await Login(DemoStore.Marko);
        Assert.That((await assistant.GetAsync(path)).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(factory.Attempts.AnswerReadRequests, Is.Zero);
        var (teacher, cookie) = await Login(DemoStore.Teacher);
        Assert.That((await teacher.GetAsync(path)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await teacher.GetAsync(AttemptPath(AttemptProviderDouble.ReviewAttempt))).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        factory.Members.Left = true;
        Assert.That((await Client(cookie).GetAsync(path)).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(factory.Attempts.AnswerReadRequests, Is.EqualTo(1));
    }

    [Test]
    public async Task Acc04CourseReviewWithholdsAnswerWhenOwnerLeavesDuringRead()
    {
        await EnableAttemptBoundary();
        var (teacher, _) = await Login(DemoStore.Teacher);
        var path = AttemptPath(AttemptProviderDouble.ReviewAttempt) + "/review";

        // Only the owner's membership changes, after the ATT double prepares a valid answer.
        factory.Attempts.AfterAnswerRead = () => factory.Members.WithdrawnAccountId = DemoStore.Ana;

        using var response = await teacher.GetAsync(path);
        var body = await response.Content.ReadAsStringAsync();
        var correlation = response.Headers.GetValues("X-Correlation-ID").Single();
        var outcomes = factory.AttemptAudit.Collector.GetSnapshot()
            .Select(log => log.GetStructuredStateValue("Audit"))
            .OfType<string>()
            .Select(json => JsonSerializer.Deserialize<SecurityEvent>(json))
            .OfType<SecurityEvent>()
            .Where(entry => entry.CorrelationId == correlation)
            .Select(entry => (entry.Outcome, entry.Reason))
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(factory.Members.WithdrawnAccountId, Is.EqualTo(DemoStore.Ana));
            Assert.That(factory.Attempts.Reads, Is.EqualTo(1), "ATT must prepare the answer before the recheck.");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(body, Is.EqualTo("""{"code":"RESOURCE_UNAVAILABLE"}"""));
            Assert.That(outcomes, Is.EqualTo(new[] { ("DENY", "AUTHORIZATION_CHANGED") }));
            Assert.That(factory.Attempts.DraftWriteRequests, Is.Zero);
        });
    }

    [Test]
    public async Task CourseReviewRecordsItsOwnActionAndVersionWithoutTheAnswer()
    {
        await EnableAttemptBoundary();
        var (teacher, _) = await Login(DemoStore.Teacher);
        var attemptId = AttemptProviderDouble.ReviewAttempt;
        using var response = await teacher.GetAsync(AttemptPath(attemptId) + "/review");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var correlation = response.Headers.GetValues("X-Correlation-ID").Single();
        var records = factory.AttemptAudit.Collector.GetSnapshot()
            .Select(log => log.GetStructuredStateValue("Audit"))
            .OfType<string>()
            .Select(json => (Raw: json, Entry: JsonSerializer.Deserialize<SecurityEvent>(json)))
            .Where(log => log.Entry?.CorrelationId == correlation)
            .ToArray();
        Assert.That(records, Has.Length.EqualTo(1));
        var record = records.Single();
        Assert.That(record.Entry, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(record.Entry!.Action, Is.EqualTo("attempt.read.course"));
            Assert.That(record.Entry.PolicyVersion, Is.EqualTo(AttemptPolicy.PolicyVersion));
            Assert.That(record.Entry.TargetId, Is.EqualTo(attemptId));
            Assert.That(record.Entry.Outcome, Is.EqualTo("ALLOW"));
            Assert.That(record.Raw, Does.Not.Contain("answer awaiting manual review"));
        });
    }

    [Test]
    public async Task Acc04CourseReviewRejectsAnAnswerWhenAccessApprovedADifferentVersion()
    {
        await EnableAttemptBoundary();
        var (teacher, _) = await Login(DemoStore.Teacher);
        var reviewDecisions = 0;
        var reviewApprovals = 0;
        factory.BeforeDecision = request =>
        {
            // Keep the service's metadata reads consistent; only the contextual decision sees version 2.
            if (request.Action == AccessActions.AttemptReadCourse.Id && ++reviewDecisions == 2)
                factory.Attempts.ReviewMetadataVersion = 2;
        };
        factory.AfterAllow = request =>
        {
            if (request.Action == AccessActions.AttemptReadCourse.Id && ++reviewApprovals == 2)
                factory.Attempts.ReviewMetadataVersion = null;
            return Task.CompletedTask;
        };

        using var response = await teacher.GetAsync(AttemptPath(AttemptProviderDouble.ReviewAttempt) + "/review");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(reviewApprovals, Is.EqualTo(2), "Both the route and service decisions must reach Allow.");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(body, Is.EqualTo("""{"code":"RESOURCE_UNAVAILABLE"}"""));
            Assert.That(factory.Attempts.AnswerReadRequests, Is.Zero);
        });
    }

    [TestCase(false),TestCase(true)]
    public async Task Acc04SubmittedAndCompletedAnswersRemainImmutable(bool completed)
    {
        await EnableAttemptBoundary(); var(owner,_)=await Login(DemoStore.Ana);
        Assert.That((await owner.PutAsJsonAsync(AttemptPath(completed?DemoStore.CompletedAttempt:DemoStore.AnaAttempt)+"/answer",new UpdateDraftRequest("no",1))).StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(factory.Attempts.Writes,Is.Zero);
    }
    [Test]
    public async Task Acc04OwnerChangedAfterCentralDecisionNeverReceivesTheAnswer()
    {
        await EnableAttemptBoundary(); var(owner,_)=await Login(DemoStore.Ana);
        factory.AfterAllow=r=> { if(r.Action==AttemptPolicy.Read)factory.Attempts.ChangeOwner(DemoStore.Marko); return Task.CompletedTask; };
        Assert.That((await owner.GetAsync(AttemptPath())).StatusCode,Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(factory.Attempts.Reads,Is.Zero);
    }
    [Test]
    public async Task Acc04LogoutRejectsSameCookieAndInvalidInputNeverMutates()
    {
        await EnableAttemptBoundary(); var(owner,cookie)=await Login(DemoStore.Ana);
        Assert.That((await owner.PutAsJsonAsync(AttemptPath()+"/answer",new UpdateDraftRequest("",1))).StatusCode,Is.EqualTo(HttpStatusCode.BadRequest));
        owner.DefaultRequestHeaders.Remove("X-Coursework-Request");
        Assert.That((await owner.PutAsJsonAsync(AttemptPath()+"/answer",new UpdateDraftRequest("no",1))).StatusCode,Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That((await owner.PostAsync("/api/auth/logout",null)).StatusCode,Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That((await Client(cookie).GetAsync(AttemptPath())).StatusCode,Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(factory.Attempts.Writes,Is.Zero);
    }
}

// Explicit neighboring-provider test doubles. These are never registered by production composition.
internal sealed class MembershipProviderDouble : Platform.Access.Contracts.IMembershipReader
{
    public bool DelegatedAssistant { get; set; }
    public bool Left { get; set; } public bool Offline { get; set; }
    public Guid? WithdrawnAccountId { get; set; }
    public ValueTask<SharedMembership?> GetAsync(Guid account,Guid course,CancellationToken ct=default)
    {
        if (ct.IsCancellationRequested) return ValueTask.FromCanceled<SharedMembership?>(ct);
        if (Offline) return ValueTask.FromCanceled<SharedMembership?>(new CancellationToken(canceled: true));
        if(course!=DemoStore.Course || account==DemoStore.Admin || account==DemoStore.DelegateUser || account==DemoStore.ForeignTeacher)
            return ValueTask.FromResult<SharedMembership?>(null);
        if (account == DemoStore.Marko && DelegatedAssistant)
            return ValueTask.FromResult<SharedMembership?>(new(account,course,SharedRole.Assistant,MembershipStatus.Active,
                new HashSet<string> { AttemptPolicy.Review }));
        return ValueTask.FromResult<SharedMembership?>(new(account,course,account==DemoStore.Teacher?SharedRole.Teacher:SharedRole.Student,
            Left || account == WithdrawnAccountId ? MembershipStatus.Left : MembershipStatus.Active,
            new HashSet<string>()));
    }
}
internal sealed class AttemptProviderHandler(AttemptProviderDouble provider) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>provider.SendAsync(request,ct);
}
internal sealed class AttemptProviderDouble
{
    public const string TestToken="fictional-service-token-for-isolated-tests-only";
    public static readonly Guid ReviewAttempt = new("d4000000-0000-4000-8000-000000000004");
    public bool Offline { get; set; } public int Writes { get; private set; } public int Reads { get; private set; }
    public int? ReviewMetadataVersion { get; set; }
    public Action? AfterAnswerRead { get; set; }
    public int AnswerReadRequests { get; private set; }
    public int DraftWriteRequests { get; private set; }
    public List<Guid> Receipts { get; }=[];
    private readonly object gate=new();
    private readonly Dictionary<Guid,(AttemptSnapshot Snapshot,string Answer)> data=new()
    {
        [DemoStore.DraftAttempt]=(new(DemoStore.DraftAttempt,DemoStore.Ana,DemoStore.Course,AttemptState.InProgress,1),"private draft"),
        [DemoStore.AnaAttempt]=(new(DemoStore.AnaAttempt,DemoStore.Ana,DemoStore.Course,AttemptState.Submitted,1),"submitted answer"),
        [DemoStore.CompletedAttempt]=(new(DemoStore.CompletedAttempt,DemoStore.Ana,DemoStore.Course,AttemptState.Completed,1),"completed answer"),
        [ReviewAttempt]=(new(ReviewAttempt,DemoStore.Ana,DemoStore.Course,AttemptState.AwaitingManualReview,1),"answer awaiting manual review")
    };
    public void ChangeOwner(Guid owner) { lock(gate) { var d=data[DemoStore.DraftAttempt]; data[DemoStore.DraftAttempt]=(d.Snapshot with{OwnerId=owner,Version=d.Snapshot.Version+1},d.Answer); } }
    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        if(Offline)return new(HttpStatusCode.ServiceUnavailable);
        Assert.That(request.Headers.Contains("Cookie"),Is.False);
        Assert.That(request.Headers.Authorization?.Parameter,Is.EqualTo(TestToken));
        Assert.That(request.Headers.GetValues(HttpAttemptStore.ContractHeader).Single(),Is.EqualTo(HttpAttemptStore.Contract));
        var parts=request.RequestUri!.AbsolutePath.Trim('/').Split('/');
        if(parts.Length!=4 || parts[0]!="v1" || parts[1]!="attempts" || !Guid.TryParse(parts[2],out var id))return new(HttpStatusCode.NotFound);
        var read=parts[3]=="authorized-read"?await request.Content!.ReadFromJsonAsync<AuthorizedAnswerRead>(ct):null;
        var write=parts[3]=="authorized-draft"?await request.Content!.ReadFromJsonAsync<AuthorizedDraftWrite>(ct):null;
        object value;
        lock(gate)
        {
            if(parts[3]=="authorized-read")AnswerReadRequests++;
            if(parts[3]=="authorized-draft")DraftWriteRequests++;
            if(!data.TryGetValue(id,out var d))return new(HttpStatusCode.NotFound);
            if(parts[3]=="metadata")
                value = id == ReviewAttempt && ReviewMetadataVersion is { } version
                    ? d.Snapshot with { Version = version }
                    : d.Snapshot;
            else if(read is not null && read.Snapshot==d.Snapshot){Reads++;value=new AttemptView(id,d.Answer,d.Snapshot.Version);}
            else if(write is not null && write.Snapshot==d.Snapshot && write.ExpectedVersion==d.Snapshot.Version &&
                write.ActorId==d.Snapshot.OwnerId && d.Snapshot.State==AttemptState.InProgress)
            {
                var after=d.Snapshot with{Version=d.Snapshot.Version+1}; data[id]=(after,write.Answer); Writes++;
                var receipt=Guid.NewGuid(); Receipts.Add(receipt); value=new DraftWriteReceipt(new(id,write.Answer,after.Version),receipt);
            }
            else return new(write is not null?HttpStatusCode.Conflict:HttpStatusCode.NotFound);
        }
        if (value is AttemptView) AfterAnswerRead?.Invoke();
        var response=new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(value)};
        response.Headers.Add(HttpAttemptStore.ContractHeader,HttpAttemptStore.Contract); return response;
    }
}
