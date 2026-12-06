namespace Modbot.Api.Features.DiscordGate;

/// <summary>
/// How many requests a minute the captcha page's two endpoints take (captcha-on-join research §4):
/// <see cref="PerTicket"/> for one person's open ticket, <see cref="PerMinute"/> reads and as many
/// answers from all open tickets together, and as many again of each from any other.
/// </summary>
/// <remarks>
/// <para>
/// The person's own allowance is counted first, so one person looping on their link uses no more of
/// the shared ones than that. It goes with their gate row, so a new link does not give a new one.
/// Reads and answers are counted apart, so a flood of reads cannot stop answers.
/// </para>
/// <para>
/// Made-up and dead tickets have allowances of their own, so a flood of them cannot lock out members
/// whose removal time is counting. The ticket is therefore looked up before anything is counted. The
/// shared allowances are set well above a real rush, and nothing is counted per address.
/// </para>
/// <para>
/// Held in memory: a restart forgets it. A row is only remembered for a request the shared allowance
/// took, and is forgotten once its minute has passed, so there are never many.
/// </para>
/// </remarks>
public sealed class CaptchaPageLimit
{
    /// <summary>For each of the four shared allowances. NOT MEASURED.</summary>
    public const int PerMinute = 600;

    /// <summary>For one gate row with an open ticket, reads and answers together. NOT MEASURED.</summary>
    public const int PerTicket = 30;

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Queue<DateTimeOffset> _openReads = new();
    private readonly Queue<DateTimeOffset> _openAnswers = new();
    private readonly Queue<DateTimeOffset> _otherReads = new();
    private readonly Queue<DateTimeOffset> _otherAnswers = new();
    private readonly Dictionary<Guid, Queue<DateTimeOffset>> _rows = [];
    private readonly Lock _gate = new();

    /// <summary>How many gate rows are remembered now.</summary>
    public int Rows
    {
        get
        {
            lock (_gate)
                return _rows.Count;
        }
    }

    /// <summary>Counts one request at <paramref name="now"/>, or returns false when a minute is full.</summary>
    /// <param name="answer">Whether the request sends an answer, rather than reads a ticket.</param>
    /// <param name="openRow">
    /// The gate row of a ticket that can be used to solve the captcha now; null for any other ticket.
    /// </param>
    /// <param name="now">When the request came.</param>
    public bool TryTake(bool answer, Guid? openRow, DateTimeOffset now)
    {
        lock (_gate)
        {
            Queue<DateTimeOffset>? own = null;

            if (openRow is { } row && _rows.TryGetValue(row, out own))
            {
                Trim(own, now);

                if (own.Count >= PerTicket)
                    return false;
            }

            var shared = openRow is null
                ? answer ? _otherAnswers : _otherReads
                : answer ? _openAnswers : _openReads;

            Trim(shared, now);

            if (shared.Count >= PerMinute)
                return false;

            shared.Enqueue(now);

            if (openRow is { } counted)
            {
                if (own is null)
                {
                    Forget(now);
                    _rows[counted] = own = new Queue<DateTimeOffset>();
                }

                own.Enqueue(now);
            }

            return true;
        }
    }

    private static void Trim(Queue<DateTimeOffset> recent, DateTimeOffset now)
    {
        while (recent.Count > 0 && now - recent.Peek() >= Window)
            recent.Dequeue();
    }

    /// <summary>Drops the rows with nothing left in the last minute.</summary>
    private void Forget(DateTimeOffset now)
    {
        foreach (var (row, recent) in _rows)
        {
            Trim(recent, now);

            // Removing while enumerating a Dictionary is allowed.
            if (recent.Count == 0)
                _rows.Remove(row);
        }
    }
}
