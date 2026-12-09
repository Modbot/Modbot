using Modbot.Core.Data.Entities;

namespace Modbot.Api.Features.Companion.HealthReports;

/// <summary>
/// The newest health report from each companion, held in memory, and the pace a companion may
/// report at.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Why memory as well as the database.</strong> A report is written to
/// <c>companion_health</c> only when something changed or five minutes have passed, the same rule
/// as last-seen. The page and the quiet checker read the newer of the two, so neither is ever
/// minutes behind a companion that reports every minute. After a restart the memory is empty and
/// the stored row stands until the next report.
/// </para>
/// <para>
/// <strong>One report per ten seconds per device.</strong> The companion's own floor is fifteen,
/// so only a misbehaving one meets this. A report that says a companion is about to stop
/// reporting (paused, turned off, closing) is let through whatever the pace: it can follow a
/// normal report by seconds, and losing it would show a PC that is only paused or closed as gone
/// quiet.
/// </para>
/// </remarks>
public sealed class CompanionHealthMemory
{
    /// <summary>The shortest gap between two reports from one device.</summary>
    public static readonly TimeSpan MinimumGap = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private readonly Dictionary<Guid, CompanionHealthRecord> _latest = [];
    private readonly Dictionary<Guid, DateTimeOffset> _accepted = [];

    /// <summary>Whether a report from this device may be taken now. Says yes at most once per gap.</summary>
    public bool TryAccept(Guid deviceId, DateTimeOffset now, bool isLast)
    {
        lock (_gate)
        {
            if (!isLast && _accepted.TryGetValue(deviceId, out var before) && now - before < MinimumGap)
                return false;

            _accepted[deviceId] = now;
            return true;
        }
    }

    /// <summary>Keeps this report as the newest from its device.</summary>
    public void Remember(CompanionHealthRecord report)
    {
        ArgumentNullException.ThrowIfNull(report);

        lock (_gate)
            _latest[report.DeviceId] = Copy(report);
    }

    /// <summary>
    /// The newer of the stored row and the report held in memory, carrying the row's notice state.
    /// </summary>
    public CompanionHealthRecord Newest(CompanionHealthRecord row)
    {
        ArgumentNullException.ThrowIfNull(row);

        lock (_gate)
        {
            if (!_latest.TryGetValue(row.DeviceId, out var held) || held.ReportedAt <= row.ReportedAt)
                return row;

            var newest = Copy(held);
            newest.QuietSince = row.QuietSince;
            newest.QuietToldAt = row.QuietToldAt;
            return newest;
        }
    }

    /// <summary>A detached copy of one report, so a stored row and the memory never share an object.</summary>
    public static CompanionHealthRecord Copy(CompanionHealthRecord from) => new()
    {
        DeviceId = from.DeviceId,
        ReportedAt = from.ReportedAt,
        Paused = from.Paused,
        TurnedOff = from.TurnedOff,
        Closing = from.Closing,
        LogReading = from.LogReading,
        Clips = from.Clips,
        Microphone = from.Microphone,
        MicrophoneMissing = from.MicrophoneMissing,
        Overlay = from.Overlay,
        LiveLink = from.LiveLink,
        Waiting = from.Waiting,
        QuietSince = from.QuietSince,
        QuietToldAt = from.QuietToldAt,
    };

    /// <summary>
    /// Whether two reports say the same thing about the companion. The count of waiting events is
    /// left out: it moves every minute, and a write for it would defeat the five-minute rule.
    /// </summary>
    public static bool SameStates(CompanionHealthRecord a, CompanionHealthRecord b)
        => a.Paused == b.Paused
           && a.TurnedOff == b.TurnedOff
           && a.Closing == b.Closing
           && a.LogReading == b.LogReading
           && a.Clips == b.Clips
           && a.Microphone == b.Microphone
           && a.MicrophoneMissing == b.MicrophoneMissing
           && a.Overlay == b.Overlay
           && a.LiveLink == b.LiveLink;
}
