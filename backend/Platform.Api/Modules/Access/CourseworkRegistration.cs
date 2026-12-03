namespace Platform.Api.Modules.Access;

public readonly record struct CourseworkRegistration(bool Enabled, string? Error = null)
{
    public static CourseworkRegistration ReadFlag(IConfiguration configuration, string key)
    {
        var raw = configuration[key];
        if (raw is null) return new(false);
        return bool.TryParse(raw, out var enabled) ? new(enabled) : new(false, $"Invalid boolean setting: {key}.");
    }
}
