using Modbot.Companion.Chat;
using Modbot.Companion.Overlay;
using Modbot.Core.Users;
using Modbot.Overlay.Views;
using Modbot.Shared.HeadsUps;

namespace Modbot.UiBoard;

/// <summary>
/// Made-up screens, drawn the same way for both colour sets. Fake names and fake ids; nothing here comes
/// from a server, a log or a person.
/// </summary>
internal static class Samples
{
    public const string Group = "Cat Lounge";

    private const string Instance = "39911";

    private const string Me = "usr_sample_me";

    /// <summary>A fixed clock, so the join times in the pictures never change between runs.</summary>
    public static readonly DateTimeOffset Now = new(2026, 10, 10, 18, 30, 0, TimeSpan.Zero);

    private static readonly RosterMember Moderator = Person(Me, "Moderator Sample", TrustRank.KnownUser, standing: RosterStanding.Staff);
    private static readonly RosterMember Aldric = Person("usr_sample_aldric", "Aldric Sample", TrustRank.TrustedUser, eighteen: true);
    private static readonly RosterMember Brindle = Person("usr_sample_brindle", "Brindle Sample", TrustRank.KnownUser);
    private static readonly RosterMember Cosima = Person("usr_sample_cosima", "Cosima Sample", TrustRank.User, eighteen: true);
    private static readonly RosterMember Dorian = Person("usr_sample_dorian", "Dorian Sample", TrustRank.TrustedUser, standing: RosterStanding.Member);
    private static readonly RosterMember Elowen = new(
        "usr_sample_elowen", "Elowen Sample", RosterStanding.Flagged, 2, ["2 kicks or bans", "5 warns"], TrustRank.User, true);
    private static readonly RosterMember Fennick = Person("usr_sample_fennick", "Fennick Sample", TrustRank.KnownUser, eighteen: true);
    private static readonly RosterMember Garrick = Person("usr_sample_garrick", "Garrick Sample", TrustRank.KnownUser);

    private static RosterMember Person(
        string id, string name, TrustRank rank, bool eighteen = false, RosterStanding standing = RosterStanding.Ordinary)
        => new(id, name, standing, 0, [], rank, eighteen ? true : null);

    private static LiveEvent Event(string id, string kind, RosterMember who, int minutesAgo)
        => new(
            id,
            id,
            kind,
            Now.AddMinutes(-minutesAgo),
            Instance,
            new LivePerson(who.SubjectId, who.DisplayName, RankWords(who.TrustRank), who.Standing, who.PriorActions, who.Flags, who.EighteenPlus),
            who == Elowen && kind == LiveEventKinds.PersonJoined,
            null,
            false);

    // What the server sends for a rank is the enum's own name, which the panel parses back.
    private static string? RankWords(TrustRank? rank) => rank?.ToString();

    /// <summary>The Instance list: seven people here, one just left.</summary>
    public static OverlayScreen Roster() => Screen(OverlayPage.Instance);

    /// <summary>The Instance list with two VRChat clients running, each in its own instance.</summary>
    public static OverlayScreen RosterTwoInstances() => Roster() with
    {
        Instances =
        [
            new InstanceChoice("client-1", "Blue Meadow", true),
            new InstanceChoice("client-2", "Quiet Harbor", false),
        ],
    };

    private const string LongWorld = "The Very Long Rooftop Garden Lounge For Sleepy Cats";

    /// <summary>Four instances, two of them in one long-named world, told apart by their instance numbers.</summary>
    public static OverlayScreen RosterFourInstances() => Roster() with
    {
        Instances =
        [
            new InstanceChoice("client-1", LongWorld, true, Instance),
            new InstanceChoice("client-2", LongWorld, false, "52087"),
            new InstanceChoice("client-3", "Blue Meadow", false),
            new InstanceChoice("client-4", "Quiet Harbor", false),
        ],
    };

    /// <summary>The shown client between worlds while two others are in instances: the tabs and nothing to list.</summary>
    public static OverlayScreen BetweenWorlds() => OverlayScreen.Idle with
    {
        Instances =
        [
            new InstanceChoice("client-2", "Blue Meadow", false),
            new InstanceChoice("client-3", "Quiet Harbor", false),
        ],
    };

    /// <summary>The Instance list with the Rank filter's choices open and one rank picked.</summary>
    public static OverlayScreen RosterWithChoices() => Roster() with
    {
        RosterFilters = new ListFilters(Ranks: new RankPick(0).Toggle(TrustRank.KnownUser), Open: FilterPart.Rank),
    };

    /// <summary>The Audit Log: joins, leaves and the people who were here before the moderator.</summary>
    public static OverlayScreen AuditLog() => Screen(OverlayPage.Events);

