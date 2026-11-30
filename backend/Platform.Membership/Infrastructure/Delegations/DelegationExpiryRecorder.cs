using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Audit.Contracts;
using Platform.Membership.Application;

namespace Platform.Membership.Infrastructure.Delegations;

/// <summary>
/// ACC-07-8: pozadinski posao koji upisuje audit zapis course.delegation.expired kada
/// delegacija sama istekne, da bi administrator imao potpunu istoriju promena prava.
/// Radi na svakih 5 minuta i obrađuje najviše 100 delegacija po krugu. Akter je Service
/// (S11-08), sa stalnim ID-jem <see cref="DelegationAuditEvents.ExpiryServiceId"/>.
/// Dupli zapis sprečava skladište: ExpiryRecordedAt + uslovni UPDATE u istoj transakciji
/// sa audit zapisom (ACC-07-2), pa ni dva paralelna posla ne mogu upisati isti istek dvaput.
/// Istek sam po sebi ne zavisi od ovog posla: prava prestaju čim prođe ExpiresAt.
/// </summary>
internal sealed class DelegationExpiryRecorder(
    IDelegationStore store,
    TimeProvider time,
    ILogger<DelegationExpiryRecorder> logger) : BackgroundService
{
    /// <summary>Razmak između dva kruga.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    /// <summary>Najviše delegacija po jednom krugu.</summary>
    public const int BatchSize = 100;

    private static readonly AuditActor Actor = AuditActor.ForService(DelegationAuditEvents.ExpiryServiceId);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        try
        {
            do
            {
                await RunOnceSafelyAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normalno gašenje aplikacije.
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
        if (expired.Count == 0)
        {
            return 0;
        }

        var context = new AuditContext(Actor, NewCorrelationId());
        var recorded = 0;
        foreach (var delegation in expired)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await store.RecordExpiryAsync(delegation.Id, now, context, cancellationToken))
            {
                recorded++;
            }
        }

        if (recorded < expired.Count)
        {
            logger.LogWarning(
                "Delegation expiry: recorded {Recorded} of {Found} expired delegations; the rest will be retried.",
                recorded,
                expired.Count);
        }
        else
        {
            logger.LogInformation("Delegation expiry: recorded {Recorded} expired delegations.", recorded);
        }

        return recorded;
    }

    private async Task RunOnceSafelyAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RecordExpiredAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Greška u jednom krugu (npr. baza nedostupna) ne sme da ugasi posao ni aplikaciju.
            logger.LogError(exception, "Delegation expiry: round failed; it will be retried in the next round.");
        }
    }

    // Isti znakovi kao u audit ugovoru: ^[A-Za-z0-9._-]{1,64}$.
    private static string NewCorrelationId() => $"delegation-expiry-{Guid.NewGuid():N}";
}
