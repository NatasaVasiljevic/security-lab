using System.Diagnostics.CodeAnalysis;

namespace Platform.Membership.Contracts;

/// <summary>
/// Ishod čitanja iz izvora podataka (#323). "Ne postoji" i "izvor nije dostupan" su različite
/// vrednosti, pa pad baze ne izgleda kao "nije upisan" ili "kurs ne postoji".
/// </summary>
public enum ReadStatus
{
    Found,
    NotFound,
    Unavailable
}

/// <summary>
/// Rezultat čitanja kursa, naloga ili članstva. Adapter nad bazom ne baca izuzetak:
/// grešku biblioteke (Npgsql/EF) hvata sam i vraća Unavailable.
/// </summary>
public sealed class ReadResult<T> where T : notnull
{
    private ReadResult(ReadStatus status, T? value)
    {
        Status = status;
        Value = value;
    }

    public ReadStatus Status { get; }

    /// <summary>Pročitana vrednost; ima smisla samo kada je IsFound tačno.</summary>
    public T? Value { get; }

    [MemberNotNullWhen(true, nameof(Value))]
    public bool IsFound => Status == ReadStatus.Found;

    public static ReadResult<T> NotFound { get; } = new(ReadStatus.NotFound, default);

    public static ReadResult<T> Unavailable { get; } = new(ReadStatus.Unavailable, default);

    public static ReadResult<T> Found(T value) => new(ReadStatus.Found, value);
}