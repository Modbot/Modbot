using Modbot.Api.Features.AutomaticRoles;
using Modbot.Core.Live;

namespace Modbot.Api.Features.Companion.Alerts;

/// <summary>
/// Which instances each paired device was last standing in, so an alert can be sent to the
/// moderators who can act on it and to nobody else.
/// </summary>
/// <remarks>
/// <para><strong>Why this exists.</strong> A flagged-user alert is only actionable to a moderator
/// who is in that instance. Raising it to every paired device instead spent a round trip per device
/// per alert to deliver something all but one of them would discard — and, worse, told every other
/// moderator's machine which instance a colleague was standing in and who had just walked into it.
/// That is one moderator's context handed to devices with no reason to hold it, which is a
/// data-minimisation problem before it is a bandwidth one.</para>
/// <para><strong>It is not a presence channel, and must not become one.</strong> Nothing is sent to
/// obtain any of this: every entry is a by-product of a request the device was already making for
/// another reason — an ingest batch, which names the instance its events came from, or the
/// overlay's roster read, which names the instance it is showing. No new field on the wire, no new
/// endpoint, no extra request, and nothing a paused client discloses. The alternative — having the
/// overlay's long poll declare its location every thirty seconds — was rejected for exactly that
/// reason: it would be a second, slower presence report under a different name, and one that kept
/// reporting a moderator's whereabouts after they had paused everything else.</para>
/// <para><strong>One PC can be in several instances at once</strong>, because it can run any number
/// of VRChat clients. So a device holds a set of instances, and beside each one the accounts of
/// that PC's clients known to be there: an event says which client's log it came from. A request
/// that names no account, such as a roster read, adds or refreshes its instance and drops nothing.
/// One client is in one instance at a time, so a report that it is in one takes its account out of
/// every other. An instance whose accounts have all gone that way is dropped; one where another
/// client of the PC is known to be stays. An app built before events named an account runs one
/// client, so each of its reports replaces the whole set. The exception is a saved clip: it can be
/// sent long after its client has moved on, so every saved clip, with or without an account, drops
/// nothing.</para>
/// <para><strong>A client's own leave is a report of the instance it left.</strong> It may have gone
/// somewhere nothing is reported from, such as a home world, and a ban made from that instance just
/// afterwards should still ask for a clip. So the instance stays, counted from the leave, until it
/// expires, that account is reported in another, or VRChat's log stops there. A leave of one of the
/// PC's accounts that only another client's log reports takes that account out of the instance and
/// shows the reporting client there.</para>
/// <para>A report that VRChat's log stopped (<c>LogStopped</c>) says that no running client of the
/// PC is left in the instance it names. It may be a late one, dated when the PC left, so that one
/// instance is forgotten and the others stay. From an app that names no account it forgets the whole
/// device, which can no longer see anywhere. That is still a by-product of a batch, not a location
/// report.</para>
/// <para><strong>Nothing here is durable, and nothing here is a fact.</strong> This is in-memory
/// routing state for one push channel, sitting beside the queues it routes into. Presence history
/// lives in the fact log; this is a hint about the present and is allowed to be wrong. It is never
/// written down, never queried, and lost on restart, which costs one refresh.</para>
/// <para><strong>It expires, because the ordinary way a session ends is that it stops.</strong> A
/// client whose VRChat was closed, crashed or slept sends no goodbye — the log simply stops and so
/// does the client. Each instance is remembered from its own last report, and one that has not been
/// named recently is forgotten rather than being credited to the device forever. A device with none
/// left is treated as somewhere unknown and told nothing.</para>
/// </remarks>
public sealed class DeviceLocations
{
    /// <summary>
    /// How long a device is believed to still be in an instance after it last reported from it.
    /// </summary>
    /// <remarks>
    /// <para>A running overlay re-reads its instance roster every twenty seconds and an active
    /// client batches at least every thirty, so ten minutes is on the order of thirty missed
    /// refreshes: well past "this client has gone away" and nowhere near "they might still be
    /// standing there".</para>
    /// <para>Erring long is the safer direction. Too generous costs one alert delivered to a device
    /// that has moved, which that client's own filter discards — it shows a card only for the
    /// instance it is actually in, precisely because it cannot trust a server to have filtered
    /// correctly. Too tight costs a missed alert, which is the whole point of the channel.</para>
    /// </remarks>
    public static readonly TimeSpan RememberedFor = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The most instances remembered for one device. Far more than one PC runs clients for, so it
    /// only stops a client that keeps naming new instances from growing the set without end. The
    /// one reported longest ago makes way.
    /// </summary>
    public const int MaxInstancesPerDevice = 32;

