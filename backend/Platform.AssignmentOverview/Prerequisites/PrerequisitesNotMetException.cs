namespace Platform.AssignmentOverview.Prerequisites;
 
// ASN-07 TIM 16
// Baca se kad student pokusa da pokrene vezbu ciji preduslovi nisu ispunjeni.
// Planirano: API sloj ce ga pretvoriti u 403 sa kodom (endpoint jos ne postoji). Poruka je bez ID-jeva.
public sealed class PrerequisitesNotMetException : Exception
{
    public PrerequisitesNotMetException(
        string reasonCode,
        IReadOnlyList<Guid> missingAssignmentIds)
        : base("Prerequisites are not met.")
    {
        ReasonCode = reasonCode;
        MissingAssignmentIds = missingAssignmentIds;
    }
 
    public string ReasonCode { get; }
 
    public IReadOnlyList<Guid> MissingAssignmentIds { get; }
}