using System.Collections.Concurrent;
using Modbot.Core.Time;

namespace Modbot.Api.Features.OutsideAccess;

/// <summary>What <see cref="RequestLimit.Take"/> decided.</summary>
/// <param name="Allowed">False when the caller is over the limit and the request is refused.</param>
/// <param name="RetryAfter">How long until the caller's oldest counted request falls out of the window. Zero when allowed.</param>
/// <param name="LogIt">True for the first refusal of this caller in this group in a minute: the one that is written to the log.</param>
public readonly record struct RequestLimitVerdict(bool Allowed, TimeSpan RetryAfter, bool LogIt);

/// <summary>
/// Counts how often each caller asked for something in the last minute (or the last hour), and says
/// when it is too often. Used for everything Modbot answers without a sign-in.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Our own, not ASP.NET's.</strong> The built-in rate limiter counts with the real clock
/// inside, so a test cannot move time. This one asks <see cref="IModbotClock"/>, so a test can.
/// </para>
/// <para>
/// <strong>A sliding window.</strong> Each caller keeps the times of the requests it was allowed in the
/// last <c>window</c>; the next one is refused when that many already stand. Refused requests are not
/// stored, so a caller that keeps hammering cannot extend its own wait past one window, and nobody is
/// ever locked out for longer than that. What is held is at most the number of requests that were
/// allowed, which the limit itself bounds.
/// </para>
/// <para>
/// <strong>Old counts are swept out</strong>, the way <see cref="Modbot.Api.Features.Auth.Login.AttemptSlowdown"/>
/// does it: once there have been as many calls since the last sweep as there are counters to walk
/// (and never fewer than <see cref="SweepAfter"/>). The work per call stays flat however an attacker
/// spreads requests over addresses.
/// </para>
/// <para>
/// In memory, per process, forgotten on restart. A caller whose address is unknown is one caller:
/// the caller of this class passes the same name for all of them.
/// </para>
/// </remarks>
public sealed class RequestLimit
{
    /// <summary>The fewest calls between sweeps. A quiet Modbot never sweeps at all.</summary>
    public const int SweepAfter = 1024;

    /// <summary>How long a refusal is not logged again for the same caller and group.</summary>
    public static readonly TimeSpan LogEvery = TimeSpan.FromMinutes(1);

    private const int HourSlots = 60;

    private readonly ConcurrentDictionary<string, Counter> _counters = new();
    private readonly ConcurrentDictionary<string, Refusals> _refusals = new();
    private readonly IModbotClock _clock;

    /// <summary>Calls since the last sweep.</summary>
    private int _sinceSweep;

    public RequestLimit(IModbotClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
    }

    /// <summary>How many counters are being held. For the tests.</summary>
    public int Held => _counters.Count;

    /// <summary>
    /// Counts one request from <paramref name="who"/> to <paramref name="group"/> and says whether it
    /// may go on.
    /// </summary>
    /// <param name="group">The group's key in <see cref="OutsideAccessList"/>.</param>
    /// <param name="who">What is being counted: an address, a key's fingerprint, or "everyone". Never shown.</param>
    /// <param name="requests">The most requests allowed in <paramref name="window"/>.</param>
    /// <param name="window">How far back requests count.</param>
    public RequestLimitVerdict Take(string group, string who, int requests, TimeSpan window)
        => Judge(group, who, requests, window, count: true);

    /// <summary>
    /// What <see cref="Take"/> would say, without counting this request. For a limit that only wrong
    /// tries use up: the caller asks first, and counts a try with <see cref="Take"/> once it knows
    /// the try was wrong.
    /// </summary>
    public RequestLimitVerdict Check(string group, string who, int requests, TimeSpan window)
        => Judge(group, who, requests, window, count: false);

    private RequestLimitVerdict Judge(string group, string who, int requests, TimeSpan window, bool count)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(who);

        var now = _clock.UtcNow.UtcTicks;
        var counter = _counters.GetOrAdd($"{group}\n{who}", _ => new Counter());

        RequestLimitVerdict verdict;

        lock (counter)
        {
            while (counter.Times.Count > 0 && now - counter.Times.Peek() >= window.Ticks)
                counter.Times.Dequeue();

            if (counter.Times.Count < requests)
            {
                if (count)
                {
                    counter.Times.Enqueue(now);
                    counter.ForgetAt = now + window.Ticks;
                }

                verdict = new RequestLimitVerdict(true, TimeSpan.Zero, false);
            }
            else
            {
                var wait = TimeSpan.FromTicks(counter.Times.Peek() + window.Ticks - now);
                var logIt = counter.LastLogged is null || now - counter.LastLogged.Value >= LogEvery.Ticks;
                if (logIt)
                    counter.LastLogged = now;

                // The counter outlives the refusal long enough to keep the log line to one a minute.
                counter.ForgetAt = Math.Max(counter.ForgetAt, now + LogEvery.Ticks);
                verdict = new RequestLimitVerdict(false, wait, logIt);
            }
        }

        if (!verdict.Allowed)
            _refusals.GetOrAdd(group, _ => new Refusals()).Add(now);

        SweepIfDue(now);
        return verdict;
    }

    /// <summary>How many requests to <paramref name="group"/> were refused in the last hour.</summary>
    public long RefusedInLastHour(string group)
        => _refusals.TryGetValue(group, out var refusals) ? refusals.Sum(_clock.UtcNow.UtcTicks) : 0;

    /// <summary>
    /// Removes every counter that has nothing left to count, once enough calls have gone by to pay
    /// for the walk. Same reasoning as the slowdowns: waiting for the calls, not for the size, keeps
    /// the work per call flat.
    /// </summary>
    private void SweepIfDue(long now)
    {
        var due = Math.Max(SweepAfter, _counters.Count);
        if (Interlocked.Increment(ref _sinceSweep) < due)
            return;

        Interlocked.Exchange(ref _sinceSweep, 0);

        foreach (var (key, counter) in _counters)
        {
            bool gone;
            lock (counter)
                gone = now >= counter.ForgetAt;

            if (gone)
                _counters.TryRemove(key, out _);
        }
    }

    private sealed class Counter
    {
        public readonly Queue<long> Times = new();

        /// <summary>Ticks. Past this, the counter has nothing the next request could be judged by.</summary>
        public long ForgetAt;

        public long? LastLogged;
    }

    /// <summary>Refusals per minute for the last hour: 60 slots, each tagged with the minute it holds.</summary>
    private sealed class Refusals
    {
        private readonly long[] _minute = new long[HourSlots];
        private readonly long[] _count = new long[HourSlots];

        public void Add(long nowTicks)
        {
            var minute = nowTicks / TimeSpan.TicksPerMinute;
            var slot = (int)(minute % HourSlots);

            lock (_count)
            {
                if (_minute[slot] != minute)
                {
                    _minute[slot] = minute;
                    _count[slot] = 0;
                }

                _count[slot]++;
            }
        }

        public long Sum(long nowTicks)
        {
            var minute = nowTicks / TimeSpan.TicksPerMinute;

            lock (_count)
            {
                var total = 0L;
                for (var slot = 0; slot < HourSlots; slot++)
                {
                    if (_minute[slot] > minute - HourSlots && _minute[slot] <= minute)
                        total += _count[slot];
                }

                return total;
            }
        }
    }
}
