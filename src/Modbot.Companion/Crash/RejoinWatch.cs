using Modbot.Companion.Instances;
using Modbot.Core.Time;

namespace Modbot.Companion.Crash;

/// <summary>
/// Notices that VRChat stopped while the moderator was standing in a group instance, and keeps that
/// instance until it is rejoined or VRChat is seen running again.
/// </summary>
/// <remarks>
/// <para><strong>What it can and cannot tell.</strong> VRChat never writes a clean exit to its log, so
/// a crash, a deliberate quit and a PC going to sleep all look the same: the log stops being
/// written. The watch therefore only says "the log went quiet while a group instance was the last
/// thing in it". It is asked once a second; a gap of more than a minute between two looks means
/// this PC was asleep or stalled, so the instance it was holding is forgotten rather than offered.</para>
/// <para><strong>It must have seen the log live first.</strong> A days-old group instance still
/// showing in the last log after the companion restarts is not offered.</para>
/// </remarks>
public sealed class RejoinWatch
{
    /// <summary>The longest gap between two looks before the PC is taken to have been asleep.</summary>
    public static readonly TimeSpan LongestGap = TimeSpan.FromMinutes(1);

    private readonly IModbotClock _clock;
    private readonly object _gate = new();

    private InstanceLocation? _standingIn;
    private InstanceLocation? _lost;
    private DateTimeOffset? _lastLook;

    public RejoinWatch(IModbotClock clock)
    {
        _clock = clock;
    }

    /// <summary>The group instance VRChat closed in, or null.</summary>
    public InstanceLocation? Lost
    {
        get
        {
            lock (_gate)
                return _lost;
        }
    }

    /// <summary>One look at what the log says right now.</summary>
    /// <param name="logIsLive">Whether VRChat has written to its log lately.</param>
    /// <param name="current">The instance the log says the moderator is in, null when it is not live.</param>
    public void Look(bool logIsLive, InstanceLocation? current)
    {
        lock (_gate)
        {
            var now = _clock.UtcNow;
            if (_lastLook is { } last && now - last > LongestGap)
                _standingIn = null;
            _lastLook = now;

            if (logIsLive)
            {
                _standingIn = current is { IsGroupInstance: true } ? current : null;
                _lost = null;
            }
            else if (_standingIn is not null)
            {
                _lost = _standingIn;
                _standingIn = null;
            }
        }
    }

    /// <summary>The instance was rejoined, or the attempt is over: stop offering it.</summary>
    public void Done()
    {
        lock (_gate)
            _lost = null;
    }
}