    private static OverlayScreen Screen(OverlayPage page)
    {
        RosterMember[] here = [Moderator, Aldric, Brindle, Cosima, Dorian, Elowen, Fennick];

        // Newest first, as the panel keeps them.
        LiveEvent[] events =
        [
            Event("e8", LiveEventKinds.PersonJoined, Elowen, 1),
            Event("e7", LiveEventKinds.PersonLeft, Garrick, 2),
            Event("e6", LiveEventKinds.PersonJoined, Cosima, 4),
            Event("e5", LiveEventKinds.PersonJoined, Fennick, 6),
            Event("e4", LiveEventKinds.PersonJoined, Brindle, 12),
            Event("e3", LiveEventKinds.PersonJoined, Garrick, 20),
            Event("e2", LiveEventKinds.PersonHere, Aldric, 30),
            Event("e1", LiveEventKinds.PersonHere, Dorian, 30),
        ];

        // Null means "already here when the moderator arrived".
        var arrivals = new Dictionary<string, DateTimeOffset?>
        {
            [Me] = Now.AddMinutes(-30),
            [Aldric.SubjectId] = null,
            [Brindle.SubjectId] = Now.AddMinutes(-12),
            [Cosima.SubjectId] = Now.AddMinutes(-4),
            [Dorian.SubjectId] = null,
            [Elowen.SubjectId] = Now.AddSeconds(-45),
            [Fennick.SubjectId] = Now.AddMinutes(-6),
        };

        return new OverlayScreen(
            Group,
            new Cached<InstanceContext>(new InstanceContext(Instance, here), Freshness.Fresh, TimeSpan.Zero),
            Freshness.Fresh,
            Page: page,
            Events: events,
            Arrivals: arrivals,
            Now: Now,
            ModeratorArrived: Now.AddMinutes(-30),
            ModeratorId: Me,
            Left: [new RecentLeaver(Garrick, Now.AddSeconds(-20))],
            CanPlaceHeadsUps: true);
    }

    /// <summary>The chat pop-up with nothing said yet, its microphone ready.</summary>
    public static ChatScreen ChatEmpty() => new([], new ChatMicScreen(DictateState.Idle));

    /// <summary>The chat pop-up part-way through: a finished answer, then a question whose answer is still being written.</summary>
    public static ChatScreen ChatConversation() => new(
    [
        new ChatLine(true, "Who joined just now?", ChatLineState.Done),
        new ChatLine(false, "Elowen Sample and Cosima Sample.", ChatLineState.Done),
        new ChatLine(true, "Is Elowen flagged?", ChatLineState.Done),
        new ChatLine(false, "Yes: 2 kicks or bans and", ChatLineState.Streaming),
    ],
    new ChatMicScreen(DictateState.Idle));

    /// <summary>The chat pop-up when the answer could not be had.</summary>
    public static ChatScreen ChatError() => new(
    [
        new ChatLine(true, "Who joined in the last ten minutes?", ChatLineState.Done),
        new ChatLine(false, "Could not reach AI Chat", ChatLineState.Error),
    ],
    new ChatMicScreen(DictateState.Idle));

    /// <summary>
    /// The other pop-ups, each one alone, by the id of its switch position: the update question (UpdatePrompt.Put: its words are the
    /// app's own constants, and the failed one carries the sentence the app gives when no second copy could start), a possible crash
    /// (what AlertHub.ForPossibleCrash sends, made a card by PopUp.FlaggedJoin) and a heads-up another moderator placed (PopUp.HeadsUp).
    /// </summary>
    public static IEnumerable<(string Position, NotificationScreen Cards)> NotificationStates()
    {
        const string Version = "2026.12.1";

        PopUp Update(bool armed, string? problem) => new(
            UpdatePrompt.CardId,
            "Modbot",
            $"Update {Version} is ready",
            problem,
            problem is null ? PopUpTone.Plain : PopUpTone.Problem,
            Ask: new PopUpAsk(armed ? UpdatePrompt.RestartNowWords : UpdatePrompt.UpdateWords, UpdatePrompt.LaterWords));

        var crash = new FlaggedJoinAlert(
            "sample-crash",
            string.Empty,
            null,
            Instance,
            "5 people left within 20 seconds",
            0,
            Now,
            Kind: FlaggedJoinAlert.CrashKind,
            People:
            [
                new CrashPerson(Cosima.SubjectId, Cosima.DisplayName, "joined"),
                new CrashPerson(Brindle.SubjectId, Brindle.DisplayName, "changed avatar"),
            ]);

        yield return ("update", new([Update(false, null)]));
        yield return ("armed", new([Update(true, null)]));
        yield return ("failed", new([Update(false, "Could not start another copy of Modbot.")]));
        yield return ("crash", new([PopUp.FlaggedJoin(crash, Group, null)]));
        yield return ("headsup", new(
        [
            PopUp.HeadsUp("sample-heads-up", HeadsUpKind.KeepAnEye, Aldric.DisplayName!, Fennick.DisplayName, "Was loud near the stage", new PersonInfo(Fennick.TrustRank, true)),
        ]));
    }

    /// <summary>A flagged person walking in, then a problem and an ordinary arrival, as the notification overlay shows them.</summary>
    public static NotificationScreen Notification() => new(
    [
        new PopUp(
            "alert:sample",
            "Flagged user joined · " + Group,
            Elowen.DisplayName!,
            "2 kicks or bans · 5 warns",
            PopUpTone.Flagged,
            Elowen.TrustRank,
            true,
            Elowen.SubjectId),
        new PopUp(
            "problem:sample",
            "Could not reach the group",
            "Cat Lounge",
            null,
            PopUpTone.Problem),
        new PopUp(
            "action:sample",
            "Heads-up placed · " + Group,
            Fennick.DisplayName!,
            null,
            PopUpTone.Plain),
    ]);
}
