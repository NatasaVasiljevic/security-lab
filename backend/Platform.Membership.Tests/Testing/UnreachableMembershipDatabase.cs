using Microsoft.EntityFrameworkCore;
using Platform.Audit.Composition;
using Platform.Api.Modules.Team21.Integration;
using Platform.Membership.Infrastructure.Persistence;

namespace Platform.Membership.Tests.Testing;

/// <summary>
/// Pravi EfMembershipStore nad bazom koja ne odgovara (port 1 na lokalnoj mašini odmah odbija vezu).
/// Grešku daje Npgsql, a ne test: tako se proverava stvarno ponašanje adaptera, bez Docker-a
/// (isti pristup kao AuditStoreFailureTests Tima 12).
/// </summary>
internal static class UnreachableMembershipDatabase
{
    public const string ConnectionString =
        "Host=127.0.0.1;Port=1;Database=unreachable;Username=test;Password=synthetic;Timeout=1;Pooling=false";

    public static EfMembershipStore Store() =>
        new(new ContextFactory(), new PostgresTransactionalAuditWriter(TimeProvider.System), new Team21CourseEnrollmentLock());

    /// <summary>Bez lock-a kursa: upis mora da se odbije sa upozorenjem u log-u, pre pristupa bazi.</summary>
    public static EfMembershipStore StoreWithoutCourseLock(
        Microsoft.Extensions.Logging.ILogger<EfMembershipStore> logger) =>
        new(new ContextFactory(), new PostgresTransactionalAuditWriter(TimeProvider.System), courseLock: null, logger);

    /// <summary>ACC-07: pravi EfDelegationStore nad istom bazom koja ne odgovara.</summary>
    public static EfDelegationStore DelegationStore() =>
        new(new ContextFactory(), new PostgresTransactionalAuditWriter(TimeProvider.System));

    /// <summary>Kao kad ConnectionStrings:Membership nije podešen: kontekst bez connection string-a.</summary>
    public static EfDelegationStore DelegationStoreWithoutConnectionString() =>
        new(new NoConnectionStringFactory(), new PostgresTransactionalAuditWriter(TimeProvider.System));

    private sealed class NoConnectionStringFactory : IDbContextFactory<MembershipDbContext>
    {
        public MembershipDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<MembershipDbContext>()
                .UseNpgsql((string?)null)
                .Options);
    }

    private sealed class ContextFactory : IDbContextFactory<MembershipDbContext>
    {
        public MembershipDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<MembershipDbContext>()
                .UseNpgsql(ConnectionString)
                .Options);
    }
}
