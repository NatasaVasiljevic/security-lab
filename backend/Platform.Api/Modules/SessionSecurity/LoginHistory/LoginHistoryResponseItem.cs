// IDN-22 TIM 09
namespace Platform.Api.Modules.SessionSecurity.LoginHistory;

/// <summary>
/// IDN-22: one login in the response. Allowlist: no user id, token, session handle, failure reason or full
/// address (AUD-03, AUD-19). <see cref="OccurredAt"/> is a UTC <see cref="DateTime"/>, so it is serialized
/// with the <c>Z</c> suffix.
/// </summary>
public sealed record LoginHistoryResponseItem(DateTime OccurredAt, bool Succeeded, string MaskedSourceAddress);
