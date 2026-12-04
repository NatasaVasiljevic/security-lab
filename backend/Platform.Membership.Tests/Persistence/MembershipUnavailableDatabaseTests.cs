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

    // Bez ICourseEnrollmentLock upis se odbija (bezbedno), ali sa jasnim razlogom u log-u.
    // Pad baze se u skladištu ne beleži, pa upozorenje dokazuje da je odbijeno zbog lock-a, pre baze.
    [Test]
    public async Task Enrollment_without_course_lock_is_refused_with_a_clear_warning()
    {
        var log = new RecordingLogger<EfMembershipStore>();
        var store = UnreachableMembershipDatabase.StoreWithoutCourseLock(log);

        var result = await store.AddAsync(NewStudent(), Audit);

        Assert.That(result, Is.EqualTo(AddMemberResult.Unavailable));
        Assert.That(log.Entries, Has.Count.EqualTo(1));
        Assert.That(log.Entries[0].Level, Is.EqualTo(Microsoft.Extensions.Logging.LogLevel.Warning));
        Assert.That(log.Entries[0].Message, Does.Contain("ICourseEnrollmentLock"));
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
    public void Database_errors_are_split_into_unavailable_and_failed_like_acc01()
    {
        var dropped = new NpgsqlException("connection dropped", new IOException("connection reset"));
        var missingColumn = Postgres(PostgresErrorCodes.UndefinedColumn);

        // Nedostupnost -> Unavailable (503), ista klasifikacija kao ACC-01.
        Assert.That(DatabaseFailures.IsUnavailable(dropped), Is.True);
        Assert.That(DatabaseFailures.IsUnavailable(new TimeoutException()), Is.True);
        foreach (var sqlState in new[]
        {
            PostgresErrorCodes.CannotConnectNow, PostgresErrorCodes.InsufficientPrivilege,
            PostgresErrorCodes.InvalidCatalogName, PostgresErrorCodes.InvalidSchemaName,
            PostgresErrorCodes.TransactionResolutionUnknown, PostgresErrorCodes.StatementCompletionUnknown
        })
        {
            Assert.That(DatabaseFailures.IsUnavailable(Postgres(sqlState)), Is.True, sqlState);
        }
        Assert.That(DatabaseFailures.IsUnavailable(new DbUpdateException("save", dropped)), Is.True);
        // Npgsql strategija izvršavanja: prolazna greška tokom SaveChanges dolazi umotana dva puta.
        Assert.That(DatabaseFailures.IsUnavailable(
            new InvalidOperationException("transient", new DbUpdateException("save", dropped))), Is.True);

        // Programski defekt (primedba Tima 21 na PR #408): greška baze, ali ne nedostupnost -> Failed (500).
        Assert.That(DatabaseFailures.IsDatabaseError(missingColumn), Is.True);
        Assert.That(DatabaseFailures.IsUnavailable(missingColumn), Is.False);
        Assert.That(DatabaseFailures.IsDatabaseError(new DbUpdateException("save", missingColumn)), Is.True);
        Assert.That(DatabaseFailures.IsUnavailable(new DbUpdateException("save", missingColumn)), Is.False);

        // Greška u našem kodu i otkazivanje nisu greške baze: adapter ih ne hvata.
        Assert.That(DatabaseFailures.IsDatabaseError(new InvalidOperationException("bug")), Is.False);
        Assert.That(DatabaseFailures.IsDatabaseError(new OperationCanceledException()), Is.False);
    }

    private static PostgresException Postgres(string sqlState) =>
        new("test", "ERROR", "ERROR", sqlState);

    private static CourseMember NewStudent() =>
        CourseMember.Enroll(Guid.NewGuid(), Guid.NewGuid(), MemberRole.Student, Guid.NewGuid(), DateTimeOffset.UtcNow).Value!;
}