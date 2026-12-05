namespace Platform.Authoring.Application;

/// <summary>
/// Port to the laboratory catalogue (LAB). A draft is always the working copy of an existing laboratory, so Authoring
/// asks this port before it accepts a lab id. Authoring never reads LAB's tables or domain types.
/// </summary>
public interface ILaboratoryDirectory
{
    /// <summary>
    /// True only when the laboratory exists and <paramref name="actorId"/> may author drafts for it
    /// (a teacher of the laboratory's course who created it). An unknown laboratory and a laboratory the actor
    /// may not use give the same answer, so callers cannot probe which laboratories exist.
    /// </summary>
    ValueTask<bool> CanAuthorAsync(Guid actorId, Guid labId, CancellationToken ct = default);
}
