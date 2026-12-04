// IDN-11 TIM 09
namespace Platform.SessionSecurity.Contracts;

/// <summary>IDN-11: result of one atomic <see cref="ISessionRotationStore.RotateAsync"/> call.</summary>
public enum SessionRotationStoreStatus
{
    /// <summary>
    /// The old session was revoked and the replacement stored as pending activation, in one step.
    /// </summary>
    Rotated = 0,

    /// <summary>
    /// No session has the given token hash, or the session is still pending activation. Nothing
    /// was changed.
    /// </summary>
    NotFound = 1,

    /// <summary>
    /// The old session was already revoked, also by a concurrent rotation. Nothing was changed.
    /// </summary>
    AlreadyRevoked = 2,

    /// <summary>
    /// The old session reached its absolute expiry. Nothing was changed: no replacement was
    /// stored and the old session was left as it was.
    /// </summary>
    Expired = 3,

    /// <summary>
    /// The replacement breaks a precondition of <see cref="ISessionRotationStore.RotateAsync"/>
    /// (another chain or absolute expiry, not pending, revoked, or a token hash that is malformed or
    /// already used). A programming error of the caller; nothing was changed (#323).
    /// </summary>
    InvalidReplacement = 4,

    /// <summary>The call was cancelled before anything was changed (#323).</summary>
    Cancelled = 5
}
