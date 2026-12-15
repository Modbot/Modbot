using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Time;

namespace Modbot.Backups;

/// <summary>
/// Asks for Back up now. One request is remembered while one is waiting; more add nothing.
/// </summary>
public sealed class BackupTrigger
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    /// <summary>
    /// Whether the schedule is running in this process. False on a host that does not back up (a
    /// demo), where Back up now would wait for nobody.
    /// </summary>
    public bool Listening { get; internal set; }

    /// <summary>Asks the schedule to make a backup now.</summary>
    public void Request()
    {
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already asked.
        }
    }

    /// <summary>Waits for a request, or for <paramref name="timeout"/>. True when asked.</summary>
    internal Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) => _signal.WaitAsync(timeout, ct);
}

/// <summary>
/// Makes backups on the schedule, and when somebody presses Back up now.
/// </summary>
/// <remarks>
/// <para>
/// Wakes hourly like <c>StorageHistoryService</c> and asks the database whether a backup is due
/// (<see cref="BackupSchedule"/>), so a Modbot that was down at the hour catches up when it starts
/// and a timer cannot drift past a day. Back up now wakes it at once.
/// </para>
/// <para>
/// At start-up it empties the work folder: an unlocked dump left by a run that was killed must not
/// sit on the disk until the next run.
/// </para>
/// <para>
/// A failure is recorded on the run and logged, never fatal. A missed backup is a warning on
/// Health; Modbot stopping over it would be an outage on top.
/// </para>
/// </remarks>
public sealed class BackupService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    /// <summary>A moment after start-up, so the first look does not compete with the migrations' own work.</summary>
    private static readonly TimeSpan FirstLook = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly BackupTrigger _trigger;
    private readonly ILogger<BackupService> _log;

    public BackupService(IServiceScopeFactory scopes, BackupTrigger trigger, ILogger<BackupService> log)
    {
        _scopes = scopes;
        _trigger = trigger;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _trigger.Listening = true;

        await TidyAsync(stoppingToken).ConfigureAwait(false);

        var wait = FirstLook;

        while (!stoppingToken.IsCancellationRequested)
        {
            bool asked;

            try
            {
                asked = await _trigger.WaitAsync(wait, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await RunOnceAsync(manual: asked, stoppingToken).ConfigureAwait(false);
            wait = Interval;
        }
    }

    /// <summary>One look: a backup when one was asked for, or when the schedule says it is due.</summary>
    internal async Task RunOnceAsync(bool manual, CancellationToken ct)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ModbotContext>();
            var clock = scope.ServiceProvider.GetRequiredService<IModbotClock>();

            if (!manual && !await IsDueAsync(db, clock.UtcNow, ct).ConfigureAwait(false))
                return;

            await scope.ServiceProvider.GetRequiredService<BackupRunner>().RunAsync(manual, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutting down; the run itself recorded that it was stopped.
        }
        catch (Exception e)
        {
            _log.LogError(e, "Checking whether a backup is due failed. It will be tried again in an hour.");
        }
    }

    /// <summary>Whether backups are on and the schedule says one is due.</summary>
    internal static async Task<bool> IsDueAsync(ModbotContext db, DateTimeOffset now, CancellationToken ct)
    {
        var settings = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct).ConfigureAwait(false);

        if (settings is not { BackupsOn: true, BackupsRecoveryPublicKey: not null })
            return false;

        var lastGood = await db.BackupRuns.AsNoTracking()
            .Where(r => r.Outcome == BackupOutcomes.Ok)
            .MaxAsync(r => (DateTimeOffset?)r.StartedAt, ct).ConfigureAwait(false);

        var lastFailed = await db.BackupRuns.AsNoTracking()
            .Where(r => r.Outcome == BackupOutcomes.Failed)
            .MaxAsync(r => (DateTimeOffset?)r.StartedAt, ct).ConfigureAwait(false);

        return BackupSchedule.IsDue(now, settings.BackupsEvery, settings.BackupsAtHour, lastGood, lastFailed);
    }

    /// <summary>What a killed run can leave behind, tidied before the first look.</summary>
    private async Task TidyAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<BackupRunner>().TidyAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.LogWarning(e, "Tidying up after earlier backups failed.");
        }
    }
}
