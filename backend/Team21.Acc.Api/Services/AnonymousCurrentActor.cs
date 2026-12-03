using Team21.Acc.Core.Interfaces;

namespace Team21.Acc.Api.Services;

/// <summary>
/// Fail-closed module default until the host supplies a session actor.
/// </summary>
public sealed class AnonymousCurrentActor : ICurrentActor
{
    public Guid? UserId => null;

    public bool IsAuthenticated => false;
}
