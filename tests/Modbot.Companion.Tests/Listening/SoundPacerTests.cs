using Modbot.Companion.Listening;
using Modbot.Core.Time;

namespace Modbot.Companion.Tests.Listening;

public sealed class SoundPacerTests
{
    private const int Second = SoundPacer.SampleRate;

    private readonly Clock _clock = new();
    private readonly List<float[]> _heard = [];
    private readonly SoundPacer _pacer;

    public SoundPacerTests() => _pacer = new SoundPacer(_clock, _heard.Add);

    [Fact]
    public void SoundThatKeepsUpIsHandedOnAsItIs()
    {
        var sound = Enumerable.Repeat(0.5f, Second).ToArray();
        _clock.Pass(1.2);

        _pacer.Add(sound);
        _pacer.Tick();

        Assert.Same(sound, Assert.Single(_heard));
    }

    [Fact]
    public void SilenceBeforeSoundIsHandedOnAsZeros()
    {
        _clock.Pass(4);

        _pacer.Add(Enumerable.Repeat(0.5f, Second).ToArray());

        Assert.Equal(3 * Second, _heard[0].Length);
        Assert.All(_heard[0], sample => Assert.Equal(0, sample));
        Assert.Equal(4 * Second, _heard.Sum(h => h.Length));
    }

    [Fact]
    public void NothingIsHandedOnAfterStop()
    {
        _pacer.Stop();
        _clock.Pass(5);

        _pacer.Tick();
        _pacer.Add([0.5f]);

        Assert.Empty(_heard);
    }

    private sealed class Clock : IModbotClock
    {
        public DateTimeOffset UtcNow { get; private set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public void Pass(double seconds) => UtcNow = UtcNow.AddSeconds(seconds);
    }
}
