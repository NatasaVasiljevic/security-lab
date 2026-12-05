using Platform.Identity.Enums.Development;

namespace Platform.Identity.Models.Development;

public sealed record SeedResult(SeedOutcome Outcome, int Added, int Updated, int PasswordsSet)
{
    public static SeedResult Failed(SeedOutcome outcome) => new(outcome, 0, 0, 0);
}
