// IDN-22 TIM 09
namespace Platform.Api.Modules.SessionSecurity.LoginHistory;

/// <summary>
/// IDN-22: body of <c>200</c> from <c>GET /api/auth/login-history</c>. The frontend (Team 09, F) is built
/// on exactly this shape; a change must be agreed first.
/// </summary>
public sealed record LoginHistoryResponse(IReadOnlyList<LoginHistoryResponseItem> Items, int Page, int PageSize);
