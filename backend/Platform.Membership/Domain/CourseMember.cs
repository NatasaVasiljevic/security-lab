namespace Platform.Membership.Domain;

/// <summary>
/// Jedno članstvo korisnika u kursu (ACC-02). Zapis se nikad ne briše:
/// ispis menja status, a ponovni upis pravi novi zapis.
/// </summary>
public sealed class CourseMember
{
    private CourseMember()
    {
    }

    public Guid Id { get; private set; }
    public Guid CourseId { get; private set; }
    public Guid AccountId { get; private set; }
    public MemberRole Role { get; private set; }
    public MemberStatus Status { get; private set; }
    public DateTimeOffset EnrolledAt { get; private set; }
    public Guid EnrolledBy { get; private set; }
    public DateTimeOffset? LeftAt { get; private set; }
    public Guid? LeftBy { get; private set; }

    /// <summary>
    /// Novo aktivno članstvo. Neispravan ulaz se vraća kao greška (#323), ne baca se:
    /// CourseRequired, AccountRequired, ActorRequired ili UnknownRole.
    /// </summary>
    public static MemberResult<CourseMember> Enroll(
        Guid courseId,
        Guid accountId,
        MemberRole role,
        Guid enrolledBy,
        DateTimeOffset now)
    {
        if (courseId == Guid.Empty)
        {
            return MemberResult<CourseMember>.Failure(MemberError.CourseRequired);
        }

        if (accountId == Guid.Empty)
        {
            return MemberResult<CourseMember>.Failure(MemberError.AccountRequired);
        }

        if (enrolledBy == Guid.Empty)
        {
            return MemberResult<CourseMember>.Failure(MemberError.ActorRequired);
        }

        if (!Enum.IsDefined(role))
        {
            return MemberResult<CourseMember>.Failure(MemberError.UnknownRole);
        }

        return MemberResult<CourseMember>.Success(new CourseMember
        {
            Id = Guid.NewGuid(),
            CourseId = courseId,
            AccountId = accountId,
            Role = role,
            Status = MemberStatus.Active,
            EnrolledAt = now.ToUniversalTime(),
            EnrolledBy = enrolledBy
        });
    }

    /// <summary>
    /// Ispis iz kursa. Koristi se u KT2 (ispis studenta); ovde postoji jer od njega
    /// zavisi pravilo jedinstvenosti: samo aktivan zapis blokira novi upis.
    /// Odbijen ispis (ActorRequired, NotActive) ne menja zapis.
    /// </summary>
    public MemberResult Leave(Guid leftBy, DateTimeOffset now)
    {
        if (leftBy == Guid.Empty)
        {
            return MemberResult.Failure(MemberError.ActorRequired);
        }

        if (Status != MemberStatus.Active)
        {
            return MemberResult.Failure(MemberError.NotActive);
        }

        Status = MemberStatus.Left;
        LeftAt = now.ToUniversalTime();
        LeftBy = leftBy;
        return MemberResult.Success;
    }
}