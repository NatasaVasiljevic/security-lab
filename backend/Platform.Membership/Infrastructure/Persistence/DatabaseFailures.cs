using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace Platform.Membership.Infrastructure.Persistence;

/// <summary>
/// Jedino mesto koje odlučuje da li je izuzetak biblioteke pad baze (#323). Koriste ga adapteri
/// nad bazom (EfMembershipStore, IdentityAccountStatusReader u Platform.Api), da bi grešku
/// pretvorili u ReadStatus.Unavailable / AddMemberResult.Unavailable.
/// </summary>
public static class DatabaseFailures
{
    /// <summary>
    /// Greška baze, i kada je EF umota u InvalidOperationException (prolazna greška tokom
    /// SaveChanges postaje InvalidOperationException -> DbUpdateException -> NpgsqlException).
    /// Isto kao IsDatabaseFailure u Identity modulu: programska greška i otkazivanje se ne skrivaju.
    /// </summary>
    public static bool IsDatabaseFailure(Exception exception) =>
        exception is DbException or DbUpdateException or TimeoutException
            or InvalidOperationException { InnerException: DbException or DbUpdateException or TimeoutException };
}