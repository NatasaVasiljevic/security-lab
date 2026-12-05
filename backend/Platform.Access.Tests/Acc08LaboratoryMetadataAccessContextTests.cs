using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Audit.Contracts;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Testing;
using Platform.LabMetadata;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using Platform.Access.Tests.Support;

namespace Platform.Access.Tests;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class Acc08LaboratoryMetadataAccessContextTests
{
    private static readonly Guid TeacherId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly Guid CourseId =
        Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    private static readonly Guid OtherCourseId =
        Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private static readonly Guid LaboratoryId =
        Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");

    private const string SessionToken = "acc-t07-valid-session";
    private const string AuthoringConnection =
        "Host=127.0.0.1;Port=1;Database=acc_t07_metadata;Username=test;Password=test;Timeout=1";
    private const string MembershipConnection =
        "Host=127.0.0.1;Port=1;Database=acc_t07_membership;Username=test;Password=test;Timeout=1";

    [Test]
    public async Task ACC08_LaboratoryMetadata_ValidSessionAndActiveCourseTeacher_CreatesMetadata()
    {
        var membershipStore = new TestMembershipStore();
        membershipStore.Seed(CourseId, TeacherId);
        var laboratories = new InMemoryLaboratoryRepository();
        await laboratories.AddAsync(CreateLaboratory(CourseId));
        var metadata = new TrackingMetadataRepository();
        var audit = new RecordingAccessAuditWriter();

        using var factory = CreateHost(membershipStore, laboratories, metadata, audit);
        using var client = CreateAuthenticatedClient(factory);

        using var response = await client.PostAsJsonAsync(MetadataPath, Payload());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(metadata.WriteCalls, Is.EqualTo(1));
        Assert.That(membershipStore.ReadCount, Is.GreaterThan(0),
            "The production ACC-02 membership reader should query its membership store.");
        Assert.That(
            await metadata.GetByLaboratoryIdAsync(LaboratoryId),
            Is.Not.Null);
        var correlationId = response.Headers.GetValues("X-Correlation-ID").Single();
        var write = audit.Writes.Single(entry => entry.Request.CorrelationId == correlationId);
        Assert.Multiple(() =>
        {
            Assert.That(write.Request.Action, Is.EqualTo(AccessActions.LabDraftManage.Id));
            Assert.That(write.Decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
            Assert.That(write.Request.CorrelationId, Is.EqualTo(correlationId));
            Assert.That(write.Decision.CorrelationId, Is.EqualTo(correlationId));
        });
    }


    [Test]
    public async Task ACC10_LaboratoryMetadata_AuthenticatedUserWithoutMembership_IsDeniedWithoutWrite()
    {
        // Deliberately do not seed any membership.
        var membershipStore = new TestMembershipStore();

        var laboratories = new InMemoryLaboratoryRepository();
        await laboratories.AddAsync(CreateLaboratory(CourseId));

        var metadata = new TrackingMetadataRepository();
        var audit = new RecordingAccessAuditWriter();

        using var factory = CreateHost(membershipStore, laboratories, metadata, audit);
        using var client = CreateAuthenticatedClient(factory);

        using var response = await client.PostAsJsonAsync(MetadataPath, Payload());

        await AssertDeniedWithoutWriteAsync(response, metadata, audit);

        Assert.That(membershipStore.ReadCount, Is.GreaterThan(0),
            "The membership source should be checked for the authenticated user.");
    }


    [Test]
    public async Task ACC08_LaboratoryMetadata_TeacherFromAnotherCourse_IsDeniedWithoutWrite()
    {
        var membershipStore = new TestMembershipStore();
        membershipStore.Seed(OtherCourseId, TeacherId);
        var laboratories = new InMemoryLaboratoryRepository();
        await laboratories.AddAsync(CreateLaboratory(CourseId));
        var metadata = new TrackingMetadataRepository();
        var audit = new RecordingAccessAuditWriter();

        using var factory = CreateHost(membershipStore, laboratories, metadata, audit);
        using var client = CreateAuthenticatedClient(factory);

        using var response = await client.PostAsJsonAsync(MetadataPath, Payload());

        await AssertDeniedWithoutWriteAsync(response, metadata, audit);
        Assert.That(membershipStore.ReadCount, Is.GreaterThan(0));
    }

    [Test]
    public async Task ACC08_LaboratoryMetadata_MissingLaboratory_IsDeniedWithoutWrite()
    {
        var membershipStore = new TestMembershipStore();
        membershipStore.Seed(CourseId, TeacherId);
        var metadata = new TrackingMetadataRepository();
        var audit = new RecordingAccessAuditWriter();

        using var factory = CreateHost(
            membershipStore,
            new InMemoryLaboratoryRepository(),
            metadata,
            audit);
        using var client = CreateAuthenticatedClient(factory);

        using var response = await client.PostAsJsonAsync(MetadataPath, Payload());

        await AssertDeniedWithoutWriteAsync(response, metadata, audit);
        Assert.That(membershipStore.ReadCount, Is.Zero,
            "The missing laboratory descriptor should stop G6 before consulting membership.");
    }

    [Test]
    public async Task ACC08_LaboratoryMetadata_MissingSnapshotDescriptor_IsDeniedWithoutWrite()
    {
        var membershipStore = new TestMembershipStore();
        membershipStore.Seed(CourseId, TeacherId);
        var laboratories = new InMemoryLaboratoryRepository();
        await laboratories.AddAsync(CreateLaboratory(CourseId));
        var metadata = new TrackingMetadataRepository();
        var audit = new RecordingAccessAuditWriter();
        var attributes = new FakeResourceResolver("laboratory");

        using var factory = CreateHost(membershipStore, laboratories, metadata, audit, attributes);
        using var client = CreateAuthenticatedClient(factory);

        using var response = await client.PostAsJsonAsync(MetadataPath, Payload());

        await AssertDeniedWithoutWriteAsync(response, metadata, audit, AccessDenialReason.MissingAttribute);
        Assert.That(membershipStore.ReadCount, Is.GreaterThan(0));
        Assert.That(attributes.Calls, Is.EqualTo(1));
    }

    [Test]
    public async Task ACC08_LaboratoryMetadata_UnavailableMembershipSource_IsDeniedWithoutWrite()
    {
        var membershipStore = new TestMembershipStore { IsUnavailable = true };
        var laboratories = new InMemoryLaboratoryRepository();
        await laboratories.AddAsync(CreateLaboratory(CourseId));
        var metadata = new TrackingMetadataRepository();
        var audit = new RecordingAccessAuditWriter();

        using var factory = CreateHost(membershipStore, laboratories, metadata, audit);
        using var client = CreateAuthenticatedClient(factory);

        using var response = await client.PostAsJsonAsync(MetadataPath, Payload());

        await AssertDeniedWithoutWriteAsync(response, metadata, audit);
        Assert.That(membershipStore.ReadCount, Is.GreaterThan(0));
    }

    private static string MetadataPath =>
        $"/api/laboratories/{LaboratoryId:D}/metadata";

    private static object Payload() => new
    {
        objective = "ACC-08 resource context",
        difficulty = 0,
        type = 0,
        tags = new[] { "acc-t07" }
    };

    private static Laboratory CreateLaboratory(Guid courseId)
    {
        var result = Laboratory.Rehydrate(
            LaboratoryId,
            courseId,
            "ACC-T07 integration laboratory",
            LabStatus.Draft,
            TeacherId,
            DateTimeOffset.UtcNow);
        Assert.That(result.IsSuccess, Is.True, $"Could not prepare test laboratory: {result.Error}");
        return result.Laboratory!;
    }

    private static HttpClient CreateAuthenticatedClient(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateCsrfClient();
        client.DefaultRequestHeaders.Add(
            "Cookie",
            $"{SessionCookie.Name}={SessionToken}");
        return client;
    }

    private static WebApplicationFactory<Program> CreateHost(
        TestMembershipStore membershipStore,
        InMemoryLaboratoryRepository laboratories,
        TrackingMetadataRepository metadata,
        RecordingAccessAuditWriter audit,
        IResourceAttributeResolver? attributes = null)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.UseSetting("ConnectionStrings:Authoring", AuthoringConnection);
                builder.UseSetting("ConnectionStrings:Membership", MembershipConnection);
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<ILaboratoryRepository>();
                    services.AddSingleton<ILaboratoryRepository>(laboratories);
                    services.RemoveAll<ILaboratoryMetadataRepository>();
                    services.AddSingleton<ILaboratoryMetadataRepository>(metadata);

                    services.RemoveAll<IMembershipStore>();
                    services.AddSingleton<IMembershipStore>(membershipStore);
                    services.RemoveAll<IDelegationStore>();
                    services.AddSingleton<IDelegationStore, EmptyDelegationStore>();

                    services.RemoveAll<ISessionManager>();
                    services.AddSingleton<ISessionManager, ValidSessionManager>();

                    services.RemoveAll<IAccessAuditWriter>();
                    services.AddSingleton<IAccessAuditWriter>(audit);
                    if (attributes is not null)
                    {
                        services.RemoveAll<IResourceAttributeResolver>();
                        services.AddSingleton<IResourceAttributeResolver>(attributes);
                    }
                });
            });
    }

    private static async Task AssertDeniedWithoutWriteAsync(
        HttpResponseMessage response,
        TrackingMetadataRepository metadata,
        RecordingAccessAuditWriter audit,
        AccessDenialReason reason = AccessDenialReason.NotPermitted)
    {
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(metadata.WriteCalls, Is.Zero);
        Assert.That(await metadata.GetByLaboratoryIdAsync(LaboratoryId), Is.Null);

        var correlationId = response.Headers.GetValues("X-Correlation-ID").Single();
        var write = audit.Writes.Single(entry => entry.Request.CorrelationId == correlationId);
        Assert.Multiple(() =>
        {
            Assert.That(write.Request.Action, Is.EqualTo(AccessActions.LabDraftManage.Id));
            Assert.That(write.Request.CorrelationId, Is.EqualTo(correlationId));
            Assert.That(write.Decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(write.Decision.DenialReason, Is.EqualTo(reason));
            Assert.That(write.Decision.CorrelationId, Is.EqualTo(correlationId));
        });
    }

    private sealed class TrackingMetadataRepository : ILaboratoryMetadataRepository
    {
        private readonly InMemoryLaboratoryMetadataRepository repository = new();
        private int writeCalls;

        public int WriteCalls => Volatile.Read(ref writeCalls);

        public Task<LaboratoryMetadata?> GetByLaboratoryIdAsync(
            Guid laboratoryId, CancellationToken cancellationToken = default) =>
            repository.GetByLaboratoryIdAsync(laboratoryId, cancellationToken);

        public Task<MetadataWriteResult> TryAddAsync(
            LaboratoryMetadata metadata, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref writeCalls);
            return repository.TryAddAsync(metadata, cancellationToken);
        }

        public Task<MetadataWriteResult> SaveAsync(
            LaboratoryMetadata metadata, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref writeCalls);
            return repository.SaveAsync(metadata, cancellationToken);
        }
    }

    private sealed class TestMembershipStore : IMembershipStore
    {
        private readonly List<CourseMember> members = [];
        private int readCount;

        public bool IsUnavailable { get; init; }
        public int ReadCount => Volatile.Read(ref readCount);

        public void Seed(Guid courseId, Guid accountId)
        {
            var enrolled = CourseMember.Enroll(
                courseId,
                accountId,
                MemberRole.Teacher,
                accountId,
                DateTimeOffset.UtcNow);
            Assert.That(enrolled.IsSuccess, Is.True, $"Test course enrollment failed: {enrolled.Error}");
            members.Add(enrolled.Value!);
        }

        public ValueTask<ReadResult<CourseMember>> FindActiveAsync(
            Guid courseId,
            Guid accountId,
            CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled<ReadResult<CourseMember>>(cancellationToken);

            Interlocked.Increment(ref readCount);
            if (IsUnavailable)
                return ValueTask.FromResult(ReadResult<CourseMember>.Unavailable);

            var activeMember = members.SingleOrDefault(member =>
                member.CourseId == courseId &&
                member.AccountId == accountId &&
                member.Status == MemberStatus.Active);
            return ValueTask.FromResult(activeMember is null
                ? ReadResult<CourseMember>.NotFound
                : ReadResult<CourseMember>.Found(activeMember));
        }

        public ValueTask<AddMemberResult> AddAsync(
            CourseMember member,
            AuditContext auditContext,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(AddMemberResult.Failed);
    }

    private sealed class EmptyDelegationStore : IDelegationStore
    {
        public ValueTask<ReadResult<CourseDelegation>> FindAsync(
            Guid courseId,
            Guid delegationId,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(ReadResult<CourseDelegation>.NotFound);

        public ValueTask<ReadResult<IReadOnlyList<CourseDelegation>>> ListForCourseAsync(
            Guid courseId,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(ReadResult<IReadOnlyList<CourseDelegation>>.Found(Array.Empty<CourseDelegation>()));

        public ValueTask<ReadResult<IReadOnlySet<string>>> ActiveActionsAsync(
            Guid courseId,
            Guid granteeId,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(ReadResult<IReadOnlySet<string>>.Found(new HashSet<string>(StringComparer.Ordinal)));

        public ValueTask<AddDelegationResult> AddAsync(
            CourseDelegation delegation,
            AuditContext auditContext,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(AddDelegationResult.Failed);

        public ValueTask<RevokeDelegationResult> RevokeAsync(
            Guid courseId,
            Guid delegationId,
            Guid revokedBy,
            DateTimeOffset now,
            AuditContext auditContext,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(RevokeDelegationResult.Failed);

        public ValueTask<ReadResult<IReadOnlyList<CourseDelegation>>> ExpiredWithoutRecordAsync(
            DateTimeOffset now,
            int maxCount,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(ReadResult<IReadOnlyList<CourseDelegation>>.Found(Array.Empty<CourseDelegation>()));

        public ValueTask<RecordExpiryResult> RecordExpiryAsync(
            Guid delegationId,
            DateTimeOffset now,
            AuditContext auditContext,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(RecordExpiryResult.Failed);
    }

    private sealed class ValidSessionManager : ISessionManager
    {
        private static readonly Guid SessionHandle =
            Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");

        public Task<ValidateSession?> ValidateAsync(
            string token,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<ValidateSession?>(
                token == SessionToken
                    ? new ValidateSession(SessionHandle, TeacherId, AuthLevel.Active)
                    : null);

        public Task<int> RevokeAllForUser(
            Guid userId,
            string reason,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<bool> RevokeSession(
            Guid ownerUserId,
            Guid sessionHandle,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<IReadOnlyList<SessionInfo>> ListForUser(
            Guid userId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SessionInfo>>(Array.Empty<SessionInfo>());
    }

    private sealed class RecordingAccessAuditWriter : IAccessAuditWriter
    {
        private readonly List<(AccessRequest Request, AccessDecision Decision)> writes = [];
        private readonly object gate = new();

        public IReadOnlyList<(AccessRequest Request, AccessDecision Decision)> Writes
        {
            get
            {
                lock (gate)
                    return writes.ToArray();
            }
        }

        public ValueTask WriteAsync(
            AccessRequest request,
            AccessDecision decision,
            CancellationToken cancellationToken = default)
        {
            lock (gate)
                writes.Add((request, decision));
            return ValueTask.CompletedTask;
        }
    }
}
