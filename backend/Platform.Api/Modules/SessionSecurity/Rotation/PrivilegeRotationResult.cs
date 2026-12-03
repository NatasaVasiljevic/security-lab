// IDN-11 TIM 09
namespace Platform.Api.Modules.SessionSecurity.Rotation;

/// <summary>
/// IDN-11: outcome of a privilege-change rotation. No token leaves this type (AUD-03); the
/// caller only needs to know whether the cookie was replaced. <see cref="Code"/> is one of
/// <c>SessionRotationCodes</c> and stays on the server: every refusal gets the same generic answer.
/// </summary>
internal sealed record PrivilegeRotationResult(bool Rotated, string Code);
