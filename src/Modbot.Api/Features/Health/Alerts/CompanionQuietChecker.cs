using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Features.Companion.Devices;
using Modbot.Api.Features.Companion.HealthReports;
using Modbot.Core.Calendar;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Notifications;
using Modbot.Core.Time;
using Modbot.Core.Users;

namespace Modbot.Api.Features.Health.Alerts;

/// <summary>What one pass of the companion checker did.</summary>
/// <param name="Quiet">The people whose companion was found quiet and told about.</param>
/// <param name="Back">The people whose companion was heard from again and told about.</param>
public sealed record CompanionQuietRun(IReadOnlyList<string> Quiet, IReadOnlyList<string> Back);

/// <summary>
/// Tells the health alert recipients when a paired companion stops reporting while an event is on,
/// and once more when it is back.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Its own class, not a check of <see cref="HealthAlertChecker"/>.</strong> A check there is
/// a fixed name that an operator switches on; this is one notice per companion, and nobody
/// switches a companion on (companion health design, owner's answer 2, 2026-12-05). It runs in the
/// same five-minute pass and goes to the same recipients, with the same quiet time.
/// </para>
/// <para>
/// <strong>Who is expected.</strong> Every companion that is not revoked, whose owner may still use
/// it, and that was heard from in the last seven days. One heard from eight days ago is not
/// counted: that PC is not coming.
/// </para>
/// <para>
/// <strong>Quiet</strong> is no report for more than fifteen minutes, and only while an event is on:
/// from ten minutes before an occurrence starts until it ends, read by the calendar's own repeat
/// code. A companion whose last report said it was paused, turned off or closing is not quiet.
/// Time is the server's own clock, taken from the newest report, never the companion's.
/// </para>
/// <para>
/// <strong>Said once each way.</strong> The state is on the companion's health row
/// (<see cref="CompanionHealthRecord.QuietToldAt"/>), so a restart does not repeat it. A companion
/// that went quiet and never came back stays told and is not told again until it has been heard.
/// With nobody chosen to hear, nothing is raised and nothing is marked, so the first notice goes
/// out once somebody is.
/// </para>
/// </remarks>
public sealed class CompanionQuietChecker
{
    /// <summary>How long without a report before a companion counts as quiet.</summary>
    public static readonly TimeSpan QuietAfter = TimeSpan.FromMinutes(15);

    /// <summary>A companion not heard from this recently is not expected at an event.</summary>
    public static readonly TimeSpan HeardWithin = TimeSpan.FromDays(7);

    /// <summary>How long before an event starts it counts as on.</summary>
    public static readonly TimeSpan EventLeadTime = TimeSpan.FromMinutes(10);

    private readonly ModbotContext _db;
    private readonly IModbotClock _clock;
    private readonly INotifier _notifier;
    private readonly UserAccountService _accounts;
    private readonly CompanionHealthMemory _memory;

    public CompanionQuietChecker(
        ModbotContext db,
        IModbotClock clock,
        INotifier notifier,
        UserAccountService accounts,
        CompanionHealthMemory memory)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(notifier);
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(memory);

