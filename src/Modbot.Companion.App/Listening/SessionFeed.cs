using Modbot.Companion.Listening;
using Modbot.Core.Time;

namespace Modbot.Companion.App.Listening;

/// <summary>
/// Takes one side of a listening session from what Windows hands over to what the session takes:
/// 16 kHz, one channel, with silence as zeros. Nothing is kept and nothing is written anywhere.
/// </summary>
internal sealed class SessionFeed : IDisposable
{
    /// <summary>How often silence is looked for while nothing arrives.</summary>
    private const int TickMilliseconds = 200;

    private readonly SoundPacer _pacer;
    private readonly Resampler _resampler = new(SoundPacer.SampleRate);
    private readonly List<float> _out = [];
    private readonly Timer _tick;

    private float[] _mono = new float[4_096];

    public SessionFeed(IModbotClock clock, Action<float[]> heard)
    {
        _pacer = new SoundPacer(clock, heard);
        _tick = new Timer(_ => _pacer.Tick(), null, TickMilliseconds, TickMilliseconds);
    }

    /// <summary>Sound from Windows, on the one thread its recorder hands it over on.</summary>
    public void Arrived(ReadOnlySpan<byte> bytes, int sampleRate, int channels, int bits, bool isFloat)
    {
        if (bytes.Length == 0 || channels <= 0 || sampleRate <= 0)
            return;

        var bytesPerSample = bits / 8;
        if (bytesPerSample <= 0)
            return;

        var frames = bytes.Length / (bytesPerSample * channels);
        if (frames <= 0)
            return;

        if (_mono.Length < frames)
            _mono = new float[frames];

        var mono = _mono.AsSpan(0, frames);
        for (var frame = 0; frame < frames; frame++)
        {
            var total = 0f;
            for (var channel = 0; channel < channels; channel++)
            {
                var at = ((frame * channels) + channel) * bytesPerSample;
                total += PhraseListening.One(bytes.Slice(at, bytesPerSample), bits, isFloat);
            }

            mono[frame] = total / channels;
        }

        _out.Clear();
        _resampler.Add(mono, sampleRate, _out);
        _pacer.Add([.. _out]);
    }

    /// <summary>Nothing is handed on once this has returned.</summary>
    public void Dispose()
    {
        _tick.Dispose();
        _pacer.Stop();
    }
}
