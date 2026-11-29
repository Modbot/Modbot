using Modbot.Companion.CloudBackup;
using Modbot.Companion.Instances;
using Modbot.Companion.Journal;
using Modbot.Companion.Overlay;
using Modbot.Companion.Sounds;
using Modbot.Core.Time;

namespace Modbot.Companion.Presentation;

/// <summary>
/// Turns what the client read out of VRChat's log into a pop-up and a sound, for the kinds the
/// moderator has ticked.
/// </summary>
/// <remarks>
/// <para><strong>Why it exists.</strong> Before the Notifications card's filters there was nothing
/// to do here: the only card and the only bleep came from the paired server's flagged-join alert
/// and from the companion's own problems, both of which are raised elsewhere. A moderator can now
/// ask for a card or a bleep when anybody arrives, leaves, was already there, changes avatar, or
/// when VRChat's log stops, so something has to offer those to the two surfaces. All five are off
/// by default (notification filters design 2026-09-19 §4).</para>
/// <para><strong>It does not decide.</strong> Whether a card is drawn is
/// <see cref="PopUps.Wanted"/>'s answer and whether a sound plays is the sound's own; this only
/// puts the question, once per observation, so there is one gate per way and no second copy of the
/// rule here.</para>
/// <para><strong>Never the moderator themselves.</strong> Their own arrival and departure are
/// dropped, the same way the voice drops them — they were there. A stopped log is the exception,
/// because that one is about them and is the thing worth knowing.</para>
/// <para><strong>It reads nothing and sends nothing.</strong> It hears observations the engine has
/// already made and hands them to two things that play a sound and draw a card on this PC. No
/// server is told that either happened.</para>
/// </remarks>
public sealed class EventNotifier : IObservationSink
{
    /// <summary>
    /// How long a join waits for the person's trust rank and 18+ mark before it is told without
    /// them.
    /// </summary>
    /// <remarks>
    /// Both come from the paired server, which only hears of the person when this client reports
    /// them: two seconds after the join, then the server's answer. Five seconds covers that with
    /// room over, and is still soon enough to be about somebody who has just walked in.
    /// </remarks>
    public static readonly TimeSpan InfoWait = TimeSpan.FromSeconds(5);

    private readonly Func<string?> _moderatorId;
    private readonly Func<IReadOnlyCollection<string>>? _ownIds;
    private readonly Action<PopUp, NotificationKind>? _popUp;
    private readonly Action<NotificationKind, string?>? _sound;
    private readonly Func<ObservedPresence, PersonInfo?>? _infoOf;
    private readonly IModbotClock? _clock;
    private readonly Func<ObservedPresence, bool>? _infoComing;
    private readonly List<Held> _held = [];
    private readonly Lock _gate = new();

    /// <param name="moderatorId">The moderator's own VRChat id as the log last said, or null while unknown.</param>
    /// <param name="popUp">Where a card goes, or null when there is no notification overlay.</param>
    /// <param name="sound">Where a bleep is asked for, or null when this PC has no sound.</param>
    /// <param name="infoOf">
    /// A person's trust rank and 18+ mark as the paired server last said them, or null while it has
    /// said neither. Read from what the client already holds.
    /// </param>
    /// <param name="clock">
    /// What a held join is timed against. Null tells every join at once, as before there was
    /// anything to wait for.
    /// </param>
    /// <param name="infoComing">
    /// Whether the info can arrive at all: true while a paired server covers the instance the
    /// moderator is in. A join in an instance nobody's server watches is told at once.
    /// </param>
    /// <param name="ownIds">
    /// Every id the running VRChat clients are signed in as, when there can be more than one
    /// account. Each is the moderator's own, as <paramref name="moderatorId"/> is.
    /// </param>
    /// <param name="infoFor">
    /// <paramref name="infoOf"/> for the instance one observation happened in, used instead of it
    /// when given. With several VRChat clients running, a join is not always in the instance shown.
    /// </param>
    /// <param name="infoComingFor">
    /// <paramref name="infoComing"/> for the instance one observation happened in, used instead of
    /// it when given.
    /// </param>
    public EventNotifier(
        Func<string?> moderatorId,
        Action<PopUp, NotificationKind>? popUp = null,
        Action<NotificationKind, string?>? sound = null,
        Func<string, PersonInfo?>? infoOf = null,
        IModbotClock? clock = null,
        Func<bool>? infoComing = null,
        Func<IReadOnlyCollection<string>>? ownIds = null,
        Func<ObservedPresence, PersonInfo?>? infoFor = null,
        Func<ObservedPresence, bool>? infoComingFor = null)
    {
        _ownIds = ownIds;
        _moderatorId = moderatorId;
        _popUp = popUp;
        _sound = sound;
        _infoOf = infoFor
            ?? (infoOf is null ? null : observation => infoOf(observation.SubjectId));
        _clock = clock;
        _infoComing = infoComingFor
            ?? (infoComing is null ? null : _ => infoComing());
    }