    /// <summary>
    /// The most accounts remembered in one of a device's instances. Far more than one PC runs
    /// clients for, so it only stops a device that keeps naming new accounts from growing the set
    /// without end. An account past it still places the instance, but is not remembered there.
    /// </summary>
    public const int MaxAccountsPerInstance = 32;

    private readonly Dictionary<Guid, List<Place>> _known = [];
    private readonly Lock _gate = new();
    private readonly AutomaticRoleSignal? _signal;

    /// <param name="signal">Told when a device gains or loses an instance, so the automatic roles job looks at once.</param>
    public DeviceLocations(AutomaticRoleSignal? signal = null)
    {
        _signal = signal;
    }

    /// <summary>
    /// Notes that this device just named this instance in a request it was making anyway, without
    /// saying which of its clients is there. The device's other instances are left as they are.
    /// </summary>
    /// <remarks>
    /// <para><strong>The instance is its world and its number, and neither alone.</strong> A number
    /// is only unique inside one world, so a device that names its world is placed by both. A
    /// client built before it sent one names the number alone and is placed by that, as it always
    /// was; an empty world counts as none.</para>
    /// </remarks>
    public void Record(Guid deviceId, string instanceId, DateTimeOffset now, string? worldId = null)
    {
        if (instanceId is not { Length: > 0 })
            return;

        bool changed;
        lock (_gate)
        {
            changed = Sweep(now);
            var places = PlacesOf(deviceId);
            Trim(places, keep: Refresh(places, instanceId, Named(worldId), now, ref changed));
        }

        Tell(changed);
    }

    /// <summary>
    /// Notes an ingested event from this instance. <paramref name="signedInAs"/> is the account of
    /// the client whose log reported it: that client is here and nowhere else. With no account the
    /// app runs one client, and this instance replaces whatever the device had.
    /// </summary>
    /// <remarks>
    /// A client replaying an offline buffer names the instance those observations came from, which
    /// it may since have left. That is left uncorrected on purpose: guessing at which reports are
    /// "current enough" would add a second threshold nobody can tune, and the error it would guard
    /// against is one stale alert that the receiving client already drops.
    /// </remarks>
    public void RecordReport(
        Guid deviceId, string instanceId, DateTimeOffset now, string? worldId, string? signedInAs)
    {
        if (instanceId is not { Length: > 0 })
            return;

        bool changed;
        lock (_gate)
        {
            changed = Sweep(now);

            if (signedInAs is { Length: > 0 })
                PlaceClient(PlacesOf(deviceId), instanceId, Named(worldId), now, signedInAs, ref changed);
            else
                ReplaceAll(deviceId, instanceId, Named(worldId), now, ref changed);
        }

        Tell(changed);
    }

    /// <summary>
    /// Notes that the client signed in as <paramref name="signedInAs"/> went away or came back in this
    /// instance, and that it is there. Away is counted from <paramref name="since"/>, the time the
    /// client gave, so that <see cref="DevicesAttending"/> can leave out a device whose moderators have
    /// all been away for <see cref="InstanceWatching.AwayAfter"/>.
    /// </summary>
    /// <remarks>
    /// Away lasts until that account says it is back or is reported anywhere else, which ends its stay
    /// in this instance. Not a new kind of location report: it is by-product of a batch, like the rest.
    /// </remarks>
    public void RecordAway(
        Guid deviceId, string instanceId, DateTimeOffset now, string? worldId, string signedInAs, bool away, DateTimeOffset since)
    {
        if (instanceId is not { Length: > 0 })
            return;

        var world = Named(worldId);
        bool changed;
        lock (_gate)
        {
            changed = Sweep(now);
            var places = PlacesOf(deviceId);
            PlaceClient(places, instanceId, world, now, signedInAs, ref changed);

            var here = Find(places, instanceId, world)!;
            if (away)
                here.AwaySince.TryAdd(signedInAs, since);
            else
                here.AwaySince.Remove(signedInAs);
        }

        Tell(changed);
    }

    /// <summary>
    /// Notes an ingested leave: <paramref name="subjectId"/> left this instance, as reported by the
    /// log of the client signed in as <paramref name="signedInAs"/>.
    /// </summary>
    /// <remarks>
    /// <para>A client's own leave adds or refreshes the instance it left, with that client's account,
    /// and changes none of the others: where it went is for a later report to say.</para>
    /// <para>A leave about anybody else, or one read by another client's log, shows that the reporting
    /// client is here, and the one who left is no longer counted here. With no account the app runs
    /// one client, and a leave is treated as any other report from it.</para>
    /// </remarks>
    public void RecordLeave(
        Guid deviceId, string instanceId, DateTimeOffset now, string? worldId, string subjectId, string? signedInAs)
    {
        if (instanceId is not { Length: > 0 })
            return;

        if (signedInAs is not { Length: > 0 })
        {
            RecordReport(deviceId, instanceId, now, worldId, signedInAs);
            return;
        }

        var world = Named(worldId);
        bool changed;
        lock (_gate)
        {
            changed = Sweep(now);
            var places = PlacesOf(deviceId);

            if (string.Equals(subjectId, signedInAs, StringComparison.Ordinal))
            {
                var left = Refresh(places, instanceId, world, now, ref changed);
                Remember(left, signedInAs);
                left.AwaySince.Remove(signedInAs);
                Trim(places, keep: left);
            }
            else
            {
                if (Find(places, instanceId, world) is { } stayed)
                    TakeOut(stayed, subjectId);

                PlaceClient(places, instanceId, world, now, signedInAs, ref changed);
            }
        }

        Tell(changed);
    }

