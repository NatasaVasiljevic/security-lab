// IDN-22 TIM 09
namespace Platform.Audit.Contracts;

/// <summary>
/// IDN-22 / #323: result of <see cref="IAccountLoginEventReader.ReadAsync"/>. A broken contract is a value
/// (<see cref="AccountLoginEventReadStatus.Invalid"/>), never an error raised to the caller. Database
/// failures are not handled by the reader; they reach the host, which answers 500 without content.
/// </summary>
public sealed record AccountLoginEventReadResult
{
    private AccountLoginEventReadResult(AccountLoginEventReadStatus status, IReadOnlyList<AccountLoginEvent> events)
    {
        Status = status;
        Events = events;
    }

    public AccountLoginEventReadStatus Status { get; }

    /// <summary>The page, newest first. Always empty unless <see cref="Status"/> is <c>Ok</c>.</summary>
    public IReadOnlyList<AccountLoginEvent> Events { get; }

    /// <summary>The arguments break the contract; nothing was read.</summary>
    public static AccountLoginEventReadResult Invalid { get; } =
        new(AccountLoginEventReadStatus.Invalid, []);

    /// <summary>A completed read. A missing list gives <see cref="Invalid"/> (fail-closed).</summary>
    public static AccountLoginEventReadResult Ok(IReadOnlyList<AccountLoginEvent>? events) =>
        events is null ? Invalid : new(AccountLoginEventReadStatus.Ok, events);
}

public enum AccountLoginEventReadStatus
{
    /// <summary>The read ran; <see cref="AccountLoginEventReadResult.Events"/> may be empty.</summary>
    Ok,

    /// <summary>
    /// Empty account, page size not positive, negative skip or a start after the end; nothing was read.
    /// </summary>
    Invalid
}
