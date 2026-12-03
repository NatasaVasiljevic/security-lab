
using Microsoft.Extensions.Logging;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure.Courses;
using Platform.Membership.Tests.Testing;

namespace Platform.Membership.Tests.Delegations;

// ACC-07-4: pravila dodele delegacije.
[TestFixture]
public sealed class GrantDelegationServiceTests
{
    private static readonly Guid Course = DevelopmentCourses.SecurityLab;

    private static readonly Guid Teacher =
        Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly Guid Assistant =
        Guid.Parse("66666666-6666-6666-6666-666666666666");

    private static readonly Guid Student =
        Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly DateTimeOffset Now =
        new(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);

    private InMemoryMembershipStore members = null!;
    private InMemoryDelegationStore delegations = null!;
    private FakeAccountStatusReader accounts = null!;

    [SetUp]
    public void Seed()
    {
        members = new InMemoryMembershipStore();

        members.Seed(Course, Teacher, MemberRole.Teacher);
        members.Seed(Course, Assistant, MemberRole.Assistant);
        members.Seed(Course, Student, MemberRole.Student);

        delegations = new InMemoryDelegationStore();

        accounts = new FakeAccountStatusReader()
            .With(Assistant, AccountState.Active)
            .With(Student, AccountState.Active);
    }

    [Test]
    public async Task Teacher_grants_a_delegable_action_to_an_assistant()
    {
        var result = await Grant(
            Assistant, "audit.events.read", Now.AddDays(7));

        Assert.That(result.Outcome,
            Is.EqualTo(DelegationOutcome.Granted));

        var delegation = delegations.All.Single();

        Assert.That(delegation.GranteeId, Is.EqualTo(Assistant));
        Assert.That(delegation.Action, Is.EqualTo("audit.events.read"));
        Assert.That(delegation.GrantedBy, Is.EqualTo(Teacher));
        Assert.That(delegation.GrantedAt, Is.EqualTo(Now));
        Assert.That(delegation.ExpiresAt, Is.EqualTo(Now.AddDays(7)));
    }

    [Test]
    public async Task Grant_is_audited_with_the_server_side_actor_and_correlation_id()
    {
        await Grant(Assistant, "audit.events.read", Now.AddDays(1));

        var audit = delegations.Audits.Single();

        Assert.That(audit.EventType,
            Is.EqualTo(AuditEventTypes.CourseDelegationGranted));

        Assert.That(audit.Context.Actor,
            Is.EqualTo(AuditActor.ForUser(Teacher)));

        Assert.That(audit.Context.CorrelationId, Is.EqualTo("corr"));
    }

    [Test]
    public async Task Without_an_audit_record_nothing_is_granted()
    {
        delegations.SimulateAuditFailure = true;

        var result = await Grant(
            Assistant, "audit.events.read", Now.AddDays(1));

        Assert.That(result.Outcome,
            Is.EqualTo(DelegationOutcome.Unavailable));

        Assert.That(delegations.All, Is.Empty);
    }

    [TestCase("course.member.enroll")]
    [TestCase("course.member.delegation.grant")]
    // Review #441, tačka 3: LAB i ACC-04 rute još ne prihvataju ove delegacije.
    [TestCase("lab.read")]
    [TestCase("attempt.read.course")]
    [TestCase("attempt.review")]
    [TestCase("")]
    [TestCase(null)]
    public async Task Action_that_cannot_be_delegated_is_rejected(
        string? action)
    {
        var result = await Grant(
            Assistant, action, Now.AddDays(1));

        Assert.That(result.Outcome,
            Is.EqualTo(DelegationOutcome.InvalidInput));

        Assert.That(delegations.All, Is.Empty);
    }

    [Test]
    public async Task Expiry_in_the_past_or_too_far_is_rejected()
    {
        var past = await Grant(
            Assistant, "audit.events.read", Now.AddMinutes(-1));

        var now = await Grant(
            Assistant, "audit.events.read", Now);

        var tooLate =
            Now + DelegationActions.MaxDuration
            + TimeSpan.FromSeconds(1);

        var tooFar = await Grant(
            Assistant, "audit.events.read", tooLate);

        var missing = await Grant(
            Assistant, "audit.events.read", null);

        Assert.That(past.Outcome,
            Is.EqualTo(DelegationOutcome.InvalidInput));

        Assert.That(now.Outcome,
            Is.EqualTo(DelegationOutcome.InvalidInput));

        Assert.That(tooFar.Outcome,
            Is.EqualTo(DelegationOutcome.InvalidInput));

        Assert.That(missing.Outcome,
            Is.EqualTo(DelegationOutcome.InvalidInput));
    }

    [Test]
    public async Task Teacher_cannot_delegate_to_self()
    {
        var result = await Grant(
            Teacher, "audit.events.read", Now.AddDays(1));

        Assert.That(result.Outcome,
            Is.EqualTo(DelegationOutcome.InvalidInput));
    }