    /// <summary>
    /// Whether this device is believed to be standing in this instance right now.
    /// </summary>
    /// <remarks>
    /// <para>True when any of the device's clients is there.</para>
    /// <para>A device that has never said where it is answers <c>false</c>, so an alert reaches nobody
    /// rather than everybody. That is the right default for the same reason the client filters
    /// again on receipt: the failure worth designing against is context reaching somewhere it was
    /// not needed, not a card arriving a refresh late.</para>
    /// <para><strong>The world counts when both sides know it.</strong> A device that named its
    /// world is in an instance of that world and no other, whatever the number. A device that named
    /// only a number (an older client) is matched by the number alone, as before, and so is a
    /// question that names no world.</para>
    /// </remarks>
    public bool IsIn(Guid deviceId, string instanceId, DateTimeOffset now, string? worldId = null)
    {
        lock (_gate)
        {
            return _known.TryGetValue(deviceId, out var places) && IsAmong(places, instanceId, now, worldId);
        }
    }

    /// <summary>
    /// Every instance this device is believed to be in right now, by the same expiry as
    /// <see cref="IsIn"/>; empty when it has not said where it is recently. The world is null for
    /// a client that named the number alone.
    /// </summary>
    public IReadOnlyList<(string InstanceId, string? WorldId)> Where(Guid deviceId, DateTimeOffset now)
    {
        lock (_gate)
        {
            return _known.TryGetValue(deviceId, out var places)
                ? [.. places.Where(place => IsCurrent(place, now)).Select(place => (place.InstanceId, place.WorldId))]
                : [];
        }
    }

    /// <summary>
    /// Every device believed to be standing in this instance right now, by the same rule as
    /// <see cref="IsIn"/>.
    /// </summary>
    /// <remarks>
    /// For telling the staff in one instance that something there changed. Like an alert, nobody
    /// who has not recently said where they are is on it.
    /// </remarks>
    public IReadOnlyList<Guid> DevicesIn(string instanceId, DateTimeOffset now, string? worldId = null)
    {
        lock (_gate)
        {
            return [.. _known.Where(pair => IsAmong(pair.Value, instanceId, now, worldId)).Select(pair => pair.Key)];
        }
    }

    /// <summary>
    /// The devices <see cref="DevicesIn"/> names, less those whose moderators there have all been away
    /// for <see cref="InstanceWatching.AwayAfter"/> or longer.
    /// </summary>
    /// <remarks>
    /// A device with an account here that is not away counts, and so does one that has not said who is
    /// there (an older app): away is only believed from a client that said it.
    /// </remarks>
    public IReadOnlyList<Guid> DevicesAttending(string instanceId, DateTimeOffset now, string? worldId = null)
    {
        lock (_gate)
        {
            return [.. _known
                .Where(pair => pair.Value.Any(place => IsCurrent(place, now)
                    && IsSame(place, instanceId, worldId)
                    && !IsAway(place, now)))
                .Select(pair => pair.Key)];
        }
    }

    /// <summary>
    /// Whether any device is believed to be standing in an instance right now, by the same expiry
    /// as <see cref="IsIn"/>. For pacing the audit-log read, which needs no instance name.
    /// </summary>
    public bool AnyIn(DateTimeOffset now)
    {
        lock (_gate)
        {
            return _known.Values.Any(places => places.Any(place => IsCurrent(place, now)));
        }
    }

    /// <summary>
    /// Forgets one of a device's instances and keeps the others. Called when no client of that PC
    /// is left in it.
    /// </summary>
    public void Forget(Guid deviceId, string instanceId, string? worldId)
    {
        var changed = false;
        lock (_gate)
        {
            if (_known.TryGetValue(deviceId, out var places))
            {
                changed = places.RemoveAll(place => IsSame(place, instanceId, Named(worldId))) > 0;
                if (places.Count == 0)
                    _known.Remove(deviceId);
            }
        }

        Tell(changed);
    }

