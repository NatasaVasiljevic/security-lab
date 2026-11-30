namespace Platform.Api.Contracts.Identity;

public sealed record ChangeStatusRequest(string? Status, string? Reason);
