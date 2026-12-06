using Modbot.Core.Time;

namespace Modbot.Companion.Presentation;

/// <summary>
/// Who a flagged-join alert was just told about, so the plain "Joined" for the same person is not
/// told as well.
/// </summary>
/// <remarks>
/// A flagged person walking in is two events: the client's own log line (a plain join) and the
/// paired server's alert, and either can come first. Each way of telling — the pop-up, the voice —
/// keeps one of these and asks it before telling a plain join. It is kept by each way, not shared,
/// because each way has its own filter: a moderator who has Joined on and Flagged join off for the
/// pop-up must still get the plain pop-up, and only the way that really told the flagged one
/// may hold back the plain one.
/// </remarks>
public sealed class FlaggedJoinMemory
{
    /// <summary>
    /// How long a flagged alert holds back the plain join of the same person. Longer than the
    /// time a join waits for the person's info (<see cref="EventNotifier.InfoWait"/>), so a plain
    /// join told after the flagged one is still held back.
    /// </summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private readonly IModbotClock _clock;
    private readonly Dictionary<string, DateTimeOffset> _told = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public FlaggedJoinMemory(IModbotClock clock) => _clock = clock;

    /// <summary>Notes that a flagged alert about this person has just been told.</summary>
    public void Note(string subjectId)
    {
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        lock (_gate)
        {
            var now = _clock.UtcNow;
            foreach (var old in _told.Where(t => now - t.Value >= Window).Select(t => t.Key).ToList())
                _told.Remove(old);

            _told[subjectId] = now;
        }
    }

    /// <summary>
    /// Forgets this person: they left, so the next plain join is a new arrival and is told, even if
    /// it comes inside the window.
    /// </summary>
    public void Forget(string subjectId)
    {
        lock (_gate)
            _told.Remove(subjectId);
    }

    /// <summary>Whether a flagged alert about this person was told within <see cref="Window"/>.</summary>
    public bool Recent(string subjectId)
    {
        lock (_gate)
            return _told.TryGetValue(subjectId, out var when) && _clock.UtcNow - when < Window;
    }
}