    /// <summary>Forgets a device and every instance it was in. Called when its token is revoked.</summary>
    public void Forget(Guid deviceId)
    {
        bool changed;
        lock (_gate)
            changed = _known.Remove(deviceId);

        Tell(changed);
    }

    private void Tell(bool changed)
    {
        if (changed)
            _signal?.Tell();
    }

    // Swept on a write rather than on a timer. The set is bounded by a group's staff list, so
    // walking it costs nothing, and a background sweep would be machinery for a dictionary with
    // a dozen entries in it.
    private bool Sweep(DateTimeOffset now)
    {
        var removed = false;
        foreach (var (id, places) in _known)
        {
            removed |= places.RemoveAll(place => !IsCurrent(place, now)) > 0;
            if (places.Count == 0)
                _known.Remove(id);
        }

        return removed;
    }

    private List<Place> PlacesOf(Guid deviceId)
    {
        if (!_known.TryGetValue(deviceId, out var places))
            _known[deviceId] = places = [];

        return places;
    }

    private static Place Refresh(
        List<Place> places, string instanceId, string? worldId, DateTimeOffset now, ref bool changed)
    {
        var place = Find(places, instanceId, worldId);
        if (place is null)
        {
            place = new Place(instanceId);
            places.Add(place);
            changed = true;
        }

        // Whichever report named the world, it is kept.
        place.WorldId ??= worldId;
        place.At = now;
        return place;
    }

    private static void PlaceClient(
        List<Place> places, string instanceId, string? worldId, DateTimeOffset now, string account, ref bool changed)
    {
        var here = Refresh(places, instanceId, worldId, now, ref changed);
        Remember(here, account);

        // One client is in one instance, so a client that moved without a leave is taken out of
        // the one before. Only an instance this account was in can be dropped here.
        if (places.RemoveAll(other => other != here && TakeOut(other, account) && other.Accounts.Count == 0) > 0)
            changed = true;

        Trim(places, keep: here);
    }

    // An account that leaves an instance is no longer away in it.
    private static bool TakeOut(Place place, string account)
    {
        place.AwaySince.Remove(account);
        return place.Accounts.Remove(account);
    }

    // Every account known to be here has been away long enough.
    private static bool IsAway(Place place, DateTimeOffset now)
        => place.AwaySince.Count > 0
            && place.Accounts.All(account => place.AwaySince.TryGetValue(account, out var since)
                && now - since >= InstanceWatching.AwayAfter);

    private static void Remember(Place place, string account)
    {
        if (place.Accounts.Count < MaxAccountsPerInstance)
            place.Accounts.Add(account);
    }

    // Only ever follows an addition, which has already marked the set as changed.
    private static void Trim(List<Place> places, Place keep)
    {
        while (places.Count > MaxInstancesPerDevice)
            places.Remove(places.Where(place => place != keep).MinBy(place => place.At)!);
    }

    private void ReplaceAll(Guid deviceId, string instanceId, string? worldId, DateTimeOffset now, ref bool changed)
    {
        var places = PlacesOf(deviceId);
        if (places is not [var only] || only.InstanceId != instanceId || only.WorldId != worldId)
            changed = true;

        places.Clear();
        places.Add(new Place(instanceId) { WorldId = worldId, At = now });
    }

    // The one naming the same world first; failing that, the latest that could be the same one.
    private static Place? Find(List<Place> places, string instanceId, string? worldId)
        => places.FirstOrDefault(place => place.InstanceId == instanceId && place.WorldId == worldId)
            ?? places.Where(place => IsSame(place, instanceId, worldId)).MaxBy(place => place.At);

    private static string? Named(string? worldId) => worldId is { Length: > 0 } ? worldId : null;

    private static bool IsCurrent(Place place, DateTimeOffset now) => now - place.At <= RememberedFor;

    private static bool IsSame(Place place, string instanceId, string? worldId)
        => string.Equals(place.InstanceId, instanceId, StringComparison.Ordinal)
            && (place.WorldId is null
                || worldId is not { Length: > 0 }
                || string.Equals(place.WorldId, worldId, StringComparison.Ordinal));

    private static bool IsAmong(List<Place> places, string instanceId, DateTimeOffset now, string? worldId)
        => places.Any(place => IsCurrent(place, now) && IsSame(place, instanceId, worldId));

    /// <summary>One instance a device is in, and which of its accounts are known to be there.</summary>
    private sealed class Place(string instanceId)
    {
        public string InstanceId { get; } = instanceId;

        public string? WorldId { get; set; }

        public DateTimeOffset At { get; set; }

        public HashSet<string> Accounts { get; } = new(StringComparer.Ordinal);

        /// <summary>When each of those accounts went away here, for the ones that are.</summary>
        public Dictionary<string, DateTimeOffset> AwaySince { get; } = new(StringComparer.Ordinal);
    }
}