    public void Offer(IReadOnlyList<ObservedPresence> observations)
    {
        ArgumentNullException.ThrowIfNull(observations);

        if (_popUp is null && _sound is null)
            return;

        var moderator = _moderatorId();
        var own = _ownIds?.Invoke();

        foreach (var observation in observations)
        {
            if (observation.Kind is not PresenceKind.LogStopped
                && (string.Equals(observation.SubjectId, moderator, StringComparison.Ordinal)
                    || own?.Contains(observation.SubjectId, StringComparer.Ordinal) == true))
            {
                continue;
            }

            if (NotificationFilters.KindOf(observation.Kind) is not { } kind)
                continue;

            var info = kind is NotificationKind.LogStopped ? null : _infoOf?.Invoke(observation);

            // A join whose info is not in yet, in an instance a paired server covers, waits for
            // it: the card and its sound go together, as soon as the info is in or the wait is up.
            // Everything else is told at once.
            if (kind is NotificationKind.Joined && info is null && _clock is { } clock && _infoComing?.Invoke(observation) == true)
            {
                lock (_gate)
                    _held.Add(new Held(observation, clock.UtcNow + InfoWait));

                continue;
            }

            Tell(observation, kind, info);
        }
    }

    /// <summary>
    /// Tells the joins that were waiting for the person's info: each one whose info has come in,
    /// and each one that has waited long enough. Called on a timer; does nothing when nothing is
    /// waiting.
    /// </summary>
    public void TellWaiting()
    {
        if (_clock is null)
            return;

        List<(ObservedPresence Observation, PersonInfo? Info)> ready = [];

        lock (_gate)
        {
            if (_held.Count == 0)
                return;

            var now = _clock.UtcNow;
            for (var i = 0; i < _held.Count; i++)
            {
                var held = _held[i];
                var info = _infoOf?.Invoke(held.Observation);
                if (info is null && now < held.Until)
                    continue;

                ready.Add((held.Observation, info));
                _held.RemoveAt(i--);
            }
        }

        foreach (var (observation, info) in ready)
            Tell(observation, NotificationKind.Joined, info);
    }

    /// <summary>How many joins are waiting for the person's info right now.</summary>
    public int Waiting
    {
        get
        {
            lock (_gate)
                return _held.Count;
        }
    }

    private void Tell(ObservedPresence observation, NotificationKind kind, PersonInfo? info)
    {
        _popUp?.Invoke(Card(observation, kind, info), kind);
        _sound?.Invoke(kind, observation.SubjectId);
    }

    private sealed record Held(ObservedPresence Observation, DateTimeOffset Until);

    /// <summary>
    /// The card one observation becomes.
    /// </summary>
    /// <remarks>
    /// The heading names what happened and the large line names who, which is the shape the
    /// flagged-join card already has. The id is the kind and the person, so the same person
    /// arriving twice restarts one card rather than stacking two. Every card about a person —
    /// joined, left, already there, changed avatar — carries the trust rank and Modbot's 18+ mark
    /// as themselves, not as words in <see cref="PopUp.Detail"/>, so the card can draw them the way
    /// the roster row and the audit log do: a dot in the rank's colour and a green chip. The
    /// avatar's name stays the small line. Somebody without the mark gets no chip, the way the
    /// Members list shows the badge only on those who have it.
    /// </remarks>
    public static PopUp Card(ObservedPresence observation, NotificationKind kind, PersonInfo? info = null)
    {
        ArgumentNullException.ThrowIfNull(observation);

        var who = string.IsNullOrWhiteSpace(observation.DisplayName)
            ? observation.SubjectId
            : observation.DisplayName;

        if (kind is NotificationKind.LogStopped)
        {
            return new PopUp(
                "log-stopped",
                "Modbot",
                SentJournal.Sentence(PresenceKind.LogStopped, who),
                null,
                PopUpTone.Problem);
        }

        var detail = kind is NotificationKind.ChangedAvatar ? observation.AvatarName : null;

        return new PopUp(
            $"{NotificationFilters.Word(kind)}:{observation.SubjectId}",
            NotificationFilters.Label(kind),
            who,
            detail,
            PopUpTone.Plain,
            info?.Rank,
            info?.EighteenPlus == true,
            observation.SubjectId,
            Instance: observation.Instance);
    }

    /// <summary>
    /// Fills in the trust rank and 18+ mark on person cards that are up without them, once the
    /// server has said them.
    /// </summary>
    /// <remarks>
    /// A card can go up before the server has heard of the person: a join whose wait ran out, or
    /// somebody already there when the moderator walked in. This client reports them, and the
    /// server's roster and live events carry the info a couple of seconds later. So the card is
    /// filled in where it stands, keeping its time. Any card that names who it is about is filled
    /// in, a flagged join's included. Called on the overlay's own tick.
    /// </remarks>
    public static void AddInfo(PopUps popUps, Func<string, PersonInfo?> infoOf)
    {
        ArgumentNullException.ThrowIfNull(infoOf);

        AddInfo(popUps, (who, _) => infoOf(who));
    }

    /// <summary>
    /// The same, with the instance each card is about handed over with the person, or null on a card
    /// that names none. With several VRChat clients running, what a server said in one instance is
    /// not for a card about another.
    /// </summary>
    public static void AddInfo(PopUps popUps, Func<string, InstanceLocation?, PersonInfo?> infoOf)
    {
        ArgumentNullException.ThrowIfNull(popUps);
        ArgumentNullException.ThrowIfNull(infoOf);

        // Each half on its own: a flagged card can go up with the rank the alert carried and get
        // its 18+ chip once the server has read the profile. What is already on a card stays.
        popUps.Amend(card =>
        {
            if ((card.Rank is not null && card.EighteenPlus) || card.SubjectId is not { } who)
                return card;

            if (infoOf(who, card.Instance) is not { } info)
                return card;

            return card with
            {
                Rank = card.Rank ?? info.Rank,
                EighteenPlus = card.EighteenPlus || info.EighteenPlus == true,
            };
        });
    }
}
