namespace Platform.Access.Middleware;

public interface IAccessRequirementMetadata
{
    string Action { get; }

    string? ResourceType { get; }

    string? IdRouteParam { get; }
}