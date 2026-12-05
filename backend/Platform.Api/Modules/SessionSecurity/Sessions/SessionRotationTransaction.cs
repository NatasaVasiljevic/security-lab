using System.Data.Common;

// IDN-11 TIM 09
namespace Platform.Api.Modules.SessionSecurity.Sessions;

/// <summary>
/// IDN-11 (#485): the caller's transaction of the rotation that is running in this request scope, or null.
/// Only <see cref="Rotation.SensitiveChangeSessionRotation"/> sets it, and only for the duration of its call.
/// While it is set, <see cref="IdentitySessionRotationStore"/> opens and commits no transaction of its own and
/// the audit adapter writes <c>session.rotated</c> in this transaction. Every other rotation (login retirement,
/// the privilege change hook) finds it empty and keeps its own transaction and audit. The mode is chosen
/// explicitly here and never from a transaction that happens to be open on the context.
/// After a failed audit write the caller's transaction may be aborted by PostgreSQL, so
/// <see cref="HasFailedWrite"/> tells the adapters to run no further command in it; the caller rolls back on the
/// refused rotation anyway.
/// Scoped: one per request, like the PlatformIdentityDbContext it belongs to.
/// </summary>
internal sealed class SessionRotationTransaction
{
    public DbTransaction? Current { get; private set; }

    /// <summary>True after an audit write in <see cref="Current"/> was not recorded, until the scope ends.</summary>
    public bool HasFailedWrite { get; private set; }

    /// <summary>Records a failed audit write in <see cref="Current"/>; does nothing without one.</summary>
    public void MarkFailedWrite() => HasFailedWrite = Current is not null;

    /// <summary>
    /// Sets <paramref name="transaction"/> until the returned scope is disposed. Returns null, and changes
    /// nothing, when a transaction is already set: rotations in a caller's transaction do not nest.
    /// </summary>
    public Scope? Enter(DbTransaction transaction)
    {
        if (Current is not null)
        {
            return null;
        }

        Current = transaction;
        return new Scope(this);
    }

    internal sealed class Scope(SessionRotationTransaction owner) : IDisposable
    {
        public void Dispose()
        {
            owner.Current = null;
            owner.HasFailedWrite = false;
        }
    }
}
