namespace Modbot.VRChat.Calendar;

/// <summary>
/// The repeating events whose series was just updated on VRChat and whose listed dates are still to
/// be looked at, so a date VRChat left with the old words is brought up to date (calendar design
/// §3.1).
/// </summary>
/// <remarks>
/// In memory, and used by the publisher's one loop only. A restart forgets it: dates not yet looked
/// at keep what VRChat has until the series is next updated.
/// </remarks>
public sealed class CalendarVRChatSeriesChecks
{
    /// <summary>How far ahead the dates are looked at.</summary>
    public const int MonthsAhead = 12;

    /// <summary>
    /// How long after the series was updated its dates are still looked at. A year of a daily series
    /// at one write a minute is about 6 hours.
    /// </summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(24);

    private readonly Dictionary<Guid, CalendarVRChatSeriesCheck> _waiting = [];

    /// <summary>A series was updated: its dates are looked at afresh, once VRChat has had a moment.</summary>
    internal void Start(Guid eventId, string fingerprint, DateTimeOffset now) =>
        _waiting[eventId] = new CalendarVRChatSeriesCheck(fingerprint, now);

    internal CalendarVRChatSeriesCheck? For(Guid eventId) => _waiting.GetValueOrDefault(eventId);

    internal void Done(Guid eventId) => _waiting.Remove(eventId);
}

/// <summary>One series update whose dates are being looked at.</summary>
internal sealed class CalendarVRChatSeriesCheck(string fingerprint, DateTimeOffset writtenAt)
{
    /// <summary>What the series update sent. A later one starts a check of its own.</summary>
    public string Fingerprint { get; } = fingerprint;

    public DateTimeOffset WrittenAt { get; } = writtenAt;

    public DateTimeOffset NotBefore { get; set; } = writtenAt + CalendarVRChatPublisher.SettleFor;

    /// <summary>The planned starts of the dates VRChat has answered a write of, so none is written to twice.</summary>
    public HashSet<DateTimeOffset> Sent { get; } = [];

    /// <summary>The months before this one were found as they should be, and are not read again.</summary>
    public DateOnly? FromMonth { get; set; }
}
