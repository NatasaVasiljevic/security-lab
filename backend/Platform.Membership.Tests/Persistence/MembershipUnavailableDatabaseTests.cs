using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure.Persistence;
using Platform.Membership.Tests.Testing;

namespace Platform.Membership.Tests.Persistence;

// #323: nedostupna baza je rezultat (Unavailable), a ne izuzetak koji izlazi iz našeg koda.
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
    public void Reading_from_an_unreachable_database_is_not_reported_as_not_enrolled()
    {
        // Ugovor IMembershipReader (Tim 3): null znači "nije upisan". Zato greška baze ostaje
        // greška biblioteke (Npgsql/EF) koju Access i ostali potrošači hvataju na svojoj granici.
        var store = UnreachableMembershipDatabase.Store();

        var error = Assert.CatchAsync(async () => await store.FindActiveAsync(Guid.NewGuid(), Guid.NewGuid()));

        Assert.That(IsDatabaseError(error), Is.True, error?.GetType().Name);
    }

    [Test]
    public void Database_failures_wrapped_by_ef_are_recognized_but_programming_errors_are_not()
    {
        var dropped = new NpgsqlException("connection dropped");

        Assert.That(EfMembershipStore.IsDatabaseFailure(dropped), Is.True);
        Assert.That(EfMembershipStore.IsDatabaseFailure(new DbUpdateException("save", dropped)), Is.True);
        // Npgsql strategija izvršavanja: prolazna greška tokom SaveChanges dolazi umotana dva puta.
        Assert.That(EfMembershipStore.IsDatabaseFailure(
            new InvalidOperationException("transient", new DbUpdateException("save", dropped))), Is.True);
        Assert.That(EfMembershipStore.IsDatabaseFailure(new InvalidOperationException("transient", dropped)), Is.True);
        // Programska greška nije pad baze i ne sme da postane 503 (isto pravilo kao u Identity modulu).
        Assert.That(EfMembershipStore.IsDatabaseFailure(new InvalidOperationException("bug")), Is.False);
        Assert.That(EfMembershipStore.IsDatabaseFailure(new OperationCanceledException()), Is.False);
    }

    private static CourseMember NewStudent() =>
        CourseMember.Enroll(Guid.NewGuid(), Guid.NewGuid(), MemberRole.Student, Guid.NewGuid(), DateTimeOffset.UtcNow).Value!;

    // EF ponekad umotava grešku Npgsql-a u InvalidOperationException ("transient failure").
    private static bool IsDatabaseError(Exception? error) =>
        error is DbException || error?.InnerException is DbException;
}
