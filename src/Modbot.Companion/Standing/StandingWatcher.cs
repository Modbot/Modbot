using Modbot.Companion.Ingest;
using Modbot.Companion.Overlay;
using Modbot.Core.Time;
using StandingReport = Modbot.Shared.Standing.Standing;

namespace Modbot.Companion.Standing;

/// <summary>
/// Keeps each live paired server's standing up to date, about once a minute, and puts up a pop-up
/// the first time it sees a role taken.
/// </summary>
/// <remarks>
/// <para><strong>One pop-up per take.</strong> A take is remembered by its id, and the ids
/// are saved, so the same take read again a minute later, or after the companion restarts, does not
/// raise a second card. A pairing that is no longer live loses its latest standing.</para>
/// <para><strong>An unreadable answer changes nothing.</strong> The last standing stays, and the
/// next read is still a minute away, so a server that is out of reach is not asked every second.</para>
/// </remarks>
public sealed class StandingWatcher
{
    /// <summary>How long to wait between two reads of one server.</summary>
    public static readonly TimeSpan PollRate = TimeSpan.FromMinutes(1);

    private readonly IStandingClient _client;
    private readonly PopUps _popUps;
    private readonly IModbotClock _clock;
    private readonly Dictionary<string, Watched> _watched = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly List<string> _seenOrder = [];
    private readonly Action<IReadOnlyList<string>>? _saveSeen;

    /// <param name="seenBefore">The ids of takes a pop-up was shown for before this start, read back from where they were saved.</param>
    /// <param name="saveSeen">Saves the ids of the takes shown so far, so a restart does not show them again.</param>
    public StandingWatcher(
        IStandingClient client,
        PopUps popUps,
        IModbotClock clock,
        IEnumerable<string>? seenBefore = null,
        Action<IReadOnlyList<string>>? saveSeen = null)
    {
        _client = client;
        _popUps = popUps;
        _clock = clock;
        _saveSeen = saveSeen;

        foreach (var id in seenBefore ?? [])
            if (_seen.Add(id))
                _seenOrder.Add(id);
    }

    /// <summary>What was last read for that server, or null when nothing has been read yet.</summary>
    public StandingReport? Latest(string serverId)
    {
        lock (_gate)
            return _watched.TryGetValue(serverId, out var watched) ? watched.Latest : null;
    }

    /// <summary>
    /// Reads every live pairing whose minute is up, and forgets the ones that are no longer in the list.
    /// Called often; it does nothing until a read is due.
    /// </summary>
    public async Task PumpAsync(IReadOnlyList<ServerPairing> live, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(live);

        var now = _clock.UtcNow;
        var due = new List<ServerPairing>();

        lock (_gate)
        {
            foreach (var gone in _watched.Keys.Where(id => live.All(p => p.ServerId != id)).ToList())
                _watched.Remove(gone);

            foreach (var pairing in live)
            {
                if (!_watched.TryGetValue(pairing.ServerId, out var watched))
                {
                    watched = new Watched();
                    _watched[pairing.ServerId] = watched;
                }

                if (watched.NextRead is { } next && now < next)
                    continue;

                // Set before the read, so a slow server is not asked again while it is still answering.
                watched.NextRead = now + PollRate;
                due.Add(pairing);
            }
        }

        foreach (var pairing in due)
        {
            var standing = await _client.GetAsync(pairing, cancellationToken).ConfigureAwait(false);
            if (standing is null)
                continue;

            List<Modbot.Shared.Standing.StandingTaken> fresh = [];

            lock (_gate)
            {
                if (!_watched.TryGetValue(pairing.ServerId, out var watched))
                    continue; // forgotten while the read was out

                watched.Latest = standing;

                foreach (var taken in standing.Taken)
                    if (_seen.Add(taken.Id))
                    {
                        _seenOrder.Add(taken.Id);
                        fresh.Add(taken);
                    }
            }

            if (fresh.Count > 0)
            {
                List<string> remembered;
                lock (_gate)
                    remembered = [.. _seenOrder];

                _saveSeen?.Invoke(remembered);
            }

            foreach (var taken in fresh)
                _popUps.Show(PopUp.RoleTaken(taken, pairing.ManagedGroupName));
        }
    }

    private sealed class Watched
    {
        public StandingReport? Latest { get; set; }

        public DateTimeOffset? NextRead { get; set; }
    }
}
