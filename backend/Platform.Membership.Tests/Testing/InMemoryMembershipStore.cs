using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;

namespace Platform.Membership.Tests.Testing;

/// <summary>
/// Test dvojnik skladišta. Oponaša pravilo iz baze: najviše jedno aktivno članstvo
/// po (kurs, korisnik). Pravo pravilo u PostgreSQL-u proverava MembershipPostgresTests,
/// a nedostupnu bazu MembershipUnavailableDatabaseTests (pravi EfMembershipStore, bez izuzetaka iz testa).
/// </summary>
internal sealed class InMemoryMembershipStore : IMembershipStore
{
    private readonly object gate = new();
    private readonly List<CourseMember> members = [];

    /// <summary>Simulira da je drugi zahtev upisao istog korisnika između provere i upisa.</summary>
    public bool SimulateConcurrentInsert { get; set; }

    /// <summary>Simulira da Audit nije mogao da sačuva zapis.</summary>
    public bool SimulateAuditFailure { get; set; }

    public AddMemberResult? ForcedAddResult { get; init; }

    /// <summary>Simulira nedostupnu bazu: čitanje vraća Unavailable, kao EfMembershipStore kad baza ne radi.</summary>
    public bool SimulateUnavailable { get; set; }

    /// <summary>Simulira grešku baze koja nije nedostupnost (npr. 42703): čitanje vraća Failed.</summary>
    public bool SimulateFailure { get; set; }

    /// <summary>Audit podaci (akter, korelacioni ID) za svaki uspešan upis.</summary>
    public List<AuditContext> AuditContexts { get; } = [];

    public IReadOnlyList<CourseMember> All
    {
        get
        {
            lock (gate)
            {
                return members.ToList();
            }
        }
    }

    public ValueTask<ReadResult<CourseMember>> FindActiveAsync(
        Guid courseId,
        Guid accountId,
        CancellationToken cancellationToken = default)
    {
        if (SimulateUnavailable)
        {
            return ValueTask.FromResult(ReadResult<CourseMember>.Unavailable);
        }

        if (SimulateFailure)
        {
            return ValueTask.FromResult(ReadResult<CourseMember>.Failed);
        }

        lock (gate)
        {
            var member = members.SingleOrDefault(m =>
                m.CourseId == courseId && m.AccountId == accountId && m.Status == MemberStatus.Active);
            return ValueTask.FromResult(member is null
                ? ReadResult<CourseMember>.NotFound
                : ReadResult<CourseMember>.Found(member));
        }
    }

    public ValueTask<AddMemberResult> AddAsync(
        CourseMember? member,
        AuditContext? auditContext,
        CancellationToken cancellationToken = default)
    {
        if (member is null || auditContext is null)
            return ValueTask.FromResult(AddMemberResult.Unavailable);

        if (ForcedAddResult is { } result)
            return ValueTask.FromResult(result);

        lock (gate)
        {
            if (SimulateConcurrentInsert)
            {
                return ValueTask.FromResult(AddMemberResult.AlreadyActive);
            }

            var duplicate = member.Status == MemberStatus.Active && members.Any(m =>
                m.CourseId == member.CourseId
                && m.AccountId == member.AccountId
                && m.Status == MemberStatus.Active);

            if (duplicate)
            {
                return ValueTask.FromResult(AddMemberResult.AlreadyActive);
            }

            // Kao u pravoj bazi: bez audit zapisa nema upisa.
            if (SimulateAuditFailure)
            {
                return ValueTask.FromResult(AddMemberResult.AuditUnavailable);
            }

            members.Add(member);
            AuditContexts.Add(auditContext);
            return ValueTask.FromResult(AddMemberResult.Added);
        }
    }

    public void Seed(Guid courseId, Guid accountId, MemberRole role)
    {
        var enrolled = CourseMember.Enroll(courseId, accountId, role, accountId, DateTimeOffset.UtcNow);
        Assert.That(enrolled.IsSuccess, Is.True, $"Probni upis nije ispravan: {enrolled.Error}");

        lock (gate)
        {
            members.Add(enrolled.Value!);
        }
    }
}
