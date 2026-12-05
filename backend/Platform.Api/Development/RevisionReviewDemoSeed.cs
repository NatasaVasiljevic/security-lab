using Microsoft.EntityFrameworkCore;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.Api.Modules.RevisionReviews;
using Platform.Api.Security.RevisionAuthorization;
using Platform.Identity.Composition;
using Platform.Identity.Development;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Persistence;
using Platform.Identity.Services.Credentials;
using Platform.Laboratories.Domain.Enums;
using Platform.Laboratories.Domain.Models;
using Platform.Laboratories.Domain.Rules;
using Platform.Laboratories.Infrastructure.Persistence;

namespace Platform.Api.Development;

/// <summary>
/// REV-01/REV-02/REV-05 local demo, only in Development with <c>LabDemo:Enabled</c> and
/// <c>ConnectionStrings:Laboratories</c>. Applies the REV migrations, then adds a second teacher, course grants for
/// both teachers and four revisions of the LAB-01 demo laboratory. Every step only adds what is missing, so a
/// restart changes nothing and never restores a grant or revision that was changed on purpose.
/// The seeded history has no Audit records: only real decisions made through the API are audited.
/// </summary>
public static class RevisionReviewDemoSeed
{
    public static readonly Guid SecondTeacherId = Guid.Parse("44444444-4444-4444-4444-000000000002");
    public const string SecondTeacherEmail = "teacher2@example.com";
    /// <summary>E-mail of <see cref="LaboratoryDemoSeed.DemoTeacherId"/> in DevelopmentAccountSeeder.</summary>
    public const string TeacherEmail = "teacher@example.com";

    /// <summary>In review, written by teacher2: teacher@example.com can approve it or return it.</summary>
    public static readonly Guid InReviewByOtherTeacher = Guid.Parse("e2000000-0000-4000-8000-000000000001");
    /// <summary>In review, written by teacher@example.com: approving it is self-approval.</summary>
    public static readonly Guid InReviewOwn = Guid.Parse("e2000000-0000-4000-8000-000000000002");
    /// <summary>Draft of teacher@example.com that can be submitted.</summary>
    public static readonly Guid DraftOwn = Guid.Parse("e2000000-0000-4000-8000-000000000003");
    /// <summary>Published: submitted, returned with a reason, submitted again and approved by teacher2.</summary>
    public static readonly Guid PublishedWithHistory = Guid.Parse("e2000000-0000-4000-8000-000000000004");

    public static readonly string[] Actions =
    [
        RevisionActions.Create, RevisionActions.Read, RevisionActions.Mine, RevisionActions.PendingReviews,
        RevisionActions.Submit, RevisionActions.Approve, RevisionActions.Return
    ];

    private static readonly TimeSpan DatabaseTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Applies the Laboratories and revision_security migrations. Returns false when they are not applied.</summary>
    public static async Task<bool> ApplyRevisionMigrationsAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        if (!Enabled(services))
            return false;

        var logger = Logger(services);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(DatabaseTimeout);
        var laboratories = services.GetRequiredService<IDbContextFactory<LaboratoriesDbContext>>();
        var grants = services.GetRequiredService<IDbContextFactory<RevisionSecurityDbContext>>();
        var result = await PersistenceOperation.RunAsync(async () =>
        {
            await using (var db = await laboratories.CreateDbContextAsync(timeout.Token))
                await db.Database.MigrateAsync(timeout.Token);
            await using (var db = await grants.CreateDbContextAsync(timeout.Token))
                await db.Database.MigrateAsync(timeout.Token);
            return true;
        }, timeout.Token);

        if (result is PersistenceResult<bool>.Success)
        {
            logger.LogInformation("REV-05 migrations are up to date.");
            return true;
        }

