namespace Team21.Acc.Core.Interfaces;

/// <summary>
/// Provides the caller for the current request.
/// </summary>
public interface ICurrentActor
{
    /// <summary>The caller's account id, or null when nobody is signed in.</summary>
    Guid? UserId { get; }

    bool IsAuthenticated { get; }
}
