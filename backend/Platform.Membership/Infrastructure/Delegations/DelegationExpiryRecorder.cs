using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Contracts;

namespace Platform.Membership.Infrastructure.Delegations;

/// <summary>
/// ACC-07-8: pozadinski posao koji upisuje audit zapis course.delegation.expired kada
/// delegacija sama istekne, da bi administrator imao potpunu istoriju promena prava.
/// Radi na svakih 5 minuta i obrađuje najviše 100 delegacija po krugu. Akter je Service
/// (S11-08), sa stalnim ID-jem <see cref="DelegationAuditEvents.ExpiryServiceId"/>.
/// Dupli zapis sprečava skladište: ExpiryRecordedAt + uslovni UPDATE u istoj transakciji
/// sa audit zapisom (ACC-07-2), pa ni dva paralelna posla ne mogu upisati isti istek dvaput.
/// Istek sam po sebi ne zavisi od ovog posla: prava prestaju čim prođe ExpiresAt.
/// Result pattern (#323): skladište vraća rezultat umesto izuzetka, pa posao nema try/catch ni throw.
/// Nedostupna baza ili audit se beleže kao upozorenje, a delegacije se pokušavaju u sledećem krugu.
/// Bez ConnectionStrings:Membership (npr. API test host) posao se ne pokreće i to beleži, isto kao
/// MembershipDevelopmentSeed. Gašenje aplikacije nije greška: čekanje se završava bez izuzetka i petlja staje.
/// </summary>
internal sealed class DelegationExpiryRecorder(
    IDelegationStore store,
    TimeProvider time,
    ILogger<DelegationExpiryRecorder> logger,
    IConfiguration? configuration = null) : BackgroundService
{
    /// <summary>Razmak između dva kruga.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    /// <summary>Najviše delegacija po jednom krugu.</summary>
    public const int BatchSize = 100;

    private static readonly AuditActor Actor = AuditActor.ForService(DelegationAuditEvents.ExpiryServiceId);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Bez baze nema šta da se beleži. Provera unapred, a ne catch: Npgsql bi bez connection string-a
        // bacio InvalidOperationException, a izuzetak iz pozadinskog posla gasi ceo API (StopHost).
        if (configuration is not null
            && string.IsNullOrWhiteSpace(configuration.GetConnectionString(MembershipConnection.Name)))
        {
            logger.LogWarning(
                "Delegation expiry is not running: ConnectionStrings:{Name} is not set.", MembershipConnection.Name);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            await RecordExpiredAsync(stoppingToken);

            // SuppressThrowing: otkazano čekanje (gašenje aplikacije) ne baca izuzetak, pa ga ne treba hvatati.
            await Task.Delay(Interval, time, stoppingToken)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>
    /// Jedan krug: upisuje istek za najviše <see cref="BatchSize"/> isteklih delegacija.
    /// Vraća broj zapisa upisanih u ovom krugu. Delegacija čiji upis ne uspe (npr. audit
    /// trenutno nije dostupan) ostaje bez ExpiryRecordedAt i pokušava se u sledećem krugu.
    /// </summary>
    internal async Task<int> RecordExpiredAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var expired = await store.ExpiredWithoutRecordAsync(now, BatchSize, cancellationToken);
        if (!expired.IsFound)
        {
            // Baza nije dostupna (ili je vratila grešku): ništa se ne upisuje, sledeći krug pokušava ponovo.
            logger.Log(
                expired.Status == ReadStatus.Failed ? LogLevel.Error : LogLevel.Warning,
                "Delegation expiry: expired delegations could not be read ({Status}); the next round will retry.",
                expired.Status);
            return 0;
        }

        if (expired.Value.Count == 0)
        {
            return 0;
        }

        var context = new AuditContext(Actor, NewCorrelationId());
        var recorded = 0;
        foreach (var delegation in expired.Value)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            if (await store.RecordExpiryAsync(delegation.Id, now, context, cancellationToken)
                == RecordExpiryResult.Recorded)
            {
                recorded++;
            }
        }

        if (recorded < expired.Value.Count)
        {
            logger.LogWarning(
                "Delegation expiry: recorded {Recorded} of {Found} expired delegations; the rest will be retried.",
                recorded,
                expired.Value.Count);
        }
        else
        {
            logger.LogInformation("Delegation expiry: recorded {Recorded} expired delegations.", recorded);
        }

        return recorded;
    }

    // Isti znakovi kao u audit ugovoru: ^[A-Za-z0-9._-]{1,64}$.
    private static string NewCorrelationId() => $"delegation-expiry-{Guid.NewGuid():N}";
}
