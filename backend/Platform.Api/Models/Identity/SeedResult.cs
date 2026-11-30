namespace Platform.Api.Models.Identity;

public sealed record SeedResult(
    int Added,
    int Updated,
    int PasswordsSet,
    SeedOutcome Outcome = SeedOutcome.Seeded)
{
    public static SeedResult Failed(SeedOutcome outcome) => new(0, 0, 0, outcome);
}