        _db = db;
        _clock = clock;
        _notifier = notifier;
        _accounts = accounts;
        _memory = memory;
    }

    public async Task<CompanionQuietRun> RunOnceAsync(CancellationToken ct = default)
    {
        var recipients = await _db.HealthAlertRecipients.AsNoTracking()
            .Select(r => r.UserId)
            .ToListAsync(ct);

        if (recipients.Count == 0)
            return new CompanionQuietRun([], []);

        var now = _clock.UtcNow;
        var audience = NotificationAudience.These(recipients);

        var settings = await _db.HealthAlertSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct)
                       ?? new HealthAlertSettings();
        var quietTime = TimeSpan.FromHours(Math.Clamp(settings.QuietHours, 0, HealthAlertSettings.MaxQuietHours));

        var devices = await (
                from health in _db.CompanionHealth
                join device in _db.CompanionDevices on health.DeviceId equals device.Id
                where device.RevokedAt == null
                select new { Health = health, device.IssuedToUserId })
            .ToListAsync(ct);

        var ownerIds = devices.Select(d => d.IssuedToUserId).Distinct().ToList();
        var names = await _db.Users.AsNoTracking()
            .Where(u => ownerIds.Contains(u.Id))
            .Select(u => new { u.Id, u.Username })
            .ToDictionaryAsync(u => u.Id, u => u.Username, ct);

        var quiet = new List<string>();
        var back = new List<string>();
        string? eventTitle = null;
        var eventRead = false;

        foreach (var entry in devices)
        {
            var row = entry.Health;
            var newest = _memory.Newest(row);
            var heard = newest.ReportedAt;
            var isLast = newest.Paused || newest.TurnedOff || newest.Closing;
            var person = names.GetValueOrDefault(entry.IssuedToUserId) ?? "A moderator";

            if (row.QuietToldAt is { } told)
            {
                // Nothing to say until it has been heard from since it was told about.
                if (heard <= told)
                    continue;

                // Paused, turned off or closing is a companion that spoke and is going away on
                // purpose: the mark is cleared and nothing is said.
                if (!isLast)
                {
                    await _notifier.RaiseAsync(BackNotification(entry.Health.DeviceId, person, audience, quietTime), ct);
                    back.Add(person);
                }

                row.QuietSince = null;
                row.QuietToldAt = null;
                continue;
            }

            if (isLast || now - heard <= QuietAfter || now - heard > HeardWithin)
                continue;

            if (!eventRead)
            {
                eventTitle = await EventOnAsync(now, ct);
                eventRead = true;
            }

            if (eventTitle is null)
                continue;

            if (!DeviceStanding.OwnerMayUse(await _accounts.StateAsync(entry.IssuedToUserId, ct)))
                continue;

            await _notifier.RaiseAsync(
                QuietNotification(row.DeviceId, person, heard, eventTitle, audience, quietTime), ct);

            // Marked whether or not the pipeline sent it: if it held it back as a repeat inside the
            // quiet time, the same thing was already said.
            row.QuietSince = now;
            row.QuietToldAt = now;
            quiet.Add(person);
        }

        await _db.SaveChangesAsync(ct);

        return new CompanionQuietRun(quiet, back);
    }

    /// <summary>The title of an event that is on now (from ten minutes before it starts), or null.</summary>
    private async Task<string?> EventOnAsync(DateTimeOffset now, CancellationToken ct)
    {
        var until = now + EventLeadTime;

        // Drafts and cancelled events never run. A repeating event is read by its rule, so it is
        // brought in whole and its dates worked out by the calendar's own code.
        var candidates = await _db.CalendarEvents.AsNoTracking()
            .Include(e => e.DateChanges)
            .Where(e => e.DeletedAt == null
                && e.CancelledAt == null
                && e.StartsAt < until
                && (e.State == CalendarEventStates.Scheduled
                    || e.State == CalendarEventStates.Open
                    || e.State == CalendarEventStates.Finished)
                && (e.Repeat != CalendarRepeats.None || e.EndsAt > now || e.DateChanges.Any()))
            .ToListAsync(ct);

        return candidates
            .Where(e => CalendarRepeat.Between(e, now, until).Any())
            .OrderBy(e => e.StartsAt)
            .Select(e => e.Title)
            .FirstOrDefault();
    }

    private static Notification QuietNotification(
        Guid deviceId, string person, DateTimeOffset heard, string eventTitle,
        NotificationAudience audience, TimeSpan quietTime)
    {
        var time = heard.UtcDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);

        return new Notification(
            NotificationKinds.CompanionQuiet,
            NotificationSeverity.Warning,
            $"Modbot: {person}'s companion has gone quiet",
            $"{person}'s companion has not been heard from since {time} UTC. {eventTitle} is on.",
            audience)
        {
            // One per companion: two moderators going quiet are two notices.
            SameAs = $"{NotificationKinds.CompanionQuiet}:{deviceId}",
            Link = "/health#companions",
            Quiet = quietTime,
        };
    }

    private static Notification BackNotification(
        Guid deviceId, string person, NotificationAudience audience, TimeSpan quietTime)
        => new(
            NotificationKinds.CompanionBack,
            NotificationSeverity.Warning,
            $"Modbot: {person}'s companion is back",
            $"{person}'s companion is reporting again.",
            audience)
        {
            SameAs = $"{NotificationKinds.CompanionBack}:{deviceId}",
            Link = "/health#companions",
            Quiet = quietTime,
        };
}
