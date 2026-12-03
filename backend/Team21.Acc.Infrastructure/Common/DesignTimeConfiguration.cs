namespace Team21.Acc.Infrastructure.Common;

internal static class DesignTimeConfiguration
{
    public static string? ConnectionString()
    {
        var environment = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
            ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
            ?? "Development";
        return TeamDbContextRegistration.ResolveConnectionString(
            string.Equals(environment, "Development", StringComparison.OrdinalIgnoreCase));
    }
}
