using System.Diagnostics.CodeAnalysis;

// IDN-11 TIM 09
namespace Platform.SessionSecurity.Domain;

/// <summary>
/// #323: outcome of an operation that returns a value on success and a stable code on failure.
/// A success always has a value, so a missing value is reported as a failure.
/// </summary>
public sealed record Result<T>
{
    private Result(bool isSuccess, T? value, string error)
    {
        IsSuccess = isSuccess;
        Value = value;
        Error = error;
    }

    [MemberNotNullWhen(true, nameof(Value))]
    public bool IsSuccess { get; }

    public T? Value { get; }

    /// <summary>A stable code of the failure; empty on success.</summary>
    public string Error { get; }

    public static Result<T> Ok(T? value) =>
        value is null ? Fail(ResultCodes.Unspecified) : new(true, value, string.Empty);

    /// <summary>A failure without a code is reported as <see cref="ResultCodes.Unspecified"/>.</summary>
    public static Result<T> Fail(string? error) =>
        new(false, default, string.IsNullOrWhiteSpace(error) ? ResultCodes.Unspecified : error);
}