        logger.LogWarning("REV-05 migrations were not applied. Is the database running? See README, section REV-05.");
        return false;
    }

    /// <summary>Adds the second teacher, course grants and demo revisions. Run after the Identity seed and the policy seed.</summary>
    public static async Task SeedRevisionReviewDemoAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        if (!Enabled(services))
            return;

        var logger = Logger(services);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(DatabaseTimeout);

        // Grants and revisions are tied to account IDs, so they are added only for confirmed demo accounts.
        if (!await ConfirmTeachersAsync(services, logger, timeout.Token))
        {
            logger.LogWarning("REV-05 demo grants and revisions were skipped: the demo teachers are not confirmed.");
            return;
        }

        var grants = services.GetRequiredService<IDbContextFactory<RevisionSecurityDbContext>>();
        if (await PersistenceOperation.RunAsync(() => SeedGrantsAsync(grants, timeout.Token), timeout.Token)
            is not PersistenceResult<int>.Success)
        {
            logger.LogWarning("REV-05 demo grants were not saved. Apply the REV migrations first.");
            return;
        }

        var laboratories = services.GetRequiredService<IDbContextFactory<LaboratoriesDbContext>>();
        var clock = services.GetRequiredService<TimeProvider>();
        var revisions = await PersistenceOperation.RunAsync(
            () => SeedRevisionsAsync(laboratories, clock.GetUtcNow().ToUniversalTime(), timeout.Token), timeout.Token);
        if (revisions is PersistenceResult<int>.Success { Value: var added })
            logger.LogInformation("REV-05 demo revisions are ready ({Added} added).", added);
        else
            logger.LogWarning("REV-05 demo revisions were not saved. Apply the REV migrations and the course policy seed first.");
    }

    private static bool Enabled(IServiceProvider services)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        return services.GetRequiredService<IHostEnvironment>().IsDevelopment() &&
            configuration.GetValue<bool>(LaboratoryDemoSeed.EnabledSetting) &&
            !string.IsNullOrWhiteSpace(configuration.GetConnectionString("Laboratories"));
    }

    private static ILogger Logger(IServiceProvider services) =>
        services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(RevisionReviewDemoSeed));

    // teacher2 lives here, not in DevelopmentAccountSeeder.All, so the Identity seed and its tests stay unchanged.
    // Like that seed, it keeps the password in step with Seed__DevelopmentPassword and leaves status and role alone.
    // Both demo e-mails must belong to the demo IDs. An account with a demo e-mail and another ID is left as it is.
    private static async Task<bool> ConfirmTeachersAsync(IServiceProvider services, ILogger logger, CancellationToken ct)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var password = configuration[DevelopmentAccountSeeder.PasswordConfigKey];
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString(IdentityModule.ConnectionStringName)) ||
            string.IsNullOrWhiteSpace(password) || password.Length > CredentialVerifier.MaxPasswordLength)
        {
            logger.LogWarning("REV-05 demo: {Email} was not prepared. Set ConnectionStrings__Identity and Seed__DevelopmentPassword.",
                SecondTeacherEmail);
            return false;
        }

        await using var scope = services.CreateAsyncScope();
        var identity = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var result = await PersistenceOperation.RunAsync(async () =>
        {
            var teacher = await identity.Accounts.AsNoTracking()
                .SingleOrDefaultAsync(value => value.Email == TeacherEmail, ct);
            if (teacher?.Id != LaboratoryDemoSeed.DemoTeacherId)
                return TeacherCheck.TeacherMismatch;

            var account = await identity.Accounts.SingleOrDefaultAsync(value => value.Email == SecondTeacherEmail, ct);
            if (account is not null && account.Id != SecondTeacherId)
                return TeacherCheck.SecondTeacherMismatch;

            var created = account is null;
            if (account is null)
            {
                if (await identity.Accounts.AnyAsync(value => value.Id == SecondTeacherId, ct))
                    return TeacherCheck.SecondTeacherMismatch;
                account = new UserAccount(SecondTeacherId, SecondTeacherEmail, AccountStatus.Active, AccountRole.Teacher);
                identity.Accounts.Add(account);
            }

            if (!hasher.Verify(password, account.PasswordHash))
                account.SetPasswordHash(hasher.Hash(password));
            await identity.SaveChangesAsync(ct);
            return created ? TeacherCheck.Created : TeacherCheck.Confirmed;
        }, ct);

        switch (result)
        {
            case PersistenceResult<TeacherCheck>.Success { Value: TeacherCheck.Created }:
                logger.LogInformation("REV-05 demo: {Email} was created.", SecondTeacherEmail);
                return true;
            case PersistenceResult<TeacherCheck>.Success { Value: TeacherCheck.Confirmed }:
                return true;
            case PersistenceResult<TeacherCheck>.Success { Value: TeacherCheck.TeacherMismatch }:
                logger.LogWarning("REV-05 demo: {Email} is missing or does not have the ID {Id}. Run the development account seed.",
                    TeacherEmail, LaboratoryDemoSeed.DemoTeacherId);
                return false;
            case PersistenceResult<TeacherCheck>.Success { Value: TeacherCheck.SecondTeacherMismatch }:
                logger.LogWarning("REV-05 demo: {Email} or the ID {Id} belongs to another account. The account was not changed.",
                    SecondTeacherEmail, SecondTeacherId);
                return false;
            default:
                logger.LogWarning("REV-05 demo: {Email} was not prepared. Is the Identity database running and migrated?",
                    SecondTeacherEmail);
                return false;
        }
    }

    private enum TeacherCheck { Confirmed, Created, TeacherMismatch, SecondTeacherMismatch }

    private static async Task<int> SeedGrantsAsync(IDbContextFactory<RevisionSecurityDbContext> contexts, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var course = LaboratoryDemoSeed.DemoCourseId;
        Guid[] teachers = [LaboratoryDemoSeed.DemoTeacherId, SecondTeacherId];
        var existing = await db.Permissions.AsNoTracking()
            .Where(grant => grant.CourseId == course && teachers.Contains(grant.UserId))
            .Select(grant => new { grant.UserId, grant.Action })
            .ToListAsync(ct);

        foreach (var teacher in teachers)
        foreach (var action in Actions)
        {
            if (!existing.Any(grant => grant.UserId == teacher && grant.Action == action))
                db.Permissions.Add(new RevisionCoursePermission
                {
                    UserId = teacher, CourseId = course, Action = action, IsActive = true
                });
        }

        return await db.SaveChangesAsync(ct);
    }

    private static async Task<int> SeedRevisionsAsync(IDbContextFactory<LaboratoriesDbContext> contexts,
        DateTimeOffset now, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var policy = await db.CoursePublishPolicies.AsNoTracking()
            .SingleAsync(value => value.CourseId == LaboratoryDemoSeed.DemoCourseId, ct);
        var teacher = LaboratoryDemoSeed.DemoTeacherId;
        Guid[] ids = [InReviewByOtherTeacher, InReviewOwn, DraftOwn, PublishedWithHistory];
        var present = await db.LabRevisions.AsNoTracking().Where(value => ids.Contains(value.Id))
            .Select(value => value.Id).ToListAsync(ct);
        var added = 0;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!present.Contains(InReviewByOtherTeacher) &&
            Add(db, InReviewByOtherTeacher, SecondTeacherId, "Pokušaji prijave sa nepoznate adrese", now.AddDays(-2)) is { } first)
        {
            Submit(db, first.Revision, first.Hash, SecondTeacherId, now.AddDays(-1));
            added++;
        }

        if (!present.Contains(InReviewOwn) &&
            Add(db, InReviewOwn, teacher, "Neovlašćen pristup administratorskoj ruti", now.AddDays(-2)) is { } own)
        {
            Submit(db, own.Revision, own.Hash, teacher, now.AddHours(-20));
            added++;
        }

        if (!present.Contains(DraftOwn) &&
            Add(db, DraftOwn, teacher, "Brisanje logova posle upada", now.AddHours(-6)) is not null)
            added++;

        if (!present.Contains(PublishedWithHistory) &&
            Add(db, PublishedWithHistory, teacher, "Analiza neuspelih prijava", now.AddDays(-10)) is { } published)
        {
            var (revision, hash) = published;
            Submit(db, revision, hash, teacher, now.AddDays(-9));
            Decide(db, revision, hash, SecondTeacherId, RevisionReviewDecision.ReturnedForChanges, policy,
                "Dodaj događaj koji pokazuje zaključavanje naloga.", now.AddDays(-8), null);
            Submit(db, revision, hash, teacher, now.AddDays(-7));
            var last = await db.ReviewOperations.Where(value => value.LaboratoryId == LaboratoryDemoSeed.LaboratoryId)
                .MaxAsync(value => value.Number, ct) ?? 0;
            Decide(db, revision, hash, SecondTeacherId, RevisionReviewDecision.Approved, policy,
                "Događaji i očekivani odgovor su usklađeni.", now.AddDays(-6), last + 1);
            added++;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return added;
    }

    private static (LabRevision Revision, string Hash)? Add(LaboratoriesDbContext db, Guid id, Guid author,
        string title, DateTimeOffset createdAt)
    {
        var content = Definition(title).Serialize();
        if (RevisionContentHash.Compute(content) is not RevisionContentHash.ComputationResult.Success hash ||
            LabRevision.Create(id, LaboratoryDemoSeed.DemoCourseId, author, hash.Value)
                is not LabRevision.CreationResult.Success created)
            return null;

        db.LabRevisions.Add(created.Value);
        db.ReviewDefinitions.Add(new ReviewDefinition(id, LaboratoryDemoSeed.LaboratoryId, content, createdAt));
        return (created.Value, hash.Value);
    }

    private static void Submit(LaboratoriesDbContext db, LabRevision revision, string hash, Guid author, DateTimeOffset at)
    {
        var version = revision.RowVersion;
        if (revision.SubmitForReview(version) == RevisionChangeOutcome.Applied)
            db.ReviewOperations.Add(Operation(revision.Id, author, "submit", hash, version, null, at, null, null));
    }

    private static void Decide(LaboratoriesDbContext db, LabRevision revision, string hash, Guid reviewer,
        RevisionReviewDecision decision, CoursePublishPolicy policy, string comment, DateTimeOffset at, int? number)
    {
        var version = revision.RowVersion;
        if (revision.Decide(reviewer, version, hash, decision, policy) != RevisionChangeOutcome.Applied)
            return;

        var approved = decision == RevisionReviewDecision.Approved;
        var operation = Operation(revision.Id, reviewer, approved ? "approve" : "return", hash, version, comment, at,
            approved ? number : null, approved ? db.ReviewDefinitions.Local.Single(value => value.RevisionId == revision.Id).Content : null);
        db.ReviewOperations.Add(operation);
        if (RevisionDecisionRecord.Create(operation.Id, revision.Id, reviewer, decision, at, hash,
                policy.RequiresIndependentApproval) is RevisionDecisionRecord.CreationResult.Success record)
            db.RevisionDecisions.Add(record.Value);
    }

    private static ReviewOperation Operation(Guid revisionId, Guid actor, string action, string hash, long version,
        string? comment, DateTimeOffset at, int? number, byte[]? snapshot) => new()
    {
        // The key is stable per step, so it reads like a client key and stays unique per revision and actor.
        Id = Guid.NewGuid(), RevisionId = revisionId, ActorId = actor, Key = $"demo-{action}-{version}",
        Action = action, Hash = hash, Version = version, Comment = comment, At = at,
        LaboratoryId = number is null ? null : LaboratoryDemoSeed.LaboratoryId, Number = number, Snapshot = snapshot
    };

    private static PublicationDefinition Definition(string title)
    {
        var start = new DateTimeOffset(2026, 11, 20, 8, 0, 0, TimeSpan.Zero);
        LogEventDefinition[] events =
        [
            new("evt-1", start, "Neuspela prijava za nalog student@example.com sa adrese 203.0.113.7"),
            new("evt-2", start.AddMinutes(1), "Neuspela prijava za nalog student@example.com sa adrese 203.0.113.7"),
            new("evt-3", start.AddMinutes(2), "Nalog student@example.com je privremeno zaključan"),
            new("evt-4", start.AddMinutes(30), "Uspešna prijava za nalog teacher@example.com sa adrese 198.51.100.4")
        ];
        return new PublicationDefinition(PublicationDefinition.SupportedType, title,
            "Pregledaj log događaje i pronađi one koji pokazuju napad pogađanjem lozinke.", events,
            "Koji događaji pripadaju napadu?", new EventSetConfiguration(PublicationDefinition.EvaluatorKind, 1,
                ["evt-1", "evt-2", "evt-3"]));
    }
}
