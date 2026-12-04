namespace Platform.AssignmentPrerequisites.Domain;

// ASN-07: veza "zadatak AssignmentId zahteva prethodno urađen RequiredAssignmentId" u jednom kursu.
// Pravi se samo kroz Create, pa neispravan objekat ne može da postoji, a neispravan unos ne baca izuzetak.
public sealed class AssignmentPrerequisite
{
    private AssignmentPrerequisite(
        string courseId,
        Guid assignmentId,
        Guid requiredAssignmentId,
        CompletionRequirement completionRequirement,
        string createdById,
        DateTimeOffset createdAtUtc)
    {
        CourseId = courseId;
        AssignmentId = assignmentId;
        RequiredAssignmentId = requiredAssignmentId;
        CompletionRequirement = completionRequirement;
        CreatedById = createdById;
        CreatedAtUtc = createdAtUtc.ToUniversalTime();
    }

    public string CourseId { get; }

    public Guid AssignmentId { get; }

    public Guid RequiredAssignmentId { get; }

    public CompletionRequirement CompletionRequirement { get; }

    public string CreatedById { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public static PrerequisiteResult Create(
        string? courseId,
        Guid assignmentId,
        Guid requiredAssignmentId,
        CompletionRequirement completionRequirement,
        string? createdById,
        DateTimeOffset createdAtUtc)
    {
        PrerequisiteError? error = Validate(
            courseId, assignmentId, requiredAssignmentId, completionRequirement, createdById);

        if (error is not null)
        {
            return PrerequisiteResult.Failure(error.Value);
        }

        return PrerequisiteResult.Success(new AssignmentPrerequisite(
            courseId!, assignmentId, requiredAssignmentId, completionRequirement, createdById!, createdAtUtc));
    }

    // Samo za čitanje iz naše baze: red je pri upisu prošao Create, a baza ga dodatno čuva
    // CHECK ograničenjima (format kursa, nije sam sebi preduslov, uslov 1 ili 2).
    internal static AssignmentPrerequisite Restore(
        string courseId,
        Guid assignmentId,
        Guid requiredAssignmentId,
        CompletionRequirement completionRequirement,
        string createdById,
        DateTimeOffset createdAtUtc) =>
        new(courseId, assignmentId, requiredAssignmentId, completionRequirement, createdById, createdAtUtc);

    public bool IsSameRelation(AssignmentPrerequisite other) =>
        AssignmentId == other.AssignmentId &&
        RequiredAssignmentId == other.RequiredAssignmentId;

    private static PrerequisiteError? Validate(
        string? courseId,
        Guid assignmentId,
        Guid requiredAssignmentId,
        CompletionRequirement completionRequirement,
        string? createdById)
    {
        if (!Identifiers.IsValidCourseId(courseId))
        {
            return PrerequisiteError.InvalidCourseId;
        }

        if (assignmentId == Guid.Empty)
        {
            return PrerequisiteError.MissingAssignmentId;
        }

        if (requiredAssignmentId == Guid.Empty)
        {
            return PrerequisiteError.MissingRequiredAssignmentId;
        }

        if (assignmentId == requiredAssignmentId)
        {
            return PrerequisiteError.SelfReference;
        }

        if (!Enum.IsDefined(completionRequirement))
        {
            return PrerequisiteError.UnknownCompletionRequirement;
        }

        if (!Identifiers.IsValidPrincipalId(createdById))
        {
            return PrerequisiteError.InvalidCreatorId;
        }

        return null;
    }
}
