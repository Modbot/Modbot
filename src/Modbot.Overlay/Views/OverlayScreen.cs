using Modbot.Companion.Clips;
using Modbot.Companion.Overlay;
using Modbot.Companion.Talk;

namespace Modbot.Overlay.Views;

/// <summary>A point on the panel as fractions: 0 at the left or top edge, 1 at the right or bottom.</summary>
public readonly record struct PanelCursor(float Across, float Down);

/// <summary>One of the instances the running VRChat clients are in, as the panel offers it.</summary>
/// <param name="Client">
/// The client that choosing this entry follows, named by its log file. Handed back to the drive loop;
/// never drawn.
/// </param>
/// <param name="Label">The world's name.</param>
/// <param name="Shown">Whether this is the instance the panel is showing.</param>
/// <param name="Number">
/// The instance number, only when two names are the same. Kept apart from the name so that cutting a
/// long name short can never cut off the one part that tells the two apart.
/// </param>
public sealed record InstanceChoice(string Client, string Label, bool Shown, string? Number = null);

/// <summary>The Find box on the panel.</summary>
/// <param name="Open">Whether the box is showing.</param>
/// <param name="Text">What is typed in it.</param>
/// <param name="Matches">The people found, best first, at most five.</param>
/// <param name="Done">False while the server's answer is still on its way, so "no matches" is not said too early.</param>
/// <param name="Mic">
/// The speech button's state, set by the panel's host (the drive loop knows nothing of speech). Null
/// leaves the box without a speech button.
/// </param>
public sealed record FindBox(bool Open, string Text, IReadOnlyList<FoundPerson> Matches, bool Done, ChatMicScreen? Mic = null);

/// <summary>Which screen of the main panel is showing.</summary>
/// <remarks>
/// Three to move between by the tabs across the top and by tapping a roster row, and a fourth the
/// panel picks for itself. Reading is fine in VR; scrolling and typing are hostile, so each screen
/// is one short list or one short card rather than a page that has to be worked through (two
/// overlay modes design §3).
/// </remarks>
public enum OverlayPage
{
    /// <summary>Who is in the instance. Where the panel opens.</summary>
    Instance,

    /// <summary>What the live link has heard here, newest first.</summary>
    Events,

    /// <summary>Where the wearer stands on the automatic roles: a tick or a cross for each condition.</summary>
    Standing,

    /// <summary>One person, opened by tapping their row.</summary>
    Person,

    /// <summary>The group's rules by number and title.</summary>
    Rules,

    /// <summary>One rule, opened by tapping its row.</summary>
    Rule,

    /// <summary>
    /// Four big lines for a panel worn on a wrist. Not a tab: the panel is on this screen exactly
    /// while it is worn on a hand, and on one of the other three the rest of the time.
    /// </summary>
    Wrist,
}

