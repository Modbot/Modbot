namespace Modbot.Core.Twitch;

/// <summary>
/// How fast Modbot writes to the channel's Twitch schedule.
/// </summary>
/// <remarks>
/// <strong>Rate limit: NOT MEASURED.</strong> Twitch's guide gives a token bucket per client id and user, one
/// point a request, and says nothing of its own for the schedule endpoints (plan §4.8). The numbers below are a
/// cautious placeholder in the spirit of CLAUDE.md §4.3.4 (one write every 2 seconds, a pass every 20 seconds);
/// the real cap is Twitch's bucket, and a 429 stops every call until its <c>Ratelimit-Reset</c> and is never
/// retried. The client itself does not wait: the publisher keeps these.
/// </remarks>
public static class TwitchScheduleLimit
{
    /// <summary>NOT MEASURED: the least time between two writes (create, change, cancel, delete).</summary>
    public static readonly TimeSpan WriteGap = TimeSpan.FromSeconds(2);

    /// <summary>NOT MEASURED: the most calls to Twitch in one pass, reads and writes together.</summary>
    public const int MostCallsAPass = 10;

    /// <summary>NOT MEASURED: how often the schedule pass runs.</summary>
    public static readonly TimeSpan PassEvery = TimeSpan.FromSeconds(20);
}
