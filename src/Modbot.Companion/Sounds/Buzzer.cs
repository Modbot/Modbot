using Modbot.Companion.Presentation;
using Modbot.Core.Time;

namespace Modbot.Companion.Sounds;

/// <summary>
/// Decides whether something the client noticed buzzes the controller, and asks for the buzz.
/// </summary>
/// <remarks>
/// <para>The same alert can be noticed twice (the overlay and the reading half both see a flagged
/// join), and a crowd walking in is not ten buzzes. So nothing buzzes again inside
/// <see cref="MinimumGap"/> of the last buzz. A buzz is private and short; a held-back one is
/// dropped, not queued.</para>
/// <para>Only the Buzz column of the Tell me about card decides which kinds buzz, and the strength
/// slider how hard. The Try button always buzzes.</para>
/// <para>The buzz itself is a delegate, so this does not know about SteamVR. Nothing is sent
/// anywhere.</para>
/// </remarks>
public sealed class Buzzer
{
    /// <summary>The shortest time between two buzzes.</summary>
    public static readonly TimeSpan MinimumGap = TimeSpan.FromSeconds(1);

    private readonly Func<int, bool> _buzz;
    private readonly Func<NotificationSettings> _settings;
    private readonly Func<NotificationFilters> _filters;
    private readonly IModbotClock _clock;
    private readonly Lock _gate = new();

    private DateTimeOffset? _last;

    /// <param name="buzz">Buzzes the controllers at a strength from 0 to 100; true when it was taken.</param>
    public Buzzer(
        Func<int, bool> buzz,
        Func<NotificationSettings> settings,
        Func<NotificationFilters> filters,
        IModbotClock clock)
    {
        _buzz = buzz;
        _settings = settings;
        _filters = filters;
        _clock = clock;
    }

    /// <summary>Buzzes if this kind is ticked, the strength is above nothing and the last buzz was long enough ago.</summary>
    /// <returns>Whether a buzz was asked for.</returns>
    public bool Ask(NotificationKind kind)
    {
        if (!_filters().BuzzFor(kind))
            return false;

        var strength = NotificationSettings.ClampBuzzStrength(_settings().BuzzStrength);
        if (strength == 0)
            return false;

        var now = _clock.UtcNow;
        lock (_gate)
        {
            if (_last is { } last && now - last < MinimumGap)
                return false;

            _last = now;
        }

        _ = _buzz(strength);
        return true;
    }

    /// <summary>The Try button: one buzz at the chosen strength, whatever the ticks say.</summary>
    public void Try()
    {
        lock (_gate)
            _last = _clock.UtcNow;

        _ = _buzz(NotificationSettings.ClampBuzzStrength(_settings().BuzzStrength));
    }
}
