using Platform.Access.Domain.Models;

namespace Platform.Access.Contracts;

public interface IResourceDecisionScope
{
    IDisposable? BeginDecision(ResourceRef? resource);
}
