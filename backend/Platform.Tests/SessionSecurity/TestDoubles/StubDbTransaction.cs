using System.Data;
using System.Data.Common;

// IDN-11 TIM 09
namespace Platform.Tests.SessionSecurity.TestDoubles;

/// <summary>
/// A caller's transaction for unit tests (#485): only its identity matters, it has no connection and its
/// commit and rollback do nothing.
/// </summary>
public sealed class StubDbTransaction : DbTransaction
{
    public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;

    protected override DbConnection? DbConnection => null;

    public override void Commit()
    {
    }

    public override void Rollback()
    {
    }
}
