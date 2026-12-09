using Modbot.Companion.Instances;
using Modbot.Companion.Presentation;
using Modbot.Companion.Sounds;
using Modbot.Core.Time;
using Modbot.Core.Users;
using Modbot.Shared.HeadsUps;
using Modbot.Shared.Standing;

namespace Modbot.Companion.Overlay;

/// <summary>How loud a pop-up is: it decides the colour, and nothing else.</summary>
public enum PopUpTone
{
    /// <summary>Something happened. A moderator's own action, a person arriving.</summary>
    Plain,

    /// <summary>Something is wrong with Modbot itself: a rejected token, a server out of reach.</summary>
    Problem,

    /// <summary>The one that matters: a flagged person has walked in.</summary>
    Flagged,
}

/// <summary>
/// The two buttons on a pop-up that asks something. The only pop-up with any is the update prompt
/// (<see cref="UpdatePrompt"/>).
/// </summary>
/// <param name="Yes">The first button's words, which does the thing.</param>
/// <param name="No">The second button's words, which leaves it for later.</param>
public sealed record PopUpAsk(string Yes, string No);

/// <summary>
/// One short-lived pop-up on the notification overlay.
/// </summary>
/// <param name="Id">
/// What makes two pop-ups the same thing. The same id twice does not stack up a second card; it
/// restarts the first one's time.
/// </param>
/// <param name="Heading">The line above, in small dim text. Usually the group.</param>
/// <param name="Body">The line that matters, large.</param>
/// <param name="Detail">One more line, or null.</param>
/// <param name="Rank">
/// The person's VRChat trust rank, drawn as the roster row draws it: a dark pill with only a dot
/// in the rank's own colour, no words. Null on every card that is not about a person, and on a
/// person's card until the server has said it.
/// </param>
/// <param name="EighteenPlus">
/// Whether the person carries Modbot's 18+ mark, drawn as the roster row's green chip. False
/// draws nothing, the way the Members list shows the badge only on those who have it.
/// </param>
/// <param name="SubjectId">
/// Who the card is about, so their rank and 18+ mark can be written onto it once the server has
/// said them. Null on a card that is about nobody in particular.
/// </param>
/// <param name="Ask">
/// The buttons, or null on every card that only tells. A card with buttons stays until somebody
/// presses one: it is not dropped when its time is up, when the stack is full of newer cards, or
/// by <see cref="PopUps.ClearAll"/>.
/// </param>
/// <param name="Instance">
/// The instance the person on the card is in, so their rank and 18+ mark are read for that
/// instance when more than one VRChat client is running. Null reads them for the instance shown.
/// </param>
/// <remarks>
/// The rank and the mark are kept as what they are rather than written into <paramref name="Detail"/>,
/// because a line of text has nowhere to hold the rank's colour.
/// </remarks>
public sealed record PopUp(
    string Id,
    string Heading,
    string Body,
    string? Detail,
    PopUpTone Tone,
    TrustRank? Rank = null,
    bool EighteenPlus = false,
    string? SubjectId = null,
    PopUpAsk? Ask = null,
    InstanceLocation? Instance = null)
{
    /// <summary>Whether the card has a rank or an 18+ mark to draw.</summary>
    public bool HasPersonInfo => Rank is not null || EighteenPlus;

    /// <summary>
    /// The card a flagged join becomes. One shape wherever it is raised: the overlay's live loop,
    /// and the Debug page's test events.
    /// </summary>
    /// <param name="groupLabel">What the panel calls the group whose server raised it, or null.</param>
    /// <param name="info">The person's rank and 18+ mark as already held, or null.</param>
    public static PopUp FlaggedJoin(FlaggedJoinAlert alert, string? groupLabel, PersonInfo? info)
    {
        ArgumentNullException.ThrowIfNull(alert);

        // A possible crash is about the instance, not a person: the people it names are on the main
        // panel's card, where each can be tapped. The pop-up says how many and who.
        if (alert.IsCrash)
        {
            var names = (alert.People ?? []).Select(p => p.DisplayName ?? p.SubjectId).ToList();

            return new PopUp(
                "alert:" + alert.AlertId,
                groupLabel is { Length: > 0 } crashLabel ? "Possible crash · " + crashLabel : "Possible crash",
                alert.Reason,
                names.Count == 0 ? null : string.Join(", ", names),
                PopUpTone.Flagged);
        }

        return new PopUp(
            "alert:" + alert.AlertId,
            groupLabel is { Length: > 0 } label ? "Flagged user joined · " + label : "Flagged user joined",
            alert.DisplayName ?? alert.SubjectId,
            alert.Reason,
            PopUpTone.Flagged,
            alert.TrustRank ?? info?.Rank,
            info?.EighteenPlus == true,
            alert.SubjectId);
    }

    /// <summary>
    /// The card a heads-up another moderator placed becomes. One shape wherever it is raised: the
    /// overlay's roster read, and the Debug page's test events.
    /// </summary>
    /// <param name="about">Who or where it is about, or null for the instance itself.</param>
    /// <param name="text">What the moderator wrote, or null.</param>
    /// <param name="info">The person's rank and 18+ mark when it is about a person, or null.</param>
    public static PopUp HeadsUp(string id, HeadsUpKind kind, string placedBy, string? about, string? text, PersonInfo? info)
        => new(
            "heads-up:" + id,
            HeadsUpRules.Name(kind) + " · " + placedBy,
            about ?? text ?? HeadsUpRules.Name(kind),
            about is null ? null : text,
            PopUpTone.Plain,
            info?.Rank,
            info?.EighteenPlus == true);

    /// <summary>
    /// The card a role Modbot took from the owner becomes: which role, and which condition failed,
    /// in the same plain words the audit log uses. One id per take, so a take seen twice is one card.
    /// </summary>
    /// <param name="groupLabel">What the panel calls the group whose server took it, or null.</param>
    public static PopUp RoleTaken(StandingTaken taken, string? groupLabel)
    {
        ArgumentNullException.ThrowIfNull(taken);

        return new PopUp(
            "role-taken:" + taken.Id,
            groupLabel is { Length: > 0 } label ? "Role taken · " + label : "Role taken",
            taken.Role,
            taken.Reason,
            PopUpTone.Problem);
    }
}

