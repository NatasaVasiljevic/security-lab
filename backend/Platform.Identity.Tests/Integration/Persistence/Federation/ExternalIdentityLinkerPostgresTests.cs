using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Npgsql;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Federation;
using Platform.Identity.Interfaces.Federation;
using Platform.Identity.Options.Federation;
using Platform.Identity.Services.Federation;
using Platform.Identity.Models.Federation;
using Platform.Identity.Persistence;
using Platform.Identity.Persistence.Federation;

namespace Platform.Identity.Tests.Integration.Persistence.Federation;

/// <summary>
/// IDN-08 acceptance criterion against a real PostgreSQL:
/// a repeated external identity maps to one internal account,
/// without duplicates.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("IDN-08")]
public sealed class ExternalIdentityLinkerPostgresTests : IntegrationTestBase
{
    private const string Issuer =
        "https://idp.example.test/realms/security-lab";

    private const string OtherIssuer =
        "https://other-idp.example.test";

    private const string Subject =
        "3f6c0a52-7d1e-4b8a-9c2f-000000000001";

    private const string StudentEmail = "student@example.com";
    private const string TeacherEmail = "teacher@example.com";
    private const string AdminEmail = "admin@example.com";

    private static readonly Guid StudentId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly Guid TeacherId =
        Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly Guid AdminId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    // A mocked TimeProvider instead of a hand-written clock (Platform.Identity.Tests/AGENTS.md section 3).
    private Mock<TimeProvider> _clock = null!;
    private DateTimeOffset _now;

    // Identity:Federation:ApprovedLinks of the test; empty unless a test approves a link.
    private List<ApprovedExternalLink> _approvedLinks = null!;

    [SetUp]
    public async Task SetUp()
    {
        _now = new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);
        _clock = new Mock<TimeProvider>();
        _clock.Setup(clock => clock.GetUtcNow()).Returns(() => _now);
        _approvedLinks = [];

        await InsertAsync(new UserAccount(
            StudentId,
            StudentEmail,
            AccountStatus.Active,
            AccountRole.Student));

        await InsertAsync(new UserAccount(
            TeacherId,
            TeacherEmail,
            AccountStatus.Active,
            AccountRole.Teacher));