    [Test]
    public async Task Student_or_outsider_cannot_receive_a_delegation()
    {
        var student = await Grant(
            Student, "audit.events.read", Now.AddDays(1));

        var outsider = await Grant(
            Guid.NewGuid(), "audit.events.read", Now.AddDays(1));

        Assert.That(student.Outcome,
            Is.EqualTo(DelegationOutcome.GranteeNotEligible));

        Assert.That(outsider.Outcome,
            Is.EqualTo(DelegationOutcome.GranteeNotEligible));
    }

    [Test]
    public async Task Blocked_assistant_cannot_receive_a_delegation()
    {
        accounts.With(Assistant, AccountState.Blocked);

        var result = await Grant(
            Assistant, "audit.events.read", Now.AddDays(1));

        Assert.That(result.Outcome,
            Is.EqualTo(DelegationOutcome.GranteeNotEligible));
    }

    [Test]
    public async Task Archived_or_unknown_course_is_rejected()
    {
        members.Seed(
            DevelopmentCourses.ArchivedCourse,
            Assistant,
            MemberRole.Assistant);

        var archived = await Grant(
            Assistant,
            "audit.events.read",
            Now.AddDays(1),
            DevelopmentCourses.ArchivedCourse);

        var unknown = await Grant(
            Assistant,
            "audit.events.read",
            Now.AddDays(1),
            Guid.NewGuid());

        Assert.That(archived.Outcome,
            Is.EqualTo(DelegationOutcome.CourseArchived));

        Assert.That(unknown.Outcome,
            Is.EqualTo(DelegationOutcome.CourseNotFound));
    }

    [Test]
    public async Task Without_policy_everyone_is_denied_and_nothing_is_stored()
    {
        var service = new GrantDelegationService(
            TestAccess.WithEnrollPolicy(null),
            new DevelopmentCourseReader(),
            accounts,
            members,
            delegations,
            new FixedTimeProvider(Now));

        var result = await service.GrantAsync(
            TestAccess.Subject(Teacher),
            Course,
            Assistant,
            "audit.events.read",
            Now.AddDays(1),
            "corr");

        Assert.That(result.Outcome,
            Is.EqualTo(DelegationOutcome.Forbidden));

        Assert.That(delegations.All, Is.Empty);
    }

    [Test]
    public async Task Unauthenticated_caller_is_rejected()
    {
        var result = await Service().GrantAsync(
            null,
            Course,
            Assistant,
            "audit.events.read",
            Now.AddDays(1),
            "corr");

        Assert.That(result.Outcome,
            Is.EqualTo(DelegationOutcome.Unauthenticated));
    }

    // #323: nedostupan izvor (kurs, članstvo, nalog ili skladište delegacija) je Unavailable (503),
    // a ne CourseNotFound ili GranteeNotEligible, i ne izlazi kao izuzetak. Log nema ID-jeve naloga.
    [Test]
    public async Task Unavailable_course_source_is_not_reported_as_missing_course()
    {
        var log = new RecordingLogger<GrantDelegationService>();

        var result = await Service(log, new UnavailableSourceCourseReader()).GrantAsync(
            TestAccess.Subject(Teacher), Course, Assistant, "audit.events.read", Now.AddDays(1), "corr");

        Assert.That(result.Outcome, Is.EqualTo(DelegationOutcome.Unavailable));
        Assert.That(delegations.All, Is.Empty);
        Assert.That(log.Entries.Single().Message, Does.Contain("course"));
        Assert.That(log.Entries.Single().Message, Does.Contain("corr"));
    }

    [Test]
    public async Task Unavailable_membership_source_is_not_reported_as_ineligible_grantee()
    {
        members.SimulateUnavailable = true;

        var result = await Grant(Assistant, "audit.events.read", Now.AddDays(1));

        Assert.That(result.Outcome, Is.EqualTo(DelegationOutcome.Unavailable));
        Assert.That(delegations.All, Is.Empty);
    }

    [Test]
    public async Task Unavailable_account_source_is_not_reported_as_ineligible_grantee()
    {
        var log = new RecordingLogger<GrantDelegationService>();
        accounts.SimulateUnavailable = true;

        var result = await Service(log).GrantAsync(
            TestAccess.Subject(Teacher), Course, Assistant, "audit.events.read", Now.AddDays(1), "corr");

        Assert.That(result.Outcome, Is.EqualTo(DelegationOutcome.Unavailable));
        Assert.That(delegations.All, Is.Empty);
        Assert.That(log.Entries.Single().Level, Is.EqualTo(LogLevel.Warning));
        Assert.That(log.Entries.Single().Message, Does.Contain("account"));
        Assert.That(log.Entries.Single().Message, Does.Not.Contain(Assistant.ToString()));
    }

