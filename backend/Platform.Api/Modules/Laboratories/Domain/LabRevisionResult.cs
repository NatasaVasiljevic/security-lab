using System.Diagnostics.CodeAnalysis;

namespace Platform.Api.Modules.Laboratories.Domain;

// Razlog zbog kog revizija nije napravljena (stabilni kodovi umesto exception-a).
public enum LabRevisionError
{
    EmptyId,
    EmptyLaboratoryId,
    NumberBelowOne
}

// Ishod pravljenja revizije: ili ispravna revizija, ili razlog odbijanja.
public sealed record LabRevisionResult
{
    private LabRevisionResult(LabRevision? revision, LabRevisionError? error)
    {
        Revision = revision;
        Error = error;
    }

    public LabRevision? Revision { get; }

    public LabRevisionError? Error { get; }

    [MemberNotNullWhen(true, nameof(Revision))]
    public bool IsSuccess => Revision is not null;

    public static LabRevisionResult Success(LabRevision revision) => new(revision, null);

    public static LabRevisionResult Failure(LabRevisionError error) => new(null, error);
}
