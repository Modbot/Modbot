namespace Modbot.Discord.Gate;

/// <summary>
/// What the join gate keeps between passes, shared by the pass, the buttons and the API's actions
/// (join gate design §6 and §10).
/// </summary>
/// <remarks>
/// <para>
/// <strong>One change to the gate's rows at a time.</strong> A button press, a moderator's Let in
/// and the minute pass can all reach the same person at once; without the lock the pass could see
/// the member role a press had just given and close the row as "let in in Discord".
/// </para>
/// <para>
/// <strong>Whether the bot could give the member role at its last try</strong> decides whether time
/// counts against the people waiting: somebody who cannot get in because Modbot cannot give the role
/// is not to be removed for it. Kept in memory: after a restart the next try finds out again.
/// </para>
/// </remarks>
public sealed class JoinGateState
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly SemaphoreSlim _welcomeWake = new(0, 1);

    /// <summary>Why the last try to give the member role failed, or null when it worked or nobody tried.</summary>
    public string? RoleProblem { get; private set; }

    /// <summary>When <see cref="RoleProblem"/> was last seen.</summary>
    public DateTimeOffset? RoleProblemAt { get; private set; }

    public void RoleRefused(string why, DateTimeOffset at)
    {
        RoleProblem = why;
        RoleProblemAt = at;
    }

    public void ClearRoleProblem()
    {
        RoleProblem = null;
        RoleProblemAt = null;
    }

    // ── The lock role put on at the join ─────────────────────────────────────────────────────

    private readonly Dictionary<Guid, DateTimeOffset> _lockRoleOn = [];
    private readonly Dictionary<Guid, DateTimeOffset> _lockRoleTried = [];

    /// <summary>
    /// When the lock role was known to be on this row's person: Modbot put it on and Discord took
    /// it, or the member list showed it on them. Null is the safe answer: the row is then never
    /// counted as let in just because the lock role is missing.
    /// </summary>
    /// <remarks>
    /// Kept in memory only. After a restart every open row starts at null, and the next pass looks
    /// at the member list and puts the lock role on again where it is missing.
    /// </remarks>
    public DateTimeOffset? LockRoleOnSince(Guid entryId)
    {
        lock (_lockRoleOn)
            return _lockRoleOn.TryGetValue(entryId, out var at) ? at : null;
    }

    public void LockRoleWentOn(Guid entryId, DateTimeOffset at)
    {
        lock (_lockRoleOn)
        {
            _lockRoleOn[entryId] = at;
            _lockRoleTried.Remove(entryId);
        }
    }

    /// <summary>When Discord last refused to put the lock role on this row's person, or null.</summary>
    public DateTimeOffset? LockRoleRefusedAt(Guid entryId)
    {
        lock (_lockRoleOn)
            return _lockRoleTried.TryGetValue(entryId, out var at) ? at : null;    }

    public void LockRoleRefused(Guid entryId, DateTimeOffset at)
    {
        lock (_lockRoleOn)
            _lockRoleTried[entryId] = at;
    }

    /// <summary>The row has ended: nothing more to remember about it.</summary>
    public void ForgetLockRole(Guid entryId)
    {
        lock (_lockRoleOn)
        {
            _lockRoleOn.Remove(entryId);
            _lockRoleTried.Remove(entryId);
        }
    }

    /// <summary>Most member roles given in any minute, by the pass and button presses together.</summary>
    public const int MostRoleChangesAMinute = 25;

    /// <summary>Most removals in any minute. Passes can run more often than once a minute, so this is counted here.</summary>
    public const int MostRemovalsAMinute = 10;

    private readonly Queue<DateTimeOffset> _roleChanges = new();
    private readonly Queue<DateTimeOffset> _removals = new();

    /// <summary>Takes one role change from this minute's allowance; false when it is used up.</summary>
    public bool TryRoleChange(DateTimeOffset now) => TryTake(_roleChanges, MostRoleChangesAMinute, now);

    /// <summary>Takes one removal from this minute's allowance; false when it is used up.</summary>
    public bool TryRemoval(DateTimeOffset now) => TryTake(_removals, MostRemovalsAMinute, now);

    private static bool TryTake(Queue<DateTimeOffset> taken, int most, DateTimeOffset now)
    {
        lock (taken)
        {
            while (taken.Count > 0 && now - taken.Peek() >= TimeSpan.FromMinutes(1))
                taken.Dequeue();

            if (taken.Count >= most)
                return false;

            taken.Enqueue(now);
            return true;
        }
    }

    /// <summary>
    /// The least time between two welcomes. NOT MEASURED: Discord publishes no number for direct
    /// messages, so this is a cautious placeholder.
    /// </summary>
    public static readonly TimeSpan WelcomeGap = TimeSpan.FromSeconds(10);

    /// <summary>How long no welcome goes out after Discord said Modbot is sending too fast. NOT MEASURED.</summary>
    public static readonly TimeSpan WelcomePauseAfterRateLimit = TimeSpan.FromMinutes(10);

    /// <summary>When the next welcome may go. Kept in memory: after a restart one may go at once.</summary>
    public DateTimeOffset? NextWelcomeAt { get; set; }

    /// <summary>
    /// Where the next pass carries on in the open rows: after this join time. Null starts at the
    /// oldest (join gate design §6).
    /// </summary>
    public DateTimeOffset? PageAfter { get; set; }

    /// <summary>When the gate message was last rewritten or checked, so a deleted one is noticed within the hour.</summary>
    public DateTimeOffset? MessageCheckedAt { get; set; }

    private readonly Dictionary<Guid, (string Ticket, DateTimeOffset At)> _captchaTickets = [];

    /// <summary>
    /// The captcha ticket last sent for this gate row, or null. It may have stopped working since:
    /// ask <see cref="Core.Captcha.CaptchaTickets"/>. Only used under <see cref="LockAsync"/>.
    /// </summary>
    /// <remarks>
    /// Kept in memory only, never written down, so that a press on I agree or Check can show the
    /// same link again instead of ending the one somebody may have open. The database holds the
    /// ticket's hash alone. After a restart the next press makes a new ticket.
    /// </remarks>
    public string? SentCaptchaTicket(Guid entryId)
        => _captchaTickets.TryGetValue(entryId, out var sent) ? sent.Ticket : null;

    /// <summary>Remembers the ticket just sent, and forgets the ones that have run out.</summary>
    public void KeepCaptchaTicket(Guid entryId, string ticket, DateTimeOffset now)
    {
        foreach (var old in _captchaTickets.Where(t => now - t.Value.At >= Core.Captcha.CaptchaTickets.Lifetime).Select(t => t.Key).ToList())
            _captchaTickets.Remove(old);

        _captchaTickets[entryId] = (ticket, now);
    }

    public async Task<IDisposable> LockAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        return new Release(_lock);
    }

    /// <summary>Asks for a pass now: somebody joined, linked, or a moderator lifted the hold.</summary>
    public void Wake() => ReleaseOnce(_wake);

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) => _wake.WaitAsync(timeout, ct);

    /// <summary>Asks the welcome loop to look now: somebody may be waiting for a welcome.</summary>
    public void WakeWelcomes() => ReleaseOnce(_welcomeWake);

    public Task<bool> WaitForWelcomesAsync(TimeSpan timeout, CancellationToken ct) => _welcomeWake.WaitAsync(timeout, ct);

    private static void ReleaseOnce(SemaphoreSlim wake)
    {
        try
        {
            if (wake.CurrentCount == 0)
                wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // One pending wake is all that is wanted.
        }
    }

    private sealed class Release(SemaphoreSlim held) : IDisposable
    {
        private SemaphoreSlim? _held = held;

        public void Dispose() => Interlocked.Exchange(ref _held, null)?.Release();
    }
}