    // Greška baze koja nije nedostupnost (npr. 42703) je 500 i greška u log-u, a ne 503 (kao ACC-02).
    [Test]
    public async Task Membership_database_defect_is_reported_as_failed_not_unavailable()
    {
        var log = new RecordingLogger<GrantDelegationService>();
        members.SimulateFailure = true;

        var result = await Service(log).GrantAsync(
            TestAccess.Subject(Teacher), Course, Assistant, "audit.events.read", Now.AddDays(1), "corr");

        Assert.That(result.Outcome, Is.EqualTo(DelegationOutcome.Failed));
        Assert.That(log.Entries.Single().Level, Is.EqualTo(LogLevel.Error));
    }

    [Test]
    public async Task Unavailable_delegation_store_is_reported_as_unavailable_and_logged()
    {
        var log = new RecordingLogger<GrantDelegationService>();
        delegations.SimulateUnavailable = true;

        var result = await Service(log).GrantAsync(
            TestAccess.Subject(Teacher), Course, Assistant, "audit.events.read", Now.AddDays(1), "corr");

        Assert.That(result.Outcome, Is.EqualTo(DelegationOutcome.Unavailable));
        Assert.That(result.Delegation, Is.Null);
        Assert.That(log.Entries.Single().Message, Does.Contain(nameof(AddDelegationResult.Unavailable)));
        Assert.That(log.Entries.Single().Message, Does.Contain("corr"));
    }

    // Ista radnja istom asistentu ne sme biti aktivna dvaput: opoziv jedne inače ne bi ukinuo pristup.
    [Test]
    public async Task Same_action_cannot_be_active_twice_for_the_same_assistant()
    {
        var log = new RecordingLogger<GrantDelegationService>();
        var first = await Grant(Assistant, "audit.events.read", Now.AddDays(1));

        var second = await Service(log).GrantAsync(
            TestAccess.Subject(Teacher), Course, Assistant, "audit.events.read", Now.AddDays(2), "corr");

        Assert.That(first.Outcome, Is.EqualTo(DelegationOutcome.Granted));
        Assert.That(second.Outcome, Is.EqualTo(DelegationOutcome.AlreadyActive));
        Assert.That(second.Delegation, Is.Null);
        Assert.That(delegations.All, Has.Count.EqualTo(1));
        Assert.That(delegations.Audits, Has.Count.EqualTo(1));
        // Poslovni ishod (409), ne tehnički problem: nema upozorenja u log-u.
        Assert.That(log.Entries, Is.Empty);
    }

    // Sada postoji samo jedna radnja za delegaciju, pa se "druga radnja" proverava u
    // DelegationPostgresTests (skladište); ovde: drugi asistent i opozvana delegacija.
    [Test]
    public async Task Other_assistant_or_revoked_delegation_does_not_block_a_new_grant()
    {
        var otherAssistant = Guid.NewGuid();
        members.Seed(Course, otherAssistant, MemberRole.Assistant);
        accounts.With(otherAssistant, AccountState.Active);

        var first = await Grant(Assistant, "audit.events.read", Now.AddDays(1));
        var otherGrantee = await Grant(otherAssistant, "audit.events.read", Now.AddDays(1));
        await delegations.RevokeAsync(
            Course, first.Delegation!.Id, Teacher, Now, new AuditContext(AuditActor.ForUser(Teacher), "corr"));

        var again = await Grant(Assistant, "audit.events.read", Now.AddDays(1));

        Assert.That(otherGrantee.Outcome, Is.EqualTo(DelegationOutcome.Granted));
        Assert.That(again.Outcome, Is.EqualTo(DelegationOutcome.Granted));
        Assert.That(delegations.All, Has.Count.EqualTo(3));
    }

    [Test]
    public async Task Delegation_store_defect_is_reported_as_failed()
    {
        delegations.SimulateFailure = true;

        var result = await Grant(Assistant, "audit.events.read", Now.AddDays(1));

        Assert.That(result.Outcome, Is.EqualTo(DelegationOutcome.Failed));
    }

    private ValueTask<DelegationResult> Grant(
        Guid grantee,
        string? action,
        DateTimeOffset? expiresAt,
        Guid? course = null) =>
        Service().GrantAsync(
            TestAccess.Subject(Teacher),
            course ?? Course,
            grantee,
            action,
            expiresAt,
            "corr");

    private GrantDelegationService Service(
        ILogger<GrantDelegationService>? log = null,
        ICourseReader? courses = null) =>
        new(
            DelegationTestAccess.AllowAll(DelegationActions.Grant),
            courses ?? new DevelopmentCourseReader(),
            accounts,
            members,
            delegations,
            new FixedTimeProvider(Now),
            log);
}
