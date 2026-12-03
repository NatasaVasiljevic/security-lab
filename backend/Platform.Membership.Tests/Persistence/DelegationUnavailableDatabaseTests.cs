using Microsoft.Extensions.Logging;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure.AccessControl;
using Platform.Membership.Tests.Testing;

namespace Platform.Membership.Tests.Persistence;

// ACC-07 (#323): nedostupna baza delegacija je rezultat (Unavailable), a ne izuzetak koji izlazi
// iz našeg koda, ni pri upisu ni pri čitanju. Isti pristup kao MembershipUnavailableDatabaseTests:
// pravi EfDelegationStore, veza ka 127.0.0.1:1 se odmah odbija, Docker ne treba.
[TestFixture]
public sealed class DelegationUnavailableDatabaseTests
{
    private static readonly Guid Course = Guid.NewGuid();
    private static readonly Guid Teacher = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Assistant = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly AuditContext Audit = new(AuditActor.ForUser(Teacher), "acc07-unavailable-test");

    [Test]
    public async Task Reads_from_an_unreachable_database_return_unavailable()
    {
        var store = UnreachableMembershipDatabase.DelegationStore();
        var now = DateTimeOffset.UtcNow;

        var found = await store.FindAsync(Course, Guid.NewGuid());
        var list = await store.ListForCourseAsync(Course);
        var active = await store.ActiveActionsAsync(Course, Assistant, now);
        var expired = await store.ExpiredWithoutRecordAsync(now, 10);

        // Pad baze nije "ne postoji" ni "nema delegacija".
        Assert.That(found.Status, Is.EqualTo(ReadStatus.Unavailable));
        Assert.That(list.Status, Is.EqualTo(ReadStatus.Unavailable));
        Assert.That(active.Status, Is.EqualTo(ReadStatus.Unavailable));
        Assert.That(active.Value, Is.Null);
        Assert.That(expired.Status, Is.EqualTo(ReadStatus.Unavailable));
    }

    [Test]
    public async Task Changes_in_an_unreachable_database_return_unavailable()
    {
        var store = UnreachableMembershipDatabase.DelegationStore();
        var now = DateTimeOffset.UtcNow;

        var added = await store.AddAsync(NewDelegation(now), Audit);
        var revoked = await store.RevokeAsync(Course, Guid.NewGuid(), Teacher, now, Audit);
        var expiry = await store.RecordExpiryAsync(Guid.NewGuid(), now, Audit);

        Assert.That(added, Is.EqualTo(AddDelegationResult.Unavailable));
        Assert.That(revoked, Is.EqualTo(RevokeDelegationResult.Unavailable));
        Assert.That(expiry, Is.EqualTo(RecordExpiryResult.Unavailable));
    }

    // Review #441 (Tim 3): bez ConnectionStrings:Membership svaka operacija je Unavailable (503),
    // bez izuzetka iz Npgsql-a, isto kao EfMembershipStore.
    [Test]
    public async Task Without_a_connection_string_every_operation_is_unavailable_without_exception()
    {
        var store = UnreachableMembershipDatabase.DelegationStoreWithoutConnectionString();
        var now = DateTimeOffset.UtcNow;

        Assert.That((await store.FindAsync(Course, Guid.NewGuid())).Status, Is.EqualTo(ReadStatus.Unavailable));
        Assert.That((await store.ListForCourseAsync(Course)).Status, Is.EqualTo(ReadStatus.Unavailable));
        Assert.That((await store.ActiveActionsAsync(Course, Assistant, now)).Status, Is.EqualTo(ReadStatus.Unavailable));
        Assert.That((await store.ExpiredWithoutRecordAsync(now, 10)).Status, Is.EqualTo(ReadStatus.Unavailable));
        Assert.That(await store.AddAsync(NewDelegation(now), Audit), Is.EqualTo(AddDelegationResult.Unavailable));
        Assert.That(await store.RevokeAsync(Course, Guid.NewGuid(), Teacher, now, Audit),
            Is.EqualTo(RevokeDelegationResult.Unavailable));
        Assert.That(await store.RecordExpiryAsync(Guid.NewGuid(), now, Audit),
            Is.EqualTo(RecordExpiryResult.Unavailable));
    }

    [Test]
    public async Task Missing_delegation_or_audit_context_returns_unavailable_before_database_access()
    {
        var store = UnreachableMembershipDatabase.DelegationStore();
        var now = DateTimeOffset.UtcNow;

        Assert.That(await store.AddAsync(null, Audit), Is.EqualTo(AddDelegationResult.Unavailable));
        Assert.That(await store.AddAsync(NewDelegation(now), null), Is.EqualTo(AddDelegationResult.Unavailable));
        Assert.That(await store.RevokeAsync(Course, Guid.NewGuid(), Teacher, now, null),
            Is.EqualTo(RevokeDelegationResult.Unavailable));
        Assert.That(await store.RecordExpiryAsync(Guid.NewGuid(), now, null),
            Is.EqualTo(RecordExpiryResult.Unavailable));
    }

    [Test]
    public async Task Assistant_keeps_the_role_but_gets_no_delegated_actions_while_delegations_are_unavailable()
    {
        // Članstvo se čita, a delegacije ne: uloga ostaje, delegirane radnje se ne daju (fail-closed),
        // a upozorenje u log-u razlikuje pad baze od "nema delegacija".
        var members = new InMemoryMembershipStore();
        members.Seed(Course, Assistant, MemberRole.Assistant);
        var log = new RecordingLogger<StoreMembershipReader>();
        var reader = new StoreMembershipReader(
            members, UnreachableMembershipDatabase.DelegationStore(), TimeProvider.System, log);

        var membership = await reader.GetAsync(Assistant, Course);

        Assert.That(membership, Is.Not.Null);
        Assert.That(membership!.DelegatedActions, Is.Empty);
        Assert.That(log.Entries, Has.Count.EqualTo(1));
        Assert.That(log.Entries[0].Level, Is.EqualTo(LogLevel.Warning));
        Assert.That(log.Entries[0].Message, Does.Not.Contain(Assistant.ToString()));
    }

    private static CourseDelegation NewDelegation(DateTimeOffset now) =>
        TestDelegations.Grant(Course, Assistant, "lab.read", Teacher, now, now.AddDays(1));
}
