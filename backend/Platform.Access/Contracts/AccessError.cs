using Platform.Access.Domain.Enums;

namespace Platform.Access.Contracts;

public sealed record AccessError(AccessErrorCode Code, string Message);