/// <summary>
/// The pop-ups the notification overlay is showing, and when each one's time is up.
/// </summary>
/// <remarks>
/// <para><strong>Nothing is queued.</strong> A pop-up is about a moment; one shown later
/// interrupts a moderator with news from twenty minutes ago, about an instance that has since
/// emptied. When more arrive than there is room for, the oldest goes, not the newest.</para>
/// <para><strong>Nothing here is transmitted, and nothing here is read from a server.</strong>
/// These are made by the client out of what it already holds, and they live in memory until their
/// time is up.</para>
/// <para><strong>The moderator's filters are asked here.</strong> <see cref="Wanted"/> is the
/// pop-up column of the Tell me about card, so every card in the client passes one gate rather
/// than each caller remembering to ask (notification filters design 2026-09-19 §5).</para>
/// </remarks>
public sealed class PopUps
{
    private readonly IModbotClock _clock;
    private readonly List<Shown> _shown = [];
    private readonly Lock _gate = new();

    private readonly FlaggedJoinMemory _flaggedJoins;

    public PopUps(IModbotClock clock)
    {
        _clock = clock;
        _flaggedJoins = new FlaggedJoinMemory(clock);
    }

    /// <summary>
    /// How long a pop-up is kept at all. Set from settings, and changed while running.
    /// </summary>
    /// <remarks>
    /// There is more than one surface a pop-up can appear on — the headset's notification overlay
    /// and the one on a monitor — and each has its own number of seconds. This is the longest of
    /// them, so a card is dropped only once nobody wants it any more; a surface that shows it for
    /// less says so when it asks (<see cref="Current(TimeSpan)"/>).
    /// </remarks>
    public TimeSpan Dwell { get; set; } = NotifyOverlaySettings.Default.Dwell;

    /// <summary>
    /// At most this many are kept at once. It follows how tall the taller pop-up panel, the
    /// headset's or the screen's, has been made.
    /// </summary>
    public int MostAtOnce { get; set; } = NotifyOverlaySettings.MostPopUpsAtOnce;

    /// <summary>
    /// Whether the moderator wants a card for this kind. Set from settings, and read at the moment
    /// of showing, so a tick changed mid-session takes effect at once. Null lets everything
    /// through.
    /// </summary>
    public Func<NotificationKind, bool>? Wanted { get; set; }

    /// <summary>
    /// Puts one up, newest first. The same id again restarts its time rather than stacking.
    /// </summary>
    /// <param name="kind">
    /// What happened, so the moderator's filters can be asked. Null for a card that is not a
    /// notification — the overlay preview and the sample screens — which is never filtered.
    /// </param>
    /// <remarks>
    /// A flagged join that is shown takes the same person's plain "Joined" card away if it is up,
    /// and a plain "Joined" for them that comes just after it is not shown. A flagged join the
    /// moderator's filters refused does neither, so the plain card stays.
    /// </remarks>
    public void Show(PopUp popUp, NotificationKind? kind = null)
    {
        ArgumentNullException.ThrowIfNull(popUp);

        // A leave is seen whether or not the moderator wants its card: the next join is a new
        // arrival, not the one a flagged alert already told.
        if (kind is NotificationKind.Left && popUp.SubjectId is { Length: > 0 } leaver)
        {
            lock (_gate)
                _flaggedJoins.Forget(leaver);
        }

        if (kind is { } asked && Wanted is { } wanted && !wanted(asked))
            return;

        lock (_gate)
        {
            var now = _clock.UtcNow;

            if (popUp.SubjectId is { Length: > 0 } who)
            {
                if (kind is NotificationKind.FlaggedJoin)
                {
                    _flaggedJoins.Note(who);
                    _shown.RemoveAll(s => s.Kind is NotificationKind.Joined
                        && string.Equals(s.PopUp.SubjectId, who, StringComparison.Ordinal));
                }
                else if (kind is NotificationKind.Joined && _flaggedJoins.Recent(who))
                {
                    return;
                }
            }

            _shown.RemoveAll(s => string.Equals(s.PopUp.Id, popUp.Id, StringComparison.Ordinal));
            _shown.Insert(0, new Shown(popUp, now, kind));

            // The oldest that only tells goes first; a card that asks waits to be answered.
            while (_shown.Count > Math.Max(1, MostAtOnce))
            {
                var oldest = _shown.FindLastIndex(s => s.PopUp.Ask is null);
                _shown.RemoveAt(oldest >= 0 ? oldest : _shown.Count - 1);
            }
        }
    }

