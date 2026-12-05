using Platform.Authoring.Application;

namespace Platform.Authoring.Tests.Fakes;

/// <summary>
/// Test double for LAB. <see cref="AllowAll"/> accepts every laboratory; <see cref="Empty"/> knows none until
/// <see cref="Allow"/> adds a (actor, laboratory) pair. It counts calls so tests can prove it was not asked.
/// </summary>
public sealed class FakeLaboratoryDirectory : ILaboratoryDirectory
{
    private readonly bool _allowAll;
    private readonly HashSet<(Guid Actor, Guid Lab)> _allowed = new();

    private FakeLaboratoryDirectory(bool allowAll) => _allowAll = allowAll;

    public int Calls { get; private set; }

    public static FakeLaboratoryDirectory AllowAll() => new(true);

    public static FakeLaboratoryDirectory Empty() => new(false);

    public FakeLaboratoryDirectory Allow(Guid actorId, Guid labId)
    {
        _allowed.Add((actorId, labId));
        return this;
    }

    public ValueTask<bool> CanAuthorAsync(Guid actorId, Guid labId, CancellationToken ct = default)
    {
        Calls++;
        return ValueTask.FromResult(_allowAll || _allowed.Contains((actorId, labId)));
    }
}