/// <summary>
/// Everything the overlay draws, in one immutable snapshot.
/// </summary>
/// <remarks>
/// <para><strong>A value, not a live view.</strong> The overlay renders from what the client
/// already holds — never from a request made while drawing — so the thing handed to the renderer
/// is a copy of the cache at a moment, with its age already worked out. That is what lets the
/// overlay show useful information when a server is unreachable instead of a spinner.</para>
/// <para><strong>It always says which group it is speaking for.</strong> A moderator staffing two
/// communities seeing a flag needs to know whose flag it is, and with several servers paired the
/// overlay follows the instance rather than picking one.</para>
/// </remarks>
/// <param name="GroupLabel">
/// The moderator's own label for the server whose instance this is. Null when they are not in a
/// group instance at all, which is most of anybody's VRChat use.
/// </param>
/// <param name="Freshness">How old the roster is, and whether to say so.</param>
/// <param name="Alert">A flagged user who just arrived, or null.</param>
/// <param name="Health">A Modbot fault worth interrupting for, or null.</param>
/// <param name="ShowIdleCard">Draw the idle card rather than nothing; only the debug page asks.</param>
/// <param name="Person">A person's card, opened by tapping their row, or null.</param>
/// <param name="RosterSkip">How many rows the roster has been scrolled past.</param>
/// <param name="Cursor">Where a controller points at the panel, or null when none does.</param>
/// <param name="Page">Which of the three screens the panel is on.</param>
/// <param name="Events">What the live link has heard for this instance, newest first.</param>
/// <param name="EventSkip">How many rows the Audit Log has been scrolled past.</param>
/// <param name="RosterListId">Which Instance list this is: changes when it goes back to its top.</param>
/// <param name="EventListId">Which Audit Log this is: changes when it goes back to its top.</param>
/// <param name="ScrollOffset">
/// How far the headset's list is scrolled, in pixels of the panel's layout. Null for a panel that scrolls
/// by whole rows (<c>RosterSkip</c>, <c>EventSkip</c>), which is the desktop window; set, the whole list is
/// drawn and moved by this much and the skips are ignored.
/// </param>
/// <param name="Clips">
/// What the Save a clip control says, and whether it can be pressed. Nothing is drawn for it while
/// Clips is switched off, which is what a fresh install has.
/// </param>
/// <param name="Talk">
/// The row of Talk buttons: which side the microphone is on and whether Discord is muted or deafened.
/// Nothing is drawn for it while Talk in Discord or VRChat is switched off, which is what a fresh
/// install has.
/// </param>
/// <param name="GroupIconUrl">
/// Where the group's icon is, as the server gave it at pairing, or null when it gave none. An
/// address, not a picture: the panel is a value, and what fetches the picture is the companion's
/// own cache — the same one the window's server cards draw from, so the overlay asks for nothing
/// the client was not already holding.
/// </param>
/// <param name="RosterFilters">What the Instance list is cut down to, and which of its filters is open.</param>
/// <param name="EventFilters">The same for the Audit Log, kept apart from the Instance list's.</param>
/// <param name="Arrivals">
/// When each person in the instance got here, from this PC's own copy of VRChat's log: a time, or
/// null for somebody already here when the moderator arrived. Only people on the roster.
/// </param>
/// <param name="Now">
/// The drive loop's clock when the screen was made. Join times and the time filters are measured
/// against it; only its minute decides whether the panel is drawn again.
/// </param>
/// <param name="NoKeyboard">
/// The panel this is drawn on has no way to type: a headset whose runtime offers no keyboard. The
/// Name filter is left off there unless a name is already set somewhere that can type.
/// </param>
/// <param name="HeadsUps">The heads-ups standing in this instance, oldest first (heads-ups, 2026-10-03).</param>
/// <param name="Draft">The heads-up being written on the panel, or null.</param>
/// <param name="CanPlaceHeadsUps">
/// Whether this panel can place and clear heads-ups. Without it there is no "+" on a row and no
/// Clear on a heads-up, so nothing is drawn that a tap would have to ignore.
/// </param>
/// <param name="AvatarProblem">Why the last Mark avatar on the open person card was refused, in words, or null.</param>
/// <param name="CanMarkAvatar">
/// Whether this panel can send Mark avatar for the open person: the client is wired and the server has not
/// turned the device token away. The server still decides who may.
/// </param>
/// <param name="Left">
/// The people who left in the last minute, as the drive loop counts it, first to go first. Their
/// rows stay on the Instance list, greyed, and are not counted in "here". Never in
/// <see cref="Roster"/>, which is who is present.
/// </param>
/// <param name="NotSynced">
/// The moderator is in a public, friends-only or private instance, and the lists are made from this
/// PC's own copy of VRChat's log rather than from a server. The panel says so, draws no rank, flags
/// or heads-up "+", and keeps the heads-up controls off. False in an instance of a group a paired
/// server manages.
/// </param>
/// <param name="OtherGroup">
/// With <paramref name="NotSynced"/>: the instance is a group's, one no paired server manages, and not a
/// public, friends-only or private instance. Only the heading's words change (<see cref="NoGroupWords"/>).
/// </param>
/// <param name="PinOwnRow">
/// With <paramref name="ScrollOffset"/> set: the moderator's own row (and the "Other users" label under it)
/// stays at the top of the Instance list while the rows under it scroll. The headset panel and the desktop
/// window both set it.
/// </param>
/// <param name="ModeratorArrived">
/// When the moderator got into this instance, from this PC's own copy of VRChat's log, or null when it
/// has no record of it (the overlay was switched on mid-instance). Somebody who was already here has
/// been here at least this long, which is what their row says (<see cref="ListFiltering.HereBeforeYouTime"/>).
/// </param>
/// <param name="ModeratorId">
/// The moderator's own VRChat id as this PC's log reading last said, or null while it is not known. The
/// desktop window's list puts their own row first, in a banner of its own. Never sent anywhere.
/// </param>
/// <param name="Dictate">
/// The Dictate button at the top of the headset panel: the same card as the button panel's Dictate row,
/// with <see cref="ButtonScreen.Dictate"/> never <see cref="DictateState.Off"/>. Null leaves the panel
/// without one. Set by the panel's host, never by the drive loop, so the desktop window draws none.
/// </param>
/// <param name="Instances">
/// The instances this PC's running VRChat clients are in, for choosing which one the panel shows. Null
/// while there are fewer than two of them.
/// </param>
/// <param name="Find">The Find box: whether it is open, what is typed in it and the people it found. Null is closed.</param>
/// <param name="Rules">The group's rules in order, or null while none have been read.</param>
/// <param name="OpenRule">The rule opened by tapping its row, or null.</param>
/// <param name="RulesProblem">Why the rules could not be read, in words, or null.</param>
public sealed record OverlayScreen(
    string? GroupLabel,
    Cached<InstanceContext> Roster,
    Freshness Freshness,
    FlaggedJoinAlert? Alert = null,
    string? Health = null,
    bool ShowIdleCard = false,
    UserSummary? Person = null,
    int RosterSkip = 0,
    PanelCursor? Cursor = null,
    OverlayPage Page = OverlayPage.Instance,
    IReadOnlyList<LiveEvent>? Events = null,
    ClipButton Clips = default,
    string? GroupIconUrl = null,
    ListFilters? RosterFilters = null,
    ListFilters? EventFilters = null,
    IReadOnlyDictionary<string, DateTimeOffset?>? Arrivals = null,
    DateTimeOffset Now = default,
    bool NoKeyboard = false,
    IReadOnlyList<HeadsUp>? HeadsUps = null,
    HeadsUpDraft? Draft = null,
    bool CanPlaceHeadsUps = false,
    string? AvatarProblem = null,
    IReadOnlyList<RecentLeaver>? Left = null,
    bool NotSynced = false,
    DateTimeOffset? ModeratorArrived = null,
    string? ModeratorId = null,
    int EventSkip = 0,
    int RosterListId = 0,
    int EventListId = 0,
    double? ScrollOffset = null,
    TalkRow Talk = default,
    bool OtherGroup = false,
    bool PinOwnRow = false,
    bool CanMarkAvatar = false,
    ButtonScreen? Dictate = null,
    IReadOnlyList<InstanceChoice>? Instances = null,
    FindBox? Find = null,
    IReadOnlyList<RuleItem>? Rules = null,
    RuleItem? OpenRule = null,
    string? RulesProblem = null,
    Modbot.Shared.Standing.Standing? Standing = null)
{
    private static readonly IReadOnlyDictionary<string, DateTimeOffset?> NoArrivals = new Dictionary<string, DateTimeOffset?>();

    /// <summary>
    /// What the heading says where there is no group's name to put there: that the instance is another
    /// group's, or that it is no group's.
    /// </summary>
    public string NoGroupWords => OtherGroup ? "Another group's instance" : "Not in a group instance";

    /// <summary>What the live link has heard, never null.</summary>
    public IReadOnlyList<LiveEvent> EventsOrNone => Events ?? [];

    /// <summary>
    /// How many people are here: the one count every surface says, in "Users (15)", "15 here" and the
    /// log's people. Only the people present; somebody who has just left is a row and is not
    /// counted (<see cref="Left"/>).
    /// </summary>
    public int HereCount => Roster.Value?.Members.Count ?? 0;

    /// <summary>The Instance list's filters, never null.</summary>
    public ListFilters RosterFiltersOrNone => RosterFilters ?? ListFilters.None;

    /// <summary>The Audit Log's filters, never null.</summary>
    public ListFilters EventFiltersOrNone => EventFilters ?? ListFilters.None;

    /// <summary>The group's rules, never null.</summary>
    public IReadOnlyList<RuleItem> RulesOrNone => Rules ?? [];

    /// <summary>The heads-ups standing here, never null.</summary>
    public IReadOnlyList<HeadsUp> HeadsUpsOrNone => HeadsUps ?? [];

    /// <summary>Who left in the last minute, never null.</summary>
    public IReadOnlyList<RecentLeaver> LeftOrNone => Left ?? [];

    /// <summary>When each person got here, never null.</summary>
    public IReadOnlyDictionary<string, DateTimeOffset?> ArrivalsOrNone => Arrivals ?? NoArrivals;

    /// <summary>
    /// Every picture address a row on this screen may ask for: the people present and the ones who just
    /// left. The companion keeps these pictures in memory while the screen shows them and lets go of
    /// them after.
    /// </summary>
    public IReadOnlyCollection<string> PictureAddresses()
    {
        var found = new HashSet<string>(StringComparer.Ordinal);

        foreach (var member in Roster.Value?.Members ?? [])
        {
            if (!string.IsNullOrWhiteSpace(member.PictureUrl))
                found.Add(member.PictureUrl);
        }

        foreach (var leaver in LeftOrNone)
        {
            if (!string.IsNullOrWhiteSpace(leaver.Member.PictureUrl))
                found.Add(leaver.Member.PictureUrl);
        }

        return found;
    }

    /// <summary>The filters of the list showing now, or null on a screen with no list.</summary>
    public ListFilters? ShownFilters => Page switch
    {
        OverlayPage.Instance => RosterFiltersOrNone,
        OverlayPage.Events => EventFiltersOrNone,
        _ => null,
    };

    /// <summary>
    /// Nothing to say: no group, no roster, no alert, no problem, and not a list made from the log.
    /// Drawn as nothing at all unless <see cref="ShowIdleCard"/> asks for the card, which only the
    /// companion's debug page does.
    /// </summary>
    public bool IsIdle => GroupLabel is null && Roster.Value is null && Alert is null && Health is null && !NotSynced;

    /// <summary>
    /// An idle screen that still has instances to choose between: the shown client is in none and
    /// another is in one. The main panel draws their tabs, which are the only way there. The wrist
    /// has no tabs.
    /// </summary>
    public bool OffersInstancesWhileIdle
        => IsIdle && !ShowIdleCard && Instances is { Count: > 0 } && Page is not OverlayPage.Wrist;

    /// <summary>The overlay when the moderator is not in any managed group's instance.</summary>
    public static OverlayScreen Idle { get; } = new(
        null,
        new Cached<InstanceContext>(null, Freshness.Never, TimeSpan.Zero),
        Freshness.Never);

    /// <summary>The same screen with the cursor at a point, or with none; the idle screen stays idle.</summary>
    public OverlayScreen WithCursor(PanelCursor? cursor) => Cursor == cursor ? this : this with { Cursor = cursor };

    /// <summary>
    /// Whether two screens would draw the same pixels. The compositor uses this to avoid
    /// rasterising a frame nobody would see any difference in.
    /// </summary>
    public bool LooksTheSameAs(OverlayScreen other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return GroupLabel == other.GroupLabel
            && GroupIconUrl == other.GroupIconUrl
            && Clips == other.Clips
            && Talk == other.Talk
            && Dictate == other.Dictate
            && ShowIdleCard == other.ShowIdleCard
            && NotSynced == other.NotSynced
            && OtherGroup == other.OtherGroup
            && ModeratorArrived == other.ModeratorArrived
            && ModeratorId == other.ModeratorId
            && RosterSkip == other.RosterSkip
            && EventSkip == other.EventSkip
            && RosterListId == other.RosterListId
            && EventListId == other.EventListId
            && ScrollOffset == other.ScrollOffset
            && PinOwnRow == other.PinOwnRow
            && Cursor == other.Cursor
            && Page == other.Page
            && SameStanding(Standing, other.Standing)
            && NoKeyboard == other.NoKeyboard
            && CanPlaceHeadsUps == other.CanPlaceHeadsUps
            && CanMarkAvatar == other.CanMarkAvatar
            && Draft == other.Draft
            && HeadsUpsOrNone.SequenceEqual(other.HeadsUpsOrNone)
            && (Instances ?? []).SequenceEqual(other.Instances ?? [])
            && SameFind(Find, other.Find)
            && RosterFiltersOrNone == other.RosterFiltersOrNone
            && EventFiltersOrNone == other.EventFiltersOrNone
            && SameMinute(other)
            && SameArrivals(ArrivalsOrNone, other.ArrivalsOrNone)
            && SameLeft(other)
            && SameNew(other)
            && SameEvents(EventsOrNone, other.EventsOrNone)
            && Person?.SubjectId == other.Person?.SubjectId
            && Person?.DisplayName == other.Person?.DisplayName
            && Person?.Roles.Count == other.Person?.Roles.Count
            && Person?.AvatarName == other.Person?.AvatarName
            && Person?.AvatarListed == other.Person?.AvatarListed
            && Person?.AccountMadeOn == other.Person?.AccountMadeOn
            && Person?.DiscordLinked == other.Person?.DiscordLinked
            && Person?.EighteenPlusCheckedAt == other.Person?.EighteenPlusCheckedAt
            && (Person?.OlderNames ?? []).SequenceEqual(other.Person?.OlderNames ?? [])
            && Person?.OpenReport == other.Person?.OpenReport
            && (Person?.CameInWith ?? []).SequenceEqual(other.Person?.CameInWith ?? [])
            && (Person?.OftenWith ?? []).SequenceEqual(other.Person?.OftenWith ?? [])
            && AvatarProblem == other.AvatarProblem
            && RulesProblem == other.RulesProblem
            && OpenRule == other.OpenRule
            && RulesOrNone.SequenceEqual(other.RulesOrNone)
            && Freshness == other.Freshness
            && Health == other.Health
            && Alert?.AlertId == other.Alert?.AlertId
            && Roster.Describe() == other.Roster.Describe()
            && SameRoster(Roster.Value, other.Roster.Value);
    }

    private static bool SameFind(FindBox? a, FindBox? b)
    {
        if (a is not { Open: true } || b is not { Open: true })
            return a is not { Open: true } && b is not { Open: true };

        // The meter's level is left out: it moves every moment, and redrawing the whole panel for it is not worth it.
        return a.Text == b.Text
            && a.Done == b.Done
            && a.Matches.SequenceEqual(b.Matches)
            && a.Mic?.State == b.Mic?.State
            && a.Mic?.Percent == b.Mic?.Percent
            && a.Mic?.Notice == b.Mic?.Notice;
    }

    /// <summary>
    /// Whether the clock has moved on far enough to change what is drawn. Only the two lists, and the
    /// wrist's newest event (which can be a person who was here before the moderator), show anything
    /// measured against it, and nothing they show is finer than a minute.
    /// </summary>
    private bool SameMinute(OverlayScreen other)
    {
        if (Page is not (OverlayPage.Instance or OverlayPage.Events or OverlayPage.Wrist))
            return true;

        return Now.UtcTicks / TimeSpan.TicksPerMinute == other.Now.UtcTicks / TimeSpan.TicksPerMinute;
    }

    /// <summary>Whether two standing reports would draw the same: the records compare by content, their lists do not.</summary>
    private static bool SameStanding(Modbot.Shared.Standing.Standing? left, Modbot.Shared.Standing.Standing? right)
    {
        if (ReferenceEquals(left, right))
            return true;

        if (left is null || right is null)
            return false;

        return left.Rules.Count == right.Rules.Count
            && left.Rules.Zip(right.Rules).All(pair => pair.First.Name == pair.Second.Name
                && pair.First.Met == pair.Second.Met
                && pair.First.Conditions.SequenceEqual(pair.Second.Conditions))
            && left.Taken.SequenceEqual(right.Taken);
    }

    /// <summary>
    /// Whether the rows of people who just left, and the seconds each has left, would draw the same.
    /// Only the Instance list draws them, so no other screen is redrawn for a countdown.
    /// </summary>
    private bool SameLeft(OverlayScreen other)
    {
        if (Page is not OverlayPage.Instance)
            return true;

        var (mine, theirs) = (LeftOrNone, other.LeftOrNone);
        if (mine.Count != theirs.Count)
            return false;

        for (var i = 0; i < mine.Count; i++)
        {
            if (mine[i].Member.SubjectId != theirs[i].Member.SubjectId
                || mine[i].Member.DisplayName != theirs[i].Member.DisplayName
                || mine[i].SecondsLeft(Now) != theirs[i].SecondsLeft(other.Now))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether the same people carry the "New" mark on both screens. The mark ends two minutes after somebody joined,
    /// which is finer than <see cref="SameMinute"/>, so a screen is redrawn when somebody stops being new rather than
    /// when the minute changes. Only the Instance list draws it.
    /// </summary>
    private bool SameNew(OverlayScreen other)
    {
        if (Page is not OverlayPage.Instance)
            return true;

        foreach (var (_, at) in ArrivalsOrNone)
        {
            if (ListFiltering.IsNew(at, Now) != ListFiltering.IsNew(at, other.Now))
                return false;
        }

        return true;
    }

    private static bool SameArrivals(IReadOnlyDictionary<string, DateTimeOffset?> a, IReadOnlyDictionary<string, DateTimeOffset?> b)
    {
        if (ReferenceEquals(a, b))
            return true;

        if (a.Count != b.Count)
            return false;

        foreach (var (subject, at) in a)
        {
            if (!b.TryGetValue(subject, out var other) || at != other)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Events only ever arrive at the front, so the count and the newest one's id are enough to
    /// tell two lists apart without walking them on every tick.
    /// </summary>
    private static bool SameEvents(IReadOnlyList<LiveEvent> a, IReadOnlyList<LiveEvent> b)
        => a.Count == b.Count && (a.Count == 0 || string.Equals(a[0].Id, b[0].Id, StringComparison.Ordinal));

    private static bool SameRoster(InstanceContext? a, InstanceContext? b)
    {
        if (a is null || b is null)
            return ReferenceEquals(a, b);

        if (a.InstanceId != b.InstanceId || a.Members.Count != b.Members.Count)
            return false;

        for (var i = 0; i < a.Members.Count; i++)
        {
            var (left, right) = (a.Members[i], b.Members[i]);
            if (left.SubjectId != right.SubjectId
                || left.Standing != right.Standing
                || left.DisplayName != right.DisplayName
                || left.PriorActions != right.PriorActions
                || left.TrustRank != right.TrustRank
                || left.EighteenPlus != right.EighteenPlus
                || left.PictureUrl != right.PictureUrl
                || left.IsMember != right.IsMember
                || left.Invitation != right.Invitation
                || left.CompanionRunning != right.CompanionRunning
                || left.CameInGroup != right.CameInGroup
                || left.FirstVisit != right.FirstVisit
                || !left.Flags.SequenceEqual(right.Flags, StringComparer.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
