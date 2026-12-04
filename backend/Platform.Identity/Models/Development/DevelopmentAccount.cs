using Platform.Identity.Enums;

namespace Platform.Identity.Models.Development;

public sealed record DevelopmentAccount(Guid Id, string Email, AccountRole Role, AccountStatus Status);
