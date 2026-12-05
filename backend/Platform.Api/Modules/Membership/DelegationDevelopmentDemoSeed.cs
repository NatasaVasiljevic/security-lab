using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Platform.Audit.Contracts;
using Platform.Identity.Composition;
using Platform.Identity.Enums;
using Platform.Identity.Persistence;
using Platform.Membership.Application;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure;
using Platform.Membership.Infrastructure.Development;
using Platform.Membership.Infrastructure.Persistence;
using Team21.Acc.Core.Courses;
using Team21.Acc.Infrastructure.Common;
using Team21.Acc.Infrastructure.Courses.Data;

namespace Platform.Api.Modules.Membership;

/// <summary>
/// PRIVREMENO, samo Development (ACC-07): ACC-03 (dodela nastavnika i saradnika) nema vlasnika, a ACC-02
/// upisuje samo studente, pa asistent ne može da se doda kroz API. Ovaj seed pravi probne podatke da bi se
/// dodela, pregled i opoziv delegacije mogli pokazati lokalno, na kursu WEB-2026 iz probnih kurseva Tima 21:
/// teacher@example.com (4444…) je nastavnik, a student@example.com (2222…) saradnik.
/// Uloga važi po kursu, pa 2222… i dalje može da se upiše kao student u OIB-2026 (demo Tima 21, M1-07).
/// <para>
/// Uključuje se samo eksplicitno: <c>Membership__Development__SeedDelegationDemo=true</c>, uz
/// <c>Team21__DemoSeed__Enabled=true</c> (pravi kurseve). Upis ide kroz pravi ACC-02 store (lock kursa
/// i audit u istoj transakciji). Postojeći zapisi se ne menjaju, a opozvano članstvo se ne vraća.
/// Pad baze se samo beleži i API se pokreće; otkazivanje se prosleđuje.
/// Kad ACC-03 dobije vlasnika, ovaj fajl i njegova registracija u MembershipApiExtensions se brišu.
/// </para>
/// </summary>
internal sealed class DelegationDevelopmentDemoSeed(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<DelegationDevelopmentDemoSeed> logger) : IHostedService
{
    public const string EnabledKey = "Membership:Development:SeedDelegationDemo";

    /// <summary>WEB-2026 iz CourseDevelopmentSeed (Tim 21); OIB-2026 ostaje za demo upisa (M1-07).</summary>
    public static readonly Guid CourseId = Guid.Parse("21000000-0000-0000-0000-000000000002");
    public const string CourseCode = "WEB-2026";

    /// <summary>teacher@example.com iz DevelopmentAccountSeeder.</summary>
    public static readonly Guid Teacher = DevelopmentMembers.Teacher;

    /// <summary>student@example.com iz DevelopmentAccountSeeder; na ovom kursu je saradnik.</summary>
    public static readonly Guid Assistant = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>Nedostajuća ili neispravna vrednost znači isključeno.</summary>
    public static bool IsEnabled(IConfiguration configuration) =>
        bool.TryParse(configuration[EnabledKey], out var enabled) && enabled;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!IsEnabled(configuration))
            return;

        cancellationToken.ThrowIfCancellationRequested();

        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;

        try
        {
            // Kao EfDelegationStore: bez connection string-a se ne ide u bazu (EF bi bacio izuzetak, a ne DbException).
            var identity = services.GetRequiredService<PlatformIdentityDbContext>();
            if (HasNoConnectionString(identity, IdentityModule.ConnectionStringName))
                return;

            var accounts = await identity.Accounts
                .Where(account => account.Status == AccountStatus.Active &&
                    ((account.Id == Teacher && account.Role == AccountRole.Teacher) || account.Id == Assistant))
                .CountAsync(cancellationToken);
            if (accounts != 2)
            {
                logger.LogWarning(
                    "ACC-07 delegation demo requires the active teacher@example.com and student@example.com development accounts.");
                return;
            }

            var courses = services.GetRequiredService<CoursesDbContext>();
            if (HasNoConnectionString(courses, TeamDbContextRegistration.ConnectionStringName))
                return;

            var courseOpen = await courses.Courses.AnyAsync(course => course.Id == CourseId
                && course.Code == CourseCode && course.Status == CourseStatus.Active, cancellationToken);
            if (!courseOpen)
            {
                logger.LogWarning(
                    "ACC-07 delegation demo requires the active {CourseCode} course (Team21__DemoSeed__Enabled=true).",
                    CourseCode);
                return;
            }

            var contexts = services.GetRequiredService<IDbContextFactory<MembershipDbContext>>();
            var store = services.GetRequiredService<IMembershipStore>();
            var audit = new AuditContext(AuditActor.ForUser(DevelopmentMembers.SeedActor), "acc07-delegation-demo");

            if (await EnrollOnceAsync(contexts, store, audit, Teacher, MemberRole.Teacher, cancellationToken))
                await EnrollOnceAsync(contexts, store, audit, Assistant, MemberRole.Assistant, cancellationToken);
        }
        catch (Exception error) when (error is DbException or TimeoutException
            or InvalidOperationException { InnerException: DbException or TimeoutException })
        {
            // Kao Team21DevelopmentTeacherSeed: biblioteka baze baca izuzetak, a probni podaci nisu uslov za start.
            logger.LogWarning("ACC-07 delegation demo source was unavailable ({ErrorType}).", error.GetType().Name);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>False kada baza članstva nije podešena, pa nema smisla pokušavati sledeći upis.</summary>
    private async Task<bool> EnrollOnceAsync(
        IDbContextFactory<MembershipDbContext> contexts,
        IMembershipStore store,
        AuditContext audit,
        Guid accountId,
        MemberRole role,
        CancellationToken cancellationToken)
    {
        // Jednokratno: postojeća uloga se ne menja, a opozvano ili suspendovano članstvo se ne vraća.
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken))
        {
            if (HasNoConnectionString(db, MembershipConnection.Name))
                return false;

            var existing = await db.CourseMembers
                .Where(row => row.CourseId == CourseId && row.AccountId == accountId)
                .Select(row => new { row.Role, row.Status })
                .ToListAsync(cancellationToken);
            if (existing.Count > 0)
            {
                if (!existing.Any(row => row.Role == role && row.Status == MemberStatus.Active))
                {
                    logger.LogWarning(
                        "ACC-07 delegation demo kept an existing {CourseCode} membership instead of the {Role} role.",
                        CourseCode, role);
                }

                return true;
            }
        }

        var member = CourseMember.Enroll(CourseId, accountId, role, DevelopmentMembers.SeedActor, clock.GetUtcNow());
        if (!member.IsSuccess)
        {
            logger.LogWarning("ACC-07 delegation demo membership is invalid ({Error}).", member.Error);
            return true;
        }

        var result = await store.AddAsync(member.Value, audit, cancellationToken);
        if (result is not (AddMemberResult.Added or AddMemberResult.AlreadyActive))
        {
            logger.LogWarning("ACC-07 delegation demo membership was not added ({Result}).", result);
        }

        return true;
    }

    private bool HasNoConnectionString(DbContext db, string name)
    {
        if (!string.IsNullOrWhiteSpace(db.Database.GetConnectionString()))
            return false;

        logger.LogWarning("ACC-07 delegation demo skipped: ConnectionStrings:{Name} is not set.", name);
        return true;
    }
}
