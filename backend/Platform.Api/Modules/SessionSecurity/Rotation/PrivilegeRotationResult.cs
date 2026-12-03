// IDN-11 TIM 09
namespace Platform.Api.Modules.SessionSecurity.Rotation;

/// <summary>
/// IDN-11: outcome of a privilege-change rotation. No token leaves this type (AUD-03); the
/// caller only needs to know whether the cookie was replaced and the stable outcome code.
/// </summary>
public sealed record PrivilegeRotationResult(bool Rotated, string Code);
