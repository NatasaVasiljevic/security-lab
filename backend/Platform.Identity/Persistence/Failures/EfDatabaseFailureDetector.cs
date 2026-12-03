using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Platform.Identity.Interfaces.Failures;

namespace Platform.Identity.Persistence.Failures;

/// <summary>
/// <see cref="IDatabaseFailureDetector"/> for EF Core over ADO.NET (Npgsql): a <see cref="DbException"/>, a
/// <see cref="DbUpdateException"/>, or an <see cref="InvalidOperationException"/> whose direct inner exception is one
/// of those two. Any other exception, including a plain InvalidOperationException, is not a database failure.
/// </summary>
public sealed class EfDatabaseFailureDetector : IDatabaseFailureDetector
{
    public bool IsDatabaseFailure(Exception exception) =>
        exception is DbException
            or DbUpdateException
            or InvalidOperationException
            {
                InnerException: DbException or DbUpdateException
            };
}