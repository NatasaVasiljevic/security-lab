// IDN-11 TIM 09
namespace Platform.SessionSecurity.Domain;

/// <summary>
/// #323: outcome of an operation that has no value. A failure carries a stable code, never a
/// message with details, so it can be audited and returned without leaking anything.
/// </summary>
public sealed record Result
{
    private Result(bool isSuccess, string error)
    {
        IsSuccess = isSuccess;
        Error = error;
    }

    public bool IsSuccess { get; }

    /// <summary>A stable code of the failure; empty on success.</summary>
    public string Error { get; }

    public static Result Ok() => new(true, string.Empty);

    /// <summary>A failure without a code is reported as <see cref="ResultCodes.Unspecified"/>.</summary>
    public static Result Fail(string? error) =>
        new(false, string.IsNullOrWhiteSpace(error) ? ResultCodes.Unspecified : error);
}
