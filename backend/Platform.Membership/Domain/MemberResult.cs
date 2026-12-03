using System.Diagnostics.CodeAnalysis;

namespace Platform.Membership.Domain;

/// <summary>
/// Ishod domenske operacije bez povratne vrednosti (npr. ispis iz kursa).
/// Očekivana greška se vraća kao <see cref="MemberError"/>, ne baca se (#323).
/// </summary>
public sealed class MemberResult
{
    private MemberResult(MemberError? error) => Error = error;

    public MemberError? Error { get; }

    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => Error is null;

    public static MemberResult Success { get; } = new(null);

    public static MemberResult Failure(MemberError error) => new(error);
}

/// <summary>
/// Ishod domenske operacije koja pravi vrednost (npr. upis u kurs): vrednost ili <see cref="MemberError"/>.
/// </summary>
public sealed class MemberResult<T> where T : class
{
    private MemberResult(T? value, MemberError? error) => (Value, Error) = (value, error);

    public T? Value { get; }

    public MemberError? Error { get; }

    [MemberNotNullWhen(true, nameof(Value))]
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => Value is not null;

    public static MemberResult<T> Success(T value) => new(value, null);

    public static MemberResult<T> Failure(MemberError error) => new(null, error);
}
