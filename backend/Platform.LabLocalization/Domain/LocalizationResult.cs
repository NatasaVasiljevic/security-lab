using System.Diagnostics.CodeAnalysis;

namespace Platform.LabLocalization.Domain;

/// <summary>
/// Outcome of a LAB-07 operation (#323): either the value or a stable code from
/// <see cref="LocalizationErrorCodes"/>. Expected failures are returned, never thrown.
/// </summary>
public sealed record LocalizationResult<T> where T : class
{
    private LocalizationResult(T? value, string? error)
    {
        Value = value;
        Error = error;
    }

    public T? Value { get; }

    public string? Error { get; }

    [MemberNotNullWhen(true, nameof(Value))]
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => Value is not null;

    public static LocalizationResult<T> Success(T value) => new(value, null);

    public static LocalizationResult<T> Failure(string error) => new(null, error);
}
