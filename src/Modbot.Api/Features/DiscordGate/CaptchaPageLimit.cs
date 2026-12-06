namespace Modbot.Api.Features.DiscordGate;

/// <summary>
/// At most <see cref="PerMinute"/> requests a minute from the captcha page with an open ticket, and as
/// many again with any other, across the whole deployment (captcha-on-join research §4).
/// </summary>
/// <remarks>
/// The per-person limits are on the gate row (<see cref="Core.Captcha.CaptchaTickets"/>); this stops
/// the open endpoints being hammered. Made-up and dead tickets have an allowance of their own, so a
/// flood of them cannot lock out members whose removal time is counting. The ticket is therefore
/// looked up before anything is counted. It is set well above a real rush, and nothing is counted per
/// address. Held in memory: a restart forgets it.
/// </remarks>
public sealed class CaptchaPageLimit
{
    /// <summary>For each of the two allowances, reads and answers together. NOT MEASURED.</summary>
    public const int PerMinute = 600;

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Queue<DateTimeOffset> _open = new();
    private readonly Queue<DateTimeOffset> _other = new();
    private readonly Lock _gate = new();

    /// <summary>Counts one request at <paramref name="now"/>, or returns false when the minute is full.</summary>
    /// <param name="openTicket">Whether the request's ticket can be used to solve the captcha now.</param>
    /// <param name="now">When the request came.</param>
    public bool TryTake(bool openTicket, DateTimeOffset now)
    {
        var recent = openTicket ? _open : _other;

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