    /// <summary>
    /// Changes the words on cards that are already up, keeping their place and their time. A
    /// change that would give a card a different id is ignored.
    /// </summary>
    /// <remarks>
    /// For something learned after the card went up — a person's trust rank, which the server
    /// only knows once this client has reported them. Showing the card again would restart its
    /// time and move it to the top; filling it in does neither.
    /// </remarks>
    public void Amend(Func<PopUp, PopUp> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        lock (_gate)
        {
            for (var i = 0; i < _shown.Count; i++)
            {
                var was = _shown[i].PopUp;
                var now = change(was);

                if (now != was && string.Equals(now.Id, was.Id, StringComparison.Ordinal))
                    _shown[i] = _shown[i] with { PopUp = now };
            }
        }
    }

    /// <summary>Takes one away early, by id.</summary>
    public void Clear(string id)
    {
        lock (_gate)
            _shown.RemoveAll(s => string.Equals(s.PopUp.Id, id, StringComparison.Ordinal));
    }

    /// <summary>
    /// Takes them all away: leaving an instance, or the overlay being switched off. A card that
    /// asks stays, because what it asks is not about the instance; <see cref="Clear"/> takes it.
    /// </summary>
    public void ClearAll()
    {
        lock (_gate)
            _shown.RemoveAll(s => s.PopUp.Ask is null);
    }

    /// <summary>
    /// What to draw now, newest first, with anything whose time is up already dropped. Empty means
    /// the notification overlay draws nothing at all.
    /// </summary>
    public IReadOnlyList<PopUp> Current() => Current(Dwell);

    /// <summary>
    /// The same, for a surface that shows a pop-up for its own number of seconds.
    /// </summary>
    /// <remarks>
    /// <para>Asking for longer than <see cref="Dwell"/> gets <see cref="Dwell"/>: what has already
    /// been dropped is gone, and nothing is queued.</para>
    /// <para>A card shown more than its time "after" now goes too. That only happens when this
    /// PC's clock is set back, and without it the card would stay up for as long as the clock was
    /// moved.</para>
    /// </remarks>
    public IReadOnlyList<PopUp> Current(TimeSpan dwell) => Current(dwell, int.MaxValue);

    /// <summary>
    /// The same, for a surface with room for only <paramref name="most"/> cards: the newest ones.
    /// </summary>
    /// <remarks>
    /// Either panel can be made taller, and then it has room for more than the other does. The
    /// cards the smaller surface has no room for stay up here until their time is up.
    /// </remarks>
    public IReadOnlyList<PopUp> Current(TimeSpan dwell, int most)
    {
        lock (_gate)
        {
            var now = _clock.UtcNow;
            _shown.RemoveAll(s => s.PopUp.Ask is null && (now - s.ShownAt >= Dwell || s.ShownAt - now >= Dwell));
            var up = _shown.Where(s => s.PopUp.Ask is not null || (now - s.ShownAt < dwell && s.ShownAt - now < dwell)).ToList();

            // A card that asks is never left out for room: it stays until it is answered, and the
            // newest of the others fill what room is left.
            var room = Math.Max(1, most);
            var asking = up.Count(s => s.PopUp.Ask is not null);
            var tells = Math.Max(0, room - asking);
            var kept = new HashSet<Shown>(up.Where(s => s.PopUp.Ask is not null).Concat(up.Where(s => s.PopUp.Ask is null).Take(tells)));
            return [.. up.Where(kept.Contains).Select(s => s.PopUp)];
        }
    }

    /// <summary>
    /// How long a card still has on a surface that shows cards for <paramref name="dwell"/>, or
    /// null when it is not up. For the test remote, which says what each surface is showing.
    /// </summary>
    public TimeSpan? TimeLeft(string id, TimeSpan dwell)
    {
        lock (_gate)
        {
            var now = _clock.UtcNow;
            var shown = _shown.FirstOrDefault(s => string.Equals(s.PopUp.Id, id, StringComparison.Ordinal));
            if (shown is null)
                return null;

            var left = shown.ShownAt + (dwell < Dwell ? dwell : Dwell) - now;
            return left > TimeSpan.Zero ? left : null;
        }
    }

    private sealed record Shown(PopUp PopUp, DateTimeOffset ShownAt, NotificationKind? Kind);
}