        await InsertAsync(new UserAccount(
            AdminId,
            AdminEmail,
            AccountStatus.Active,
            AccountRole.Administrator));
    }

    // ---------- Acceptance criterion ----------

    [Test]
    public async Task FirstLogin_WithVerifiedEmail_LinksTheExistingAccount()
    {
        // Arrange
        var identity = Verified();

        // Act
        var result = await ResolveAsync(identity);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(FederatedLoginOutcome.NewlyLinked));

        Assert.That(result.AccountId, Is.EqualTo(StudentId));

        var link = (await LinksAsync()).Single();

        Assert.Multiple(() =>
        {
            Assert.That(link.AccountId, Is.EqualTo(StudentId));
            Assert.That(link.Issuer, Is.EqualTo(Issuer));
            Assert.That(link.Subject, Is.EqualTo(Subject));
        });
    }

    [Test]
    public async Task RepeatedLogin_ReturnsTheSameAccount_WithoutASecondLink()
    {
        // Arrange
        await ResolveAsync(Verified());

        _now += TimeSpan.FromHours(1);

        // Act
        var second = await ResolveAsync(Verified());
        var third = await ResolveAsync(Verified());

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                second.Outcome,
                Is.EqualTo(FederatedLoginOutcome.Linked));

            Assert.That(second.AccountId, Is.EqualTo(StudentId));
            Assert.That(third.AccountId, Is.EqualTo(StudentId));
        });

        var link = (await LinksAsync()).Single();

        Assert.That(
            link.LastLoginAt,
            Is.EqualTo(_now));
    }

    // ---------- Privileged accounts: the first link needs an approval ----------
    [Test]
    [Category("US-19")]
    public async Task ResolveAsync_ApprovedFirstLoginOfTeacher_LinksAndReturnsTeacherRole()
    {
        // Arrange
        Approve(TeacherId);
        var identity = Verified(email: TeacherEmail);

        // Act
        var result = await ResolveAsync(identity);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(FederatedLoginOutcome.NewlyLinked));

            Assert.That(result.AccountId, Is.EqualTo(TeacherId));
            Assert.That(result.Role, Is.EqualTo(AccountRole.Teacher));
        });

        var link = (await LinksAsync()).Single();

        Assert.That(link.AccountId, Is.EqualTo(TeacherId));
    }

    [Test]
    [Category("US-19")]
    public async Task ResolveAsync_RepeatedLoginOfTeacher_UsesTheStoredLink_WithoutTheApproval()
    {
        // Arrange
        Approve(TeacherId);
        var identity = Verified(email: TeacherEmail);

        await ResolveAsync(identity);

        // The approval is only for the first link; later logins use (issuer, subject).
        _approvedLinks.Clear();

        // Act
        var result = await ResolveAsync(identity);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(FederatedLoginOutcome.Linked));

            Assert.That(result.AccountId, Is.EqualTo(TeacherId));
            Assert.That(result.Role, Is.EqualTo(AccountRole.Teacher));
        });

        Assert.That(await LinksAsync(), Has.Count.EqualTo(1));
    }

    [TestCase(TeacherEmail)]
    [TestCase(AdminEmail)]
    public async Task ResolveAsync_FirstLoginOfPrivilegedAccountWithoutApproval_IsRefused_AndStoresNoLink(
        string email)
    {
        // Arrange
        var identity = Verified(email: email);

        // Act
        var result = await ResolveAsync(identity);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(FederatedLoginOutcome.PrivilegedLinkRequiresApproval));

            Assert.That(result.AccountId, Is.Null);
        });

        Assert.That(await LinksAsync(), Is.Empty);
    }

    [Test]
    public async Task ResolveAsync_ApprovalForAnotherSubject_IsRefused_AndStoresNoLink()
    {
        // Arrange
        Approve(AdminId, subject: "approved-subject");
        var identity = Verified(email: AdminEmail);

        // Act
        var result = await ResolveAsync(identity);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(FederatedLoginOutcome.PrivilegedLinkRequiresApproval));

        Assert.That(await LinksAsync(), Is.Empty);
    }

    [Test]
    public async Task ResolveAsync_RefusedPrivilegedLink_LeavesNothingBehind_SoALaterApprovalLinks()
    {
        // Arrange: the first attempt is refused and must leave no link, lock or partial row behind.
        var identity = Verified(email: AdminEmail);
        var refused = await ResolveAsync(identity);
        Approve(AdminId);

        // Act
        var result = await ResolveAsync(identity);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                refused.Outcome,
                Is.EqualTo(FederatedLoginOutcome.PrivilegedLinkRequiresApproval));

            Assert.That(
                result.Outcome,
                Is.EqualTo(FederatedLoginOutcome.NewlyLinked));

            Assert.That(result.AccountId, Is.EqualTo(AdminId));
            Assert.That(result.Role, Is.EqualTo(AccountRole.Administrator));
        });

        var link = (await LinksAsync()).Single();

        Assert.That(link.AccountId, Is.EqualTo(AdminId));
    }

    [Test]
    public async Task RepeatedLogin_AfterTheEmailChangedAtTheProvider_StillMapsToTheSameAccount()
    {
        // Arrange
        await ResolveAsync(Verified());

        var identity = new ExternalIdentity(
            Issuer,
            Subject,
            TeacherEmail,
            EmailVerified: false);

        // Act
        // Only (issuer, subject) decides after the first linking.
        var result = await ResolveAsync(identity);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(FederatedLoginOutcome.Linked));

        Assert.That(result.AccountId, Is.EqualTo(StudentId));
        Assert.That(await LinksAsync(), Has.Count.EqualTo(1));
    }

    // ---------- Concurrent requests ----------

    [Test]
    public async Task ConcurrentFirstLogins_OfTheSameIdentity_CreateExactlyOneLink()
    {
        // Arrange
        const int parallel = 10;

        var gate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, parallel)
            .Select(async _ =>
            {
                await gate.Task;
                return await ResolveAsync(Verified());
            })
            .ToArray();

        // Act
        gate.SetResult();

        var results = await Task.WhenAll(tasks);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                results.Select(r => r.Outcome),
                Has.All.AnyOf(
                    FederatedLoginOutcome.NewlyLinked,
                    FederatedLoginOutcome.Linked));

            Assert.That(
                results.Select(r => r.AccountId),
                Has.All.EqualTo(StudentId));

            Assert.That(
                results.Count(r =>
                    r.Outcome == FederatedLoginOutcome.NewlyLinked),
                Is.EqualTo(1));
        });

        Assert.That(await LinksAsync(), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ResolveAsync_ConcurrentDifferentSubjectsForSameAccount_CreatesOnlyOneLink()
    {
        // Arrange
        var firstIdentity = Verified(subject: "subject-one");
        var secondIdentity = Verified(subject: "subject-two");

        var gate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var identities = new[]
        {
            firstIdentity,
            secondIdentity
        };

        var tasks = identities
            .Select(async identity =>
            {
                await gate.Task;
                return await ResolveAsync(identity);
            })
            .ToArray();

        // Act
        gate.SetResult();

        var results = await Task.WhenAll(tasks);
        var links = await LinksAsync();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                results.Count(result =>
                    result.Outcome ==
                    FederatedLoginOutcome.NewlyLinked),
                Is.EqualTo(1));

            Assert.That(
                results.Count(result =>
                    result.Outcome ==
                    FederatedLoginOutcome.AccountAlreadyLinked),
                Is.EqualTo(1));

            Assert.That(links, Has.Count.EqualTo(1));
        });

        Assert.That(
            links.Single().AccountId,
            Is.EqualTo(StudentId));

        var winningSubject = links.Single().Subject;

        Assert.That(
            winningSubject,
            Is.AnyOf("subject-one", "subject-two"));
    }

    // ---------- Database constraints ----------

    [Test]
    public async Task Database_RejectsADuplicateIssuerSubject_EvenWithoutTheService()
    {
        // Arrange
        await using (var db = NewContext())
        {
            db.ExternalLogins.Add(ExternalLogin.TryCreate(StudentId, Issuer, Subject, _now)!);

            await db.SaveChangesAsync();
        }

        await using var second = NewContext();

        second.ExternalLogins.Add(ExternalLogin.TryCreate(TeacherId, Issuer, Subject, _now)!);

        // Act
        var ex = await Assert.ThrowsAsync<DbUpdateException>(
            () => second.SaveChangesAsync());

        var pg = ex!.InnerException as PostgresException;

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(pg, Is.Not.Null);

            Assert.That(
                pg?.SqlState,
                Is.EqualTo(PostgresErrorCodes.UniqueViolation));

            Assert.That(
                pg?.ConstraintName,
                Is.EqualTo(ExternalIdentityLinker.IssuerSubjectIndex));
        });

        Assert.That(await LinksAsync(), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Database_DifferentSubjectsForSameAccountAndIssuer_RejectsDuplicateLink()
    {
        // Arrange
        await using (var db = NewContext())
        {
            db.ExternalLogins.Add(ExternalLogin.TryCreate(StudentId, Issuer, "subject-one", _now)!);

            await db.SaveChangesAsync();
        }

        await using var second = NewContext();

        second.ExternalLogins.Add(ExternalLogin.TryCreate(StudentId, Issuer, "subject-two", _now)!);

        // Act
        var ex = await Assert.ThrowsAsync<DbUpdateException>(
            () => second.SaveChangesAsync());

        var pg = ex!.InnerException as PostgresException;

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(pg, Is.Not.Null);

            Assert.That(
                pg?.SqlState,
                Is.EqualTo(PostgresErrorCodes.UniqueViolation));

            Assert.That(
                pg?.ConstraintName,
                Is.EqualTo(ExternalIdentityLinker.AccountIssuerIndex));
        });

        Assert.That(await LinksAsync(), Has.Count.EqualTo(1));
    }

    // ---------- First-login rules ----------

    [Test]
    public async Task FirstLogin_WithUnverifiedEmail_IsRefused_AndNothingIsStored()
    {
        // Arrange
        var identity = new ExternalIdentity(
            Issuer,
            Subject,
            TeacherEmail,
            EmailVerified: false);

        // Act
        var result = await ResolveAsync(identity);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(FederatedLoginOutcome.EmailNotVerified));

        Assert.That(result.AccountId, Is.Null);
        Assert.That(await LinksAsync(), Is.Empty);
    }

    [Test]
    public async Task FirstLogin_WithoutEmail_IsRefused()
    {
        // Arrange
        var identity = new ExternalIdentity(
            Issuer,
            Subject,
            null,
            EmailVerified: true);

        // Act
        var result = await ResolveAsync(identity);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(FederatedLoginOutcome.EmailNotVerified));

        Assert.That(result.AccountId, Is.Null);
        Assert.That(await LinksAsync(), Is.Empty);
    }

    [Test]
    public async Task FirstLogin_WithUnknownEmail_IsRefused_AndNoAccountIsCreated()
    {
        // Arrange
        var identity = Verified(
            email: "stranger@example.com");

        // Act
        var result = await ResolveAsync(identity);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(FederatedLoginOutcome.NoMatchingAccount));

        Assert.That(result.AccountId, Is.Null);
        Assert.That(await LinksAsync(), Is.Empty);

        await using var db = NewContext();

        Assert.That(
            await db.Accounts.CountAsync(),
            Is.EqualTo(3));
    }

    [Test]
    public async Task FirstLogin_NormalizesTheEmail_LikePasswordLogin()
    {
        // Arrange
        var identity = Verified(
            email: "  Student@Example.COM ");

        // Act
        var result = await ResolveAsync(identity);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(FederatedLoginOutcome.NewlyLinked));

        Assert.That(result.AccountId, Is.EqualTo(StudentId));
    }

    [Test]
    public async Task SecondIdentity_FromTheSameIssuer_ForAnAlreadyLinkedAccount_IsRefused()
    {
        // Arrange
        await ResolveAsync(Verified());

        var identity = Verified(subject: "another-subject");

        // Act
        var result = await ResolveAsync(identity);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(FederatedLoginOutcome.AccountAlreadyLinked));

        Assert.That(result.AccountId, Is.Null);
        Assert.That(await LinksAsync(), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task SameSubject_FromAnotherIssuer_IsADifferentIdentity()
    {
        // Arrange
        await ResolveAsync(Verified());

        var identity = Verified(issuer: OtherIssuer);

        // Act
        var result = await ResolveAsync(identity);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(FederatedLoginOutcome.NewlyLinked));

        var links = await LinksAsync();

        Assert.That(links, Has.Count.EqualTo(2));

        Assert.That(
            links.Select(l => l.AccountId),
            Has.All.EqualTo(StudentId));
    }

    // ---------- Invalid input ----------

    [TestCase("", Subject)]
    [TestCase("   ", Subject)]
    [TestCase(Issuer, "")]
    [TestCase(Issuer, "   ")]
    public async Task MissingIssuerOrSubject_IsInvalid(
        string issuer,
        string subject)
    {
        // Arrange
        var identity = Verified(
            issuer: issuer,
            subject: subject);

        // Act
        var result = await ResolveAsync(identity);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(FederatedLoginOutcome.InvalidIdentity));

        Assert.That(result.AccountId, Is.Null);
        Assert.That(await LinksAsync(), Is.Empty);
    }

    [Test]
    public async Task TooLongSubject_IsInvalid()
    {
        // Arrange
        var subject = new string(
            's',
            ExternalLogin.MaxSubjectLength + 1);

        var identity = Verified(subject: subject);

        // Act
        var result = await ResolveAsync(identity);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(FederatedLoginOutcome.InvalidIdentity));

        Assert.That(result.AccountId, Is.Null);
        Assert.That(await LinksAsync(), Is.Empty);
    }

    [Test]
    public async Task ResolveAsync_IssuerExceedsMaximumLength_ReturnsInvalidIdentity()
    {
        // Arrange
        var issuer = new string(
            'i',
            ExternalLogin.MaxIssuerLength + 1);

        var identity = Verified(issuer: issuer);

        // Act
        var result = await ResolveAsync(identity);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(FederatedLoginOutcome.InvalidIdentity));

        Assert.That(result.AccountId, Is.Null);
        Assert.That(await LinksAsync(), Is.Empty);
    }

    // ---------- Cancellation ----------

    [Test]
    public async Task ResolveAsync_CancelledRequest_CreatesNoLink()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();

        cancellation.Cancel();

        var identity = Verified();

        // Act & Assert
        Assert.That(
            async () => await ResolveAsync(
                identity,
                cancellation.Token),
            Throws.InstanceOf<OperationCanceledException>());

        Assert.That(await LinksAsync(), Is.Empty);
    }

    // ---------- IDN-03: no new link for an inactive account ----------

    [TestCase(AccountStatus.Blocked)]
    [TestCase(AccountStatus.Archived)]
    public async Task ResolveAsync_FirstLoginOfInactiveAccount_ReturnsAccountInactive_AndStoresNoLink(AccountStatus status)
    {
        // Arrange
        await SetStatusAsync(StudentId, status);

        // Act
        var result = await ResolveAsync(Verified());

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(FederatedLoginOutcome.AccountInactive));
        Assert.That(result.AccountId, Is.Null);
        Assert.That(await LinksAsync(), Is.Empty);
    }

    [Test]
    public async Task ResolveAsync_RepeatedLoginAfterAccountWasBlocked_ReturnsSameAccount_ForTheSessionStoreToRefuse()
    {
        // Arrange: the link exists from before the block. The linker maps it; the session store (IDN-03) refuses
        // the session, which FederatedLoginServiceTests covers.
        await ResolveAsync(Verified());
        await SetStatusAsync(StudentId, AccountStatus.Blocked);

        // Act
        var result = await ResolveAsync(Verified());

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(FederatedLoginOutcome.Linked));
        Assert.That(result.AccountId, Is.EqualTo(StudentId));
        Assert.That(await LinksAsync(), Has.Count.EqualTo(1));
    }

    // ---------- ExternalLogin.TryCreate: invalid input is an answer, not an exception ----------

    [TestCase("", Subject)]
    [TestCase(Issuer, "")]
    public void TryCreate_InvalidIssuerOrSubject_ReturnsNull(string issuer, string subject)
    {
        // Act & Assert
        Assert.That(ExternalLogin.TryCreate(StudentId, issuer, subject, _now), Is.Null);
    }

    [Test]
    public void TryCreate_EmptyAccountId_ReturnsNull()
    {
        // Act & Assert
        Assert.That(ExternalLogin.TryCreate(Guid.Empty, Issuer, Subject, _now), Is.Null);
    }

    // ---------- Concurrent account status changes (IDN-03 / IDN-08) ----------

    [TestCase(AccountStatus.Blocked)]
    [TestCase(AccountStatus.Archived)]
    public async Task ResolveAsync_StatusChangeLocksAccountFirst_ReturnsAccountInactive_AndStoresNoLink(
        AccountStatus status)
    {
        // Arrange
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        await using var administrator = NewContext();
        await administrator.Database.OpenConnectionAsync(ct);
        await using var transaction = await administrator.Database.BeginTransactionAsync(ct);
        await UpdateStatusAsync(administrator, status, ct);

        await using var linkerDb = NewContext();
        await linkerDb.Database.OpenConnectionAsync(ct);
        var linker = new ExternalIdentityLinker(linkerDb, _clock.Object, Approval);
        var administratorPid = BackendPid(administrator);
        var linkerPid = BackendPid(linkerDb);

        // Act
        var linking = linker.ResolveAsync(Verified(), ct);
        FederatedLoginResult result;
        try
        {
            await WaitForBlockingAsync(linkerPid, administratorPid, ct);
            await transaction.CommitAsync(ct);
            result = await linking;
        }
        finally
        {
            await CancelAndDrainAsync(timeout, linking);
        }

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Outcome, Is.EqualTo(FederatedLoginOutcome.AccountInactive));
            Assert.That(result.AccountId, Is.Null);
        });
        Assert.That(await LinksAsync(), Is.Empty);
    }

    [Test]
    public async Task ResolveAsync_LinkerLocksActiveAccountFirst_StatusChangeWaitsUntilLinkIsCommitted()
    {
        // Arrange
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var beforeInsert = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueInsert = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var interceptor = new Mock<SaveChangesInterceptor> { CallBase = true };
        interceptor.Setup(i => i.SavingChangesAsync(
                It.IsAny<DbContextEventData>(),
                It.IsAny<InterceptionResult<int>>(),
                It.IsAny<CancellationToken>()))
            .Returns((DbContextEventData data, InterceptionResult<int> result, CancellationToken token) =>
                PauseBeforeInsertAsync(data, result, token));

        async ValueTask<InterceptionResult<int>> PauseBeforeInsertAsync(
            DbContextEventData data, InterceptionResult<int> result, CancellationToken token)
        {
            if (data.Context?.ChangeTracker.Entries<ExternalLogin>()
                    .Any(entry => entry.State == EntityState.Added) == true)
            {
                beforeInsert.TrySetResult();
                await continueInsert.Task.WaitAsync(token);
            }
            return result;
        }

        using var host = HostWithIdentityInterceptor(interceptor.Object);
        await using var scope = host.Services.CreateAsyncScope();
        var linkerDb = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        await linkerDb.Database.OpenConnectionAsync(ct);
        await using var administrator = NewContext();
        await administrator.Database.OpenConnectionAsync(ct);
        var linker = new ExternalIdentityLinker(linkerDb, _clock.Object, Approval);
        var linkerPid = BackendPid(linkerDb);
        var administratorPid = BackendPid(administrator);

        // Act
        var linking = linker.ResolveAsync(Verified(), ct);
        Task<int>? statusChange = null;
        FederatedLoginResult result;
        int updated;
        try
        {
            await beforeInsert.Task.WaitAsync(ct);
            statusChange = UpdateStatusAsync(administrator, AccountStatus.Blocked, ct);
            await WaitForBlockingAsync(administratorPid, linkerPid, ct);
            continueInsert.TrySetResult();
            result = await linking;
            updated = await statusChange;
        }
        finally
        {
            continueInsert.TrySetResult();
            await CancelAndDrainAsync(timeout, linking, statusChange);
        }

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Outcome, Is.EqualTo(FederatedLoginOutcome.NewlyLinked));
            Assert.That(result.AccountId, Is.EqualTo(StudentId));
            Assert.That(updated, Is.EqualTo(1));
        });
        var links = await LinksAsync();
        Assert.That(links, Has.Count.EqualTo(1));
        Assert.That(links.Single().AccountId, Is.EqualTo(StudentId));
        await using var verification = NewContext();
        var status = await verification.Accounts.AsNoTracking()
            .Where(account => account.Id == StudentId)
            .Select(account => account.Status)
            .SingleAsync(ct);
        Assert.That(status, Is.EqualTo(AccountStatus.Blocked));
    }

    [Test]
    public async Task ResolveAsync_CancelledWhileWaitingForAccountLock_CreatesNoLink()
    {
        // Arrange
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var request = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var ct = timeout.Token;
        await using var administrator = NewContext();
        await administrator.Database.OpenConnectionAsync(ct);
        await using var transaction = await administrator.Database.BeginTransactionAsync(ct);
        await UpdateStatusAsync(administrator, AccountStatus.Blocked, ct);
        await using var linkerDb = NewContext();
        await linkerDb.Database.OpenConnectionAsync(ct);
        var linker = new ExternalIdentityLinker(linkerDb, _clock.Object, Approval);
        var administratorPid = BackendPid(administrator);
        var linkerPid = BackendPid(linkerDb);

        // Act
        var linking = linker.ResolveAsync(Verified(), request.Token);
        try
        {
            await WaitForBlockingAsync(linkerPid, administratorPid, ct);
            await request.CancelAsync();

            // Assert
            Assert.That(async () => await linking,
                Throws.InstanceOf<OperationCanceledException>());
            await transaction.RollbackAsync(ct);
        }
        finally
        {
            await CancelAndDrainAsync(request, linking);
        }

        Assert.That(await LinksAsync(), Is.Empty);
    }

    private static Task<int> UpdateStatusAsync(
        PlatformIdentityDbContext db, AccountStatus status, CancellationToken ct) =>
        db.Accounts.Where(account => account.Id == StudentId)
            .ExecuteUpdateAsync(update => update.SetProperty(account => account.Status, status), ct);

    private static int BackendPid(PlatformIdentityDbContext db) =>
        ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID;

    // Inspect PostgreSQL's actual lock graph instead of assuming that a delay proves blocking.
    private static async Task WaitForBlockingAsync(int waitingPid, int blockingPid, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(TestDatabaseFixture.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(
            "SELECT @blocker = ANY(pg_blocking_pids(@waiter))", connection);
        command.Parameters.AddWithValue("blocker", blockingPid);
        command.Parameters.AddWithValue("waiter", waitingPid);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (await command.ExecuteScalarAsync(ct) is true)
                return;
            await Task.Delay(TimeSpan.FromMilliseconds(25), ct);
        }
    }

    // Ensure a failed assertion or timeout does not leave a request running against a disposed context.
    private static async Task CancelAndDrainAsync(CancellationTokenSource cancellation, params Task?[] tasks)
    {
        var pending = tasks.OfType<Task>().Where(task => !task.IsCompleted).ToArray();
        if (pending.Length == 0)
            return;
        await cancellation.CancelAsync();
        try
        {
            await Task.WhenAll(pending);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Cleanup of a cancelled test operation only.
        }
    }

    // ---------- Helpers ----------

    private static async Task SetStatusAsync(Guid accountId, AccountStatus status)
    {
        await using var db = NewContext();
        await db.Accounts
            .Where(account => account.Id == accountId)
            .ExecuteUpdateAsync(update => update.SetProperty(account => account.Status, status));
    }

    private static PlatformIdentityDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PlatformIdentityDbContext>()
            .UseNpgsql(TestDatabaseFixture.ConnectionString)
            .Options);

    // Every call gets its own DbContext,
    // like a separate HTTP request.
    private async Task<FederatedLoginResult> ResolveAsync(
        ExternalIdentity identity,
        CancellationToken ct = default)
    {
        await using var db = NewContext();

        return await new ExternalIdentityLinker(db, _clock.Object, Approval)
            .ResolveAsync(identity, ct);
    }

    // The real rule over the approvals made so far in the test.
    private IFederatedLinkApproval Approval =>
        new ConfiguredFederatedLinkApproval(
            Microsoft.Extensions.Options.Options.Create(
                new FederatedLinkApprovalOptions
                {
                    ApprovedLinks = _approvedLinks
                }),
            new ConfigurationBuilder().Build());

    private void Approve(
        Guid accountId,
        string subject = Subject,
        string issuer = Issuer) =>
        _approvedLinks.Add(new ApprovedExternalLink
        {
            AccountId = accountId,
            Issuer = issuer,
            Subject = subject
        });

    private static ExternalIdentity Verified(
        string email = StudentEmail,
        string subject = Subject,
        string issuer = Issuer) =>
        new(
            issuer,
            subject,
            email,
            EmailVerified: true);

    private static async Task<List<ExternalLogin>> LinksAsync()
    {
        await using var db = NewContext();

        return await db.ExternalLogins
            .AsNoTracking()
            .ToListAsync();
    }
}