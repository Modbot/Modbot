using Modbot.Companion.Dictation;
using Modbot.Core.Time;

namespace Modbot.Companion.Listening;

/// <summary>
/// How loud the open microphone is right now, and whether it has gone quiet altogether.
/// </summary>
/// <remarks>
/// <para><strong>A number, never sound.</strong> It is handed the loudest sample of each stretch of
/// sound and keeps that one number and the time it was last above silence. Nothing is stored,
/// written or sent, and the sound itself is not handed to it at all.</para>
/// <para><strong>Worked out from the clock every time it is asked,</strong> like
/// <see cref="NameHeard"/>, so a microphone that stops sending sound reads as quiet at the next
/// look instead of keeping the last loud moment on the screen. Windows sends nothing at all for a
/// stretch it calls silent, which is why the level cannot wait to be told it dropped.</para>
/// <para><strong>Silence is the floor, not a quiet room.</strong> <see cref="NoSoundAfter"/> counts
/// from the last stretch with any sound above <see cref="Floor"/>, which is far below a quiet room's
/// hiss: a muted, unplugged or wrongly chosen microphone sends nothing or exact zeros, and a
/// working one in a silent room does not.</para>
/// </remarks>
public sealed class MicrophoneLevel
{
    /// <summary>How long without any sound before the microphone is called silent. Ten seconds.</summary>
    public static readonly TimeSpan NoSoundAfter = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long a loud moment stays on the meter. Longer than the fifth of a second sound arrives
    /// in, so the meter does not flicker between two stretches, and short enough to fall at once.
    /// </summary>
    public static readonly TimeSpan Hold = TimeSpan.FromMilliseconds(400);

    /// <summary>The loudest sample, 0 to 1, below which a stretch counts as no sound. About 70 decibels below full.</summary>
    public const float Floor = 0.0003f;

    private readonly IModbotClock _clock;
    private readonly Lock _gate = new();

    private DateTimeOffset? _openedAt;
    private DateTimeOffset? _lastSoundAt;
    private DateTimeOffset _peakAt;
    private float _peak;

    public MicrophoneLevel(IModbotClock clock)
    {
        _clock = clock;
    }

    /// <summary>The microphone was just opened: the wait for sound starts now.</summary>
    public void Open()
    {
        var now = _clock.UtcNow;

        lock (_gate)
        {
            _openedAt = now;
            _lastSoundAt = null;
            _peak = 0;
        }
    }

    /// <summary>The microphone was closed: no level, and nothing to say about its sound.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _openedAt = null;
            _lastSoundAt = null;
            _peak = 0;
        }
    }

    /// <summary>One stretch of sound arrived; <paramref name="peak"/> is its loudest sample, 0 to 1.</summary>
    public void Heard(float peak)
    {
        var now = _clock.UtcNow;

        lock (_gate)
        {
            if (_openedAt is null)
                return;

            _peak = peak;
            _peakAt = now;

            if (peak > Floor)
                _lastSoundAt = now;
        }
    }

    /// <summary>
    /// How loud it is now, 0 to <see cref="DictationController.LevelSteps"/>: the same eight steps
    /// the Dictate button shows, so a voice reads the same in both.
    /// </summary>
    public int Step
    {
        get
        {
            var now = _clock.UtcNow;

            lock (_gate)
                return _openedAt is not null && now - _peakAt < Hold ? DictationController.StepOf(_peak) : 0;
        }
    }

    /// <summary>
    /// True when the microphone is open and has sent nothing above <see cref="Floor"/> for
    /// <see cref="NoSoundAfter"/>, counted from the last sound or from opening it.
    /// </summary>
    public bool NoSound
    {
        get
        {
            var now = _clock.UtcNow;

            lock (_gate)
                return _openedAt is { } opened && now - (_lastSoundAt ?? opened) >= NoSoundAfter;
        }
    }
}
