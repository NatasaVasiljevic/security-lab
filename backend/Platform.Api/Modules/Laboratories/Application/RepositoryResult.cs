using System.Diagnostics.CodeAnalysis;

namespace Platform.Api.Modules.Laboratories.Application;

// Ishod operacije skladista laboratorija (Result pattern umesto exception-a).
// Sve implementacije ILaboratoryRepository (memorija, PostgreSQL) vracaju iste statuse
// za iste slucajeve, pa se mogu zameniti jedna drugom.
public enum RepositoryStatus
{
    Ok,
    InvalidInput,
    NotFound,
    DuplicateId,

    // Skladiste nije podeseno (npr. nema baze van Development okruzenja); nista nije procitano ni upisano.
    Unavailable
}

// Ishod operacije koja ne vraca podatak (cuvanje, izmena).
public sealed record RepositoryResult
{
    private RepositoryResult(RepositoryStatus status) => Status = status;

    public RepositoryStatus Status { get; }

    public bool IsSuccess => Status == RepositoryStatus.Ok;

    public static readonly RepositoryResult Ok = new(RepositoryStatus.Ok);
    public static readonly RepositoryResult InvalidInput = new(RepositoryStatus.InvalidInput);
    public static readonly RepositoryResult NotFound = new(RepositoryStatus.NotFound);
    public static readonly RepositoryResult DuplicateId = new(RepositoryStatus.DuplicateId);
    public static readonly RepositoryResult Unavailable = new(RepositoryStatus.Unavailable);
}

// Ishod operacije koja pri uspehu vraca podatak (npr. reviziju ili listu revizija).
public sealed record RepositoryResult<T>
{
    private RepositoryResult(RepositoryStatus status, T? value)
    {
        Status = status;
        Value = value;
    }

    public RepositoryStatus Status { get; }

    public T? Value { get; }

    [MemberNotNullWhen(true, nameof(Value))]
    public bool IsSuccess => Status == RepositoryStatus.Ok && Value is not null;

    public static RepositoryResult<T> Success(T value) => new(RepositoryStatus.Ok, value);

    public static readonly RepositoryResult<T> InvalidInput = new(RepositoryStatus.InvalidInput, default);
    public static readonly RepositoryResult<T> NotFound = new(RepositoryStatus.NotFound, default);
    public static readonly RepositoryResult<T> Unavailable = new(RepositoryStatus.Unavailable, default);
}
