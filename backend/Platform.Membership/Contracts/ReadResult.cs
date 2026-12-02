using System.Diagnostics.CodeAnalysis;

namespace Platform.Membership.Contracts;

/// <summary>
/// Ishod čitanja iz izvora podataka (#323). "Ne postoji", "izvor nije dostupan" i "greška izvora"
/// su različite vrednosti, pa pad baze ne izgleda kao "nije upisan" ili "kurs ne postoji".
/// Unavailable: izvor privremeno ne radi (503). Failed: greška koja nije nedostupnost, npr.
/// 42703 UndefinedColumn (500, beleži se kao greška). Nijedan ishod nije izuzetak.
/// </summary>
public enum ReadStatus
{
    Found,
    NotFound,
    Unavailable,
    Failed
}

/// <summary>
/// Rezultat čitanja kursa, naloga ili članstva. Adapter nad bazom ne baca izuzetak:
/// grešku biblioteke (Npgsql/EF) hvata sam i vraća Unavailable ili Failed.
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

    public static ReadResult<T> Failed { get; } = new(ReadStatus.Failed, default);

    public static ReadResult<T> Found(T value) => new(ReadStatus.Found, value);
}