namespace Platform.Access.Middleware;

[AttributeUsage(
    AttributeTargets.Class | AttributeTargets.Method,
    AllowMultiple = false,
    Inherited = true)]
public sealed class RequireAccessAttribute
    : Attribute, IAccessRequirementMetadata
{
    public string Action { get; }

    public string? ResourceType { get; set; }

    public string? IdRouteParam { get; set; }

    public RequireAccessAttribute(string action) => Action = action;
}
