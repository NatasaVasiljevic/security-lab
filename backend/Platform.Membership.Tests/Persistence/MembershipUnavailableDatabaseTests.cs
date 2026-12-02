using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure.Persistence;
using Platform.Membership.Tests.Testing;

namespace Platform.Membership.Tests.Persistence;

// #323: nedostupna baza je rezultat (Unavailable), a ne izuzetak koji izlazi iz našeg koda,
// ni pri upisu ni pri čitanju.
// Ne treba Docker: veza ka 127.0.0.1:1 se odmah odbija.
[TestFixture]
public sealed class MembershipUnavailableDatabaseTests
{
    private static readonly AuditContext Audit =
        new(AuditActor.ForUser(Guid.Parse("44444444-4444-4444-4444-444444444444")), "acc02-unavailable-test");

    [Test]
    public async Task Enrollment_into_an_unreachable_database_returns_unavailable()
    {
        var store = UnreachableMembershipDatabase.Store();

        var result = await store.AddAsync(NewStudent(), Audit);

        Assert.That(result, Is.EqualTo(AddMemberResult.Unavailable));
    }

    [Test]
    public async Task Missing_member_or_audit_context_returns_unavailable_before_database_access()
    {
        var store = UnreachableMembershipDatabase.Store();

        Assert.That(await store.AddAsync(null, Audit), Is.EqualTo(AddMemberResult.Unavailable));
        Assert.That(await store.AddAsync(NewStudent(), null), Is.EqualTo(AddMemberResult.Unavailable));
    }

    [Test]
    public async Task Reading_from_an_unreachable_database_is_not_reported_as_not_enrolled()
    {
        // Pad baze je Unavailable, a ne NotFound ("nije upisan"), i ne izlazi kao izuzetak (#323).
        var store = UnreachableMembershipDatabase.Store();

        var result = await store.FindActiveAsync(Guid.NewGuid(), Guid.NewGuid());

        Assert.That(result.Status, Is.EqualTo(ReadStatus.Unavailable));
        Assert.That(result.Value, Is.Null);
    }

    [Test]
    public void Database_failures_wrapped_by_ef_are_recognized_but_programming_errors_are_not()
    {
        var dropped = new NpgsqlException("connection dropped");

        Assert.That(DatabaseFailures.IsDatabaseFailure(dropped), Is.True);
        Assert.That(DatabaseFailures.IsDatabaseFailure(new DbUpdateException("save", dropped)), Is.True);
        // Npgsql strategija izvršavanja: prolazna greška tokom SaveChanges dolazi umotana dva puta.
        Assert.That(DatabaseFailures.IsDatabaseFailure(
            new InvalidOperationException("transient", new DbUpdateException("save", dropped))), Is.True);
        Assert.That(DatabaseFailures.IsDatabaseFailure(new InvalidOperationException("transient", dropped)), Is.True);
        // Programska greška nije pad baze i ne sme da postane 503 (isto pravilo kao u Identity modulu).
        Assert.That(DatabaseFailures.IsDatabaseFailure(new InvalidOperationException("bug")), Is.False);
        Assert.That(DatabaseFailures.IsDatabaseFailure(new OperationCanceledException()), Is.False);
    }

    private static CourseMember NewStudent() =>
        CourseMember.Enroll(Guid.NewGuid(), Guid.NewGuid(), MemberRole.Student, Guid.NewGuid(), DateTimeOffset.UtcNow).Value!;
}