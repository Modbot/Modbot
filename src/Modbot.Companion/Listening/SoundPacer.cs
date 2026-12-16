using Modbot.Core.Time;

namespace Modbot.Companion.Listening;

/// <summary>
/// Keeps one side of a listening session level with the time that has passed. Windows hands over
/// nothing at all for a stretch of silence, and a line's moment is worked out from how much sound
/// has arrived, so without this a quiet side would fall behind the other and the two would be put in
/// the wrong order.
/// </summary>
/// <remarks>
/// Real sound is handed on as it is. Zeros are added only when what has been handed on is more than
/// half a second behind the time passed. Nothing is kept: sound goes straight to whoever asked.
/// Safe to call from any thread.
/// </remarks>
public sealed class SoundPacer
{
    /// <summary>The rate of everything handed on: 16 kHz, one channel.</summary>
    public const int SampleRate = 16_000;

    /// <summary>How far behind the time passed a side may be before zeros are added.</summary>
    private const int Slack = SampleRate / 2;

    /// <summary>The most zeros added at once, so a PC that slept does not make hours of them.</summary>
    private const int MostZeros = SampleRate * 10;

    private readonly IModbotClock _clock;
    private readonly Action<float[]> _heard;
    private readonly DateTimeOffset _started;
    private readonly Lock _gate = new();

    private long _given;
    private bool _stopped;

    public SoundPacer(IModbotClock clock, Action<float[]> heard)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(heard);

        _clock = clock;
        _heard = heard;
        _started = clock.UtcNow;
    }

    /// <summary>Hands on sound that has just arrived, after any silence that came before it.</summary>
    public void Add(float[] sound)
    {
        ArgumentNullException.ThrowIfNull(sound);

        lock (_gate)
        {
            if (_stopped || sound.Length == 0)
                return;

            var behind = Due() - _given - sound.Length;

            if (behind > Slack)
                Silence(behind);

            _given += sound.Length;
            _heard(sound);
        }
    }

    /// <summary>Called now and then, so silence is handed on while nothing arrives.</summary>
    public void Tick()
    {
        lock (_gate)
        {
            if (_stopped)
                return;

            var behind = Due() - _given;

            if (behind > Slack)
                Silence(behind - Slack);
        }
    }

    /// <summary>Nothing is handed on once this has returned.</summary>
    public void Stop()
    {
        lock (_gate)
            _stopped = true;
    }

    private long Due() => (long)((_clock.UtcNow - _started).TotalSeconds * SampleRate);

    private void Silence(long samples)
    {
        _given += samples;
        _heard(new float[(int)Math.Min(samples, MostZeros)]);
    }
}
