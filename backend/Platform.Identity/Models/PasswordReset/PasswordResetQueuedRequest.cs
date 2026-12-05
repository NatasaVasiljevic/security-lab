namespace Platform.Identity.Models.PasswordReset;

internal sealed record PasswordResetQueuedRequest(
    string NormalizedEmail,
    long EnqueuedTimestamp);