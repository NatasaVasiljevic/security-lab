using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Platform.Membership.Infrastructure.Persistence;

/// <summary>
/// Jedino mesto koje klasifikuje izuzetke biblioteke za bazu (#323). Adapteri nad bazom
/// (EfMembershipStore, IdentityAccountStatusReader u Platform.Api) hvataju svaku grešku baze
/// (IsDatabaseError) i vraćaju rezultat: Unavailable za nedostupnost (IsUnavailable), Failed za
/// ostalo. Tako nijedan izuzetak baze ne izlazi iz našeg koda, a programski defekt (npr. 42703)
/// ostaje vidljiv kao 500 i greška u log-u, a ne kao 503.
/// </summary>
public static class DatabaseFailures
{
    /// <summary>
    /// Izuzetak koji dolazi iz baze (Npgsql/EF), i kada ga EF umota u DbUpdateException ili
    /// InvalidOperationException. Programska greška u našem kodu i otkazivanje nisu greške baze.
    /// </summary>
    public static bool IsDatabaseError(Exception exception) => exception switch
    {
        DbException or TimeoutException => true,
        DbUpdateException => true,
        InvalidOperationException { InnerException: { } inner } => IsDatabaseError(inner),
        _ => false
    };

    /// <summary>
    /// Nedostupnost baze, ista klasifikacija kao ACC-01 (Tim 21, CourseService.IsDependencyUnavailable),
    /// jer posle integracije zaključavanje kursa i upis idu u istoj transakciji:
    /// prolazne greške (Npgsql IsTransient, timeout), operativna nedostupnost (42501 nema prava,
    /// 3D000 baza ne postoji, 3F000 šema ne postoji) i nepoznat ishod (08007, 40003).
    /// </summary>
    public static bool IsUnavailable(Exception exception) => exception switch
    {
        TimeoutException => true,
        PostgresException postgres => postgres.IsTransient || postgres.SqlState is
            PostgresErrorCodes.InsufficientPrivilege or PostgresErrorCodes.InvalidCatalogName or
            PostgresErrorCodes.InvalidSchemaName or PostgresErrorCodes.TransactionResolutionUnknown or
            PostgresErrorCodes.StatementCompletionUnknown,
        NpgsqlException npgsql => npgsql.IsTransient,
        DbUpdateConcurrencyException => false,
        DbUpdateException { InnerException: { } inner } => IsUnavailable(inner),
        InvalidOperationException { InnerException: { } inner } => IsUnavailable(inner),
        _ => false
    };
}
