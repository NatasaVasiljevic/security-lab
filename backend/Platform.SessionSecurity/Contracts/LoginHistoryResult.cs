using Platform.SessionSecurity.Domain;

// IDN-22 TIM 09
namespace Platform.SessionSecurity.Contracts;

/// <summary>
/// IDN-22: outcome of a personal login history search. A valid filter without matches is a
/// success with an empty list, not an error.
/// </summary>
public sealed record LoginHistoryResult
{
    private LoginHistoryResult(
        bool succeeded, string code, IReadOnlyList<LoginHistoryItem> items, int page, int pageSize)
    {
        Succeeded = succeeded;
        Code = code;
        Items = items;
        Page = page;
        PageSize = pageSize;
    }

    public bool Succeeded { get; }

    /// <summary>One of <see cref="LoginHistoryCodes"/>.</summary>
    public string Code { get; }

    public IReadOnlyList<LoginHistoryItem> Items { get; }

    public int Page { get; }

    public int PageSize { get; }

    /// <summary>A success without a list is impossible, so it is reported as an invalid request (fail-closed).</summary>
    public static LoginHistoryResult Ok(IReadOnlyList<LoginHistoryItem>? items, int page, int pageSize) =>
        items is null
            ? Rejected(LoginHistoryCodes.InvalidRequest)
            : new(true, LoginHistoryCodes.Ok, items, page, pageSize);

    /// <summary>A missing code or the success code is reported as an invalid request (fail-closed).</summary>
    public static LoginHistoryResult Rejected(string? code) =>
        string.IsNullOrWhiteSpace(code) || code == LoginHistoryCodes.Ok
            ? new(false, LoginHistoryCodes.InvalidRequest, [], 0, 0)
            : new(false, code, [], 0, 0);
}
