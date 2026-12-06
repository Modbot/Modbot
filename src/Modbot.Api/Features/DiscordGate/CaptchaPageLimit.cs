namespace Modbot.Api.Features.DiscordGate;

/// <summary>
/// At most <see cref="PerMinute"/> ticket reads, and as many answers, a minute from the captcha page,
/// across the whole deployment (captcha-on-join research §4).
/// </summary>
/// <remarks>
/// The per-person limits are on the gate row (<see cref="Core.Captcha.CaptchaTickets"/>); this stops
/// the open endpoints being hammered with made-up tickets. It is set well above a real rush so a raid
/// cannot lock real members out, and nothing is counted per address. Held in memory: a restart
/// forgets it.
/// </remarks>
public sealed class CaptchaPageLimit
{
    /// <summary>For each of the two endpoints. NOT MEASURED.</summary>
    public const int PerMinute = 600;

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Queue<DateTimeOffset> _reads = new();
    private readonly Queue<DateTimeOffset> _answers = new();
    private readonly Lock _gate = new();

    /// <summary>Counts one ticket read at <paramref name="now"/>, or returns false when the minute is full.</summary>
    public bool TryRead(DateTimeOffset now) => TryTake(_reads, now);

    /// <summary>Counts one answer at <paramref name="now"/>, or returns false when the minute is full.</summary>
    public bool TryAnswer(DateTimeOffset now) => TryTake(_answers, now);

    private bool TryTake(Queue<DateTimeOffset> recent, DateTimeOffset now)
    {
        lock (_gate)
        {
            while (recent.Count > 0 && now - recent.Peek() >= Window)
                recent.Dequeue();

            if (recent.Count >= PerMinute)
                return false;

            recent.Enqueue(now);
            return true;
        }
    }
}
