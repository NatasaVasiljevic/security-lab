using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Platform.Identity.Enums;

namespace Platform.Identity.Options.Mfa;

/// <summary>US-19: roles that must use MFA, read from configuration and validated at startup.</summary>
public sealed class MfaPolicyOptions
{
    public const string Section = "Identity:Mfa";

    public List<string> RequiredForRoles { get; set; } = [];
}

public sealed class MfaPolicyOptionsValidator : IValidateOptions<MfaPolicyOptions>
{
    private readonly IHostEnvironment _environment;
    private readonly IConfiguration _configuration;

    public MfaPolicyOptionsValidator(IHostEnvironment environment, IConfiguration configuration)
    {
        _environment = environment;
        _configuration = configuration;
    }

    public ValidateOptionsResult Validate(string? name, MfaPolicyOptions options)
    {
        var known = Enum.GetNames<AccountRole>();

        var errors = options.RequiredForRoles
            .Where(role => !string.IsNullOrWhiteSpace(role))
            .Where(role => !known.Contains(role, StringComparer.Ordinal))
            .Select(role =>
                $"{MfaPolicyOptions.Section}:RequiredForRoles sadrži nepoznatu ulogu '{role}'. " +
                $"Dozvoljene su: {string.Join(", ", known)}.")
            .ToList();

        var rolesSection = _configuration.GetSection(
            $"{MfaPolicyOptions.Section}:{nameof(MfaPolicyOptions.RequiredForRoles)}");
        if (!_environment.IsDevelopment() &&
            rolesSection.Value is null &&
            !rolesSection.GetChildren().Any())
        {
            errors.Add(
                $"{MfaPolicyOptions.Section}:RequiredForRoles mora biti podešen van Development okruženja. " +
                "Postavite eksplicitnu listu uloga ili praznu vrednost ako nijedna uloga ne zahteva MFA.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
