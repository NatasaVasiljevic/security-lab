
namespace Platform.Membership.Domain;

/// <summary>
/// Privremena delegirana dozvola (ACC-07): nastavnik kursa daje asistentu jednu nastavničku
/// radnju u tom kursu, do određenog trenutka. Zapis se nikad ne briše: opoziv upisuje ko i kada,
/// a istek se vidi iz ExpiresAt. Tako uvek postoji zapis o promeni prava.
/// Result pattern (#323): neispravan ulaz i nedozvoljena promena vraćaju MemberError, ne bacaju se,
/// a odbijena promena ne menja zapis.
/// </summary>
public sealed class CourseDelegation
{
    public const int MaxActionLength = 64;

    private CourseDelegation()
    {
    }

    public Guid Id { get; private set; }
    public Guid CourseId { get; private set; }
    public Guid GranteeId { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public Guid GrantedBy { get; private set; }
    public DateTimeOffset GrantedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public Guid? RevokedBy { get; private set; }

    /// <summary>ACC-07-8: kada je istek upisan u audit (pozadinski posao). Null dok se ne upiše.</summary>
    public DateTimeOffset? ExpiryRecordedAt { get; private set; }

    /// <summary>
    /// Nova delegacija. Neispravan ulaz se vraća kao greška (#323), ne baca se:
    /// CourseRequired, AccountRequired, ActorRequired, SelfDelegation, ActionRequired ili ExpiryNotInFuture.
    /// </summary>
    public static MemberResult<CourseDelegation> Grant(
        Guid courseId,
        Guid granteeId,
        string? action,
        Guid grantedBy,
        DateTimeOffset now,
        DateTimeOffset expiresAt)
    {
        if (courseId == Guid.Empty)
        {
            return MemberResult<CourseDelegation>.Failure(MemberError.CourseRequired);
        }

        if (granteeId == Guid.Empty)
        {
            return MemberResult<CourseDelegation>.Failure(MemberError.AccountRequired);
        }

        if (grantedBy == Guid.Empty)
        {
            return MemberResult<CourseDelegation>.Failure(MemberError.ActorRequired);
        }

        if (granteeId == grantedBy)
        {
            return MemberResult<CourseDelegation>.Failure(MemberError.SelfDelegation);
        }

        if (string.IsNullOrWhiteSpace(action) || action.Length > MaxActionLength)
        {
            return MemberResult<CourseDelegation>.Failure(MemberError.ActionRequired);
        }

        var grantedAt = now.ToUniversalTime();
        var expires = expiresAt.ToUniversalTime();

        if (expires <= grantedAt)
        {
            return MemberResult<CourseDelegation>.Failure(MemberError.ExpiryNotInFuture);
        }

        return MemberResult<CourseDelegation>.Success(new CourseDelegation
        {
            Id = Guid.NewGuid(),
            CourseId = courseId,
            GranteeId = granteeId,
            Action = action,
            GrantedBy = grantedBy,
            GrantedAt = grantedAt,
            ExpiresAt = expires
        });
    }

    public DelegationState StateAt(DateTimeOffset now)
    {
        if (RevokedAt is not null)
        {
            return DelegationState.Revoked;
        }

        // Zabeležen istek je konačan i kad je "now" pročitan ranije (review #441, tačka 4):
        // tako opoziv i zapis o isteku ne mogu oba da uspeju i oba da odu u audit.
        return ExpiryRecordedAt is not null || now >= ExpiresAt
            ? DelegationState.Expired
            : DelegationState.Active;
    }

    public bool IsActiveAt(DateTimeOffset now) =>
        StateAt(now) == DelegationState.Active;

    /// <summary>
    /// Da li delegacija u trenutku now daje radnju (provera pristupa). Pored IsActiveAt ima i donju
    /// granicu GrantedAt &lt;= now (review #441, tačka 4), za slučaj da se satovi servera razlikuju.
    /// Opoziv namerno koristi IsActiveAt, da bi nastavnik mogao da opozove i delegaciju koja još nije počela.
    /// </summary>
    public bool GrantsAccessAt(DateTimeOffset now) =>
        GrantedAt <= now && IsActiveAt(now);

    /// <summary>
    /// Opoziv pre isteka. Zapis ostaje, uz to ko je i kada opozvao.
    /// Odbijen opoziv (ActorRequired, NotActive) ne menja zapis.
    /// </summary>
    public MemberResult Revoke(Guid revokedBy, DateTimeOffset now)
    {
        if (revokedBy == Guid.Empty)
        {
            return MemberResult.Failure(MemberError.ActorRequired);
        }

        if (!IsActiveAt(now))
        {
            return MemberResult.Failure(MemberError.NotActive);
        }

        RevokedAt = now.ToUniversalTime();
        RevokedBy = revokedBy;
        return MemberResult.Success;
    }

    /// <summary>
    /// ACC-07-8: beleži da je istek već upisan u audit, da se isti istek ne bi beležio dvaput.
    /// Važi samo za isteklu (ne opozvanu) delegaciju: NotExpired ili ExpiryAlreadyRecorded inače (#323).
    /// </summary>
    public MemberResult MarkExpiryRecorded(DateTimeOffset now)
    {
        if (StateAt(now) != DelegationState.Expired)
        {
            return MemberResult.Failure(MemberError.NotExpired);
        }

        if (ExpiryRecordedAt is not null)
        {
            return MemberResult.Failure(MemberError.ExpiryAlreadyRecorded);
        }

        ExpiryRecordedAt = now.ToUniversalTime();
        return MemberResult.Success;
    }
}
