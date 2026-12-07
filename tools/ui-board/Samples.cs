using Modbot.Companion.Chat;
using Modbot.Companion.Clips;
using Modbot.Companion.Overlay;
using Modbot.Companion.Talk;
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

    /// <summary>The headset's Standing tab: a rule with ticks and crosses, the fixes beside the crosses, and a role that was taken.</summary>
    public static OverlayScreen StandingTab() => Screen(OverlayPage.Standing) with { Standing = SampleStanding(false) };

    /// <summary>
    /// What a paired server says about where the owner stands (the same ticks and crosses as the website). Without
    /// <paramref name="testFailed"/> the Clips cross is the press that is left; with it, this PC adds why the test clip failed
    /// (<see cref="Modbot.Companion.Standing.StandingTestClip"/>).
    /// </summary>
    public static Modbot.Shared.Standing.Standing SampleStanding(bool testFailed)
    {
        var standing = new Modbot.Shared.Standing.Standing(
        [
            new Modbot.Shared.Standing.StandingRule("Staff", false,
            [
                new Modbot.Shared.Standing.StandingCondition("Companion running", true, null, null, null, null, null, null),
                new Modbot.Shared.Standing.StandingCondition("In a group instance", false, "Not in a group instance", "Join a group instance", null, null, null, null),
                new Modbot.Shared.Standing.StandingCondition("Clips ready", false, "Clips turned off", "Press Test clip", Modbot.Shared.Standing.FixKeys.TestClip, null, null, null),
                new Modbot.Shared.Standing.StandingCondition("Send clips for my actions", false, "Clips turned off", "Tick Send clips for my actions", Modbot.Shared.Standing.FixKeys.Clips, null, null, null),
                new Modbot.Shared.Standing.StandingCondition("Warnings", true, null, null, null, 1, 3, 30),
            ]),
        ],
        [new Modbot.Shared.Standing.StandingTaken("take-1", "Staff", "Clips not ready", Now.AddMinutes(-4))]);

        return testFailed
            ? Modbot.Companion.Standing.StandingTestClip.WithFailure(standing, "Nothing was recorded")!
            : standing;
    }

    /// <summary>Where the owner stands with every box ticked and nothing taken.</summary>
    public static Modbot.Shared.Standing.Standing ReadyStanding()
    {
        var standing = SampleStanding(false);

        return standing with
        {
            Rules =
            [
                .. standing.Rules.Select(rule => rule with
                {
                    Met = true,
                    Conditions = [.. rule.Conditions.Select(c => c with { Met = true, Reason = null, Fix = null, FixKey = null })],
                }),
            ],
            Taken = [],
        };
    }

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

    private static OverlayScreen RosterFinding(FindBox find) => Roster() with { Find = find };

    private static readonly ChatMicScreen FindMic = new(DictateState.Idle);

    /// <summary>The Instance list with the Find box open and nothing typed.</summary>
    public static OverlayScreen FindEmpty() => RosterFinding(new FindBox(true, "", [], false, FindMic));

    /// <summary>The Find box with a name half typed and the server's records still being asked.</summary>
    public static OverlayScreen FindTyping() => RosterFinding(new FindBox(true, "gar", [], false, FindMic));

    /// <summary>The Find box with five matches: the people here first, the rest from the server's records.</summary>
    public static OverlayScreen FindMatches() => RosterFinding(new FindBox(
        true,
        "sample",
        [
            new FoundPerson(Aldric.SubjectId, Aldric.DisplayName),
            new FoundPerson(Brindle.SubjectId, Brindle.DisplayName),
            new FoundPerson(Cosima.SubjectId, Cosima.DisplayName),
            new FoundPerson("usr_sample_halvard", "Halvard Sample"),
            new FoundPerson("usr_sample_isolde", "Isolde Sample"),
        ],
        true,
        FindMic));

    /// <summary>The Find box with a name nobody has.</summary>
    public static OverlayScreen FindNone() => RosterFinding(new FindBox(true, "zzyx", [], true, FindMic));

    /// <summary>The Audit Log: joins, leaves and the people who were here before the moderator.</summary>
    public static OverlayScreen AuditLog() => Screen(OverlayPage.Events);

    /// <summary>The Rules list: five rules by number and title.</summary>
    public static OverlayScreen Rules() => Screen(OverlayPage.Rules) with { Rules = SampleRules };

    /// <summary>One rule open, with a short text.</summary>
    public static OverlayScreen Rule() => Screen(OverlayPage.Rule) with { Rules = SampleRules, OpenRule = SampleRules[1] };

    /// <summary>One rule open whose text is about fifteen hundred letters, so the card has to scroll.</summary>
    public static OverlayScreen LongRule() => Screen(OverlayPage.Rule) with { Rules = SampleRules, OpenRule = SampleRules[4] };

    private static readonly RuleItem[] SampleRules =
    [
        new(Guid.Parse("00000000-0000-0000-0000-000000000001"), 1, "Be kind", "Treat everybody here the way you would want to be treated."),
        new(Guid.Parse("00000000-0000-0000-0000-000000000002"), 2, "No spamming", "Do not repeat the same message, post it in other places, or fill a channel with noise. If somebody asks you to stop, stop."),
        new(Guid.Parse("00000000-0000-0000-0000-000000000003"), 3, "Keep it safe for work", "Nothing sexual or graphic in voice, chat, names, avatars or worlds."),
        new(Guid.Parse("00000000-0000-0000-0000-000000000004"), 4, "Ask before you record", "Always ask the people near you before you take photos or video."),
        new(Guid.Parse("00000000-0000-0000-0000-000000000005"), 5, "Staff decisions", string.Join(" ", Enumerable.Repeat("Staff may ask you to change what you are doing, move to another instance or leave, and what they decide is final for the night. If you disagree, say so politely afterwards in the support channel and do not argue in the instance.", 7))),
    ];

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

        var crash = CrashAlert();

        yield return ("update", new([Update(false, null)]));
        yield return ("armed", new([Update(true, null)]));
        yield return ("failed", new([Update(false, "Could not start another copy of Modbot.")]));
        yield return ("crash", new([PopUp.FlaggedJoin(crash, Group, null)]));
        yield return ("roletaken", new(
        [
            PopUp.RoleTaken(new Modbot.Shared.Standing.StandingTaken("sample-take", "Staff", "Clips not ready", Now.AddMinutes(-1)), Group),
        ]));
        yield return ("headsup", new(
        [
            PopUp.HeadsUp("sample-heads-up", HeadsUpKind.KeepAnEye, Aldric.DisplayName!, Fennick.DisplayName, "Was loud near the stage", new PersonInfo(Fennick.TrustRank, true)),
        ]));
    }

    /// <summary>What AlertHub.ForPossibleCrash sends: no subject, the two people just before it.</summary>
    private static FlaggedJoinAlert CrashAlert() => new(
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

    /// <summary>
    /// The main panel in each state other than its first, one thing changed at a time, by "switch id/position id"
    /// (<see cref="States.OverlayPanel"/>).
    /// </summary>
    public static IEnumerable<(string Position, OverlayScreen Screen)> OverlayStates()
    {
        var roster = Roster();
        var events = AuditLog();
        var person = PersonCard();
        var filter = new ListFilters(Name: "Zed", Shown: true);
        var open = roster with { Page = OverlayPage.Person };
        const string Unreachable = "Cannot reach " + Group + ". Showing what was last known.";

        // The banner over the list.
        yield return ("banner/alert", roster with
        {
            Alert = new FlaggedJoinAlert("sample-alert", Elowen.SubjectId, Elowen.DisplayName, Instance, "2 kicks or bans · 5 warns", 2, Now, Elowen.TrustRank),
        });
        yield return ("banner/crash", roster with { Alert = CrashAlert() });
        yield return ("banner/rejected", roster with
        {
            Health = $"{Group} rejected this device. Reporting and lookups have stopped; if you were removed from that group's staff, this is expected.",
        });
        yield return ("banner/unreachable", roster with
        {
            Roster = Aged(roster.Roster, Freshness.Stale),
            Freshness = Freshness.Stale,
            Health = Unreachable,
        });

        // How much of the list there is.
        yield return ("freshness/stale", roster with { Roster = Aged(roster.Roster, Freshness.Stale), Freshness = Freshness.Stale });
        yield return ("freshness/never", roster with { Roster = new Cached<InstanceContext>(null, Freshness.Never, TimeSpan.Zero), Freshness = Freshness.Never, Left = null });
        yield return ("freshness/nobody", roster with { Roster = new Cached<InstanceContext>(new InstanceContext(Instance, []), Freshness.Fresh, TimeSpan.Zero), Left = null });
        yield return ("freshness/nomatch", roster with { RosterFilters = filter });

        // Two people the server says are on their first visit.
        yield return ("firstvisit/marked", roster with
        {
            Roster = new Cached<InstanceContext>(
                new InstanceContext(Instance, [.. roster.Roster.Value!.Members.Select(m => m.SubjectId == Cosima.SubjectId || m.SubjectId == Fennick.SubjectId ? m with { FirstVisit = true } : m)]),
                Freshness.Fresh,
                TimeSpan.Zero),
        });

        // Not in a group instance this server manages: the list comes from this PC's own copy of VRChat's log.
        yield return ("sync/other", NotSynced(roster, true));
        yield return ("sync/none", NotSynced(roster, false));

        // The page.
        yield return ("page/events", events);
        yield return ("page/events-empty", events with { Events = [] });
        yield return ("page/events-filtered", events with { EventFilters = filter });
        yield return ("page/person", open with { Person = person });
        yield return ("page/wrist", roster with { Page = OverlayPage.Wrist });

        // Save a clip, under the tabs: ready, said for a few seconds after a press, and the six reasons nothing is being kept.
        yield return ("clip/ready", roster with { Clips = new ClipButton(ClipButtonState.Ready, "Clip", true) });
        yield return ("clip/saved", roster with { Clips = new ClipButton(ClipButtonState.Saved, "Clip saved", true) });
        yield return ("clip/notsaved", roster with { Clips = new ClipButton(ClipButtonState.NotSaved, "Clip not saved", true) });
        yield return ("clip/waiting", roster with { Clips = new ClipButton(ClipButtonState.Stopped, "Waiting for VRChat", false) });
        yield return ("clip/nowindow", roster with { Clips = new ClipButton(ClipButtonState.Stopped, "Waiting for VRChat's window", false) });
        yield return ("clip/nothing", roster with { Clips = new ClipButton(ClipButtonState.Stopped, "Nothing recorded yet", false) });
        yield return ("clip/unsupported", roster with { Clips = new ClipButton(ClipButtonState.Stopped, "Not available on this machine", false) });
        yield return ("clip/folder", roster with { Clips = new ClipButton(ClipButtonState.Stopped, "The folder cannot be used", false) });
        yield return ("clip/stopped", roster with { Clips = new ClipButton(ClipButtonState.Stopped, "Recording stopped", false) });

        // Talk in Discord or VRChat, beside Save a clip: which side the microphone is on, and each thing that changes its words.
        yield return ("talk/discord", roster with { Talk = new TalkRow(true, TalkSide.Discord, false, false, null) });
        yield return ("talk/vrchat", roster with { Talk = new TalkRow(true, TalkSide.VRChat, false, false, null) });
        yield return ("talk/muted", roster with { Talk = new TalkRow(true, TalkSide.Discord, true, false, null) });
        yield return ("talk/deafened", roster with { Talk = new TalkRow(true, TalkSide.Discord, false, true, null) });
        yield return ("talk/vrchatmuted", roster with { Talk = new TalkRow(true, TalkSide.VRChat, false, false, null, true) });
        yield return ("talk/problem", roster with { Talk = new TalkRow(true, TalkSide.VRChat, false, false, TalkController.DidntAnswer) });

        // With nothing to list: the panel is nothing, or the idle card, or the buttons alone, or the instance tabs.
        yield return ("idle/plain", OverlayScreen.Idle);
        yield return ("idle/card", OverlayScreen.Idle with { ShowIdleCard = true });
        yield return ("idle/clips-talk", OverlayScreen.Idle with
        {
            Clips = new ClipButton(ClipButtonState.Ready, "Clip", true),
            Talk = new TalkRow(true, TalkSide.Discord, false, false, null),
        });
        yield return ("idle/instances", BetweenWorlds());

        // The person card, each part of it that comes and goes.
        yield return ("person/plain", open with { Person = person });
        yield return ("person/avatar-problem", open with
        {
            Person = person with { AvatarName = "Sample Cat", AvatarListed = null },
            AvatarProblem = "Cannot reach " + Group + ". Not marked.",
        });
        yield return ("person/mark", open with { Person = person with { AvatarName = "Sample Cat" }, CanMarkAvatar = true });
        yield return ("person/problem-avatar", open with { Person = person with { AvatarName = "Sample Cat", AvatarListed = true }, CanMarkAvatar = true });
        yield return ("person/notes", open with { Person = person with { NoteCount = 2, Watched = true } });
        yield return ("person/last-action", open with { Person = person with { LastAction = "Ban", LastActionAt = Now.AddDays(-30) } });
        var accountMade = new DateOnly(2021, 4, 9);
        yield return ("person/account", open with
        {
            Person = person with { AccountMadeOn = accountMade, DiscordLinked = true, EighteenPlusCheckedAt = Now.AddDays(-60) },
        });
        yield return ("person/older-names", open with { Person = person with { OlderNames = ["Fenn", "Fennick Old", "Nick"] } });
        yield return ("person/open-report", open with { Person = person with { OpenReport = true } });
        TogetherPerson[] cameInWith =
        [
            new(Cosima.SubjectId, Cosima.DisplayName),
            new(Elowen.SubjectId, Elowen.DisplayName, "2 kicks or bans · 5 warns"),
        ];
        TogetherPerson[] oftenWith =
        [
            new(Elowen.SubjectId, Elowen.DisplayName, "2 kicks or bans · 5 warns", 4),
            new(Brindle.SubjectId, Brindle.DisplayName, null, 3),
        ];
        yield return ("person/came-in-with", open with { Person = person with { CameInWith = cameInWith } });
        yield return ("person/often-here-with", open with { Person = person with { OftenWith = oftenWith } });
        yield return ("person/all-lines", open with
        {
            Person = person with
            {
                CameInWith = cameInWith,
                OftenWith = oftenWith,
                NoteCount = 2,
                Watched = true,
                LastAction = "Warn",
                LastActionAt = Now.AddDays(-9),
                AccountMadeOn = accountMade,
                DiscordLinked = false,
                EighteenPlusCheckedAt = Now.AddDays(-60),
                OlderNames = ["Fenn", "Fennick Old"],
                OpenReport = true,
            },
        });
        yield return ("person/invited", open with { Person = person with { Standing = RosterStanding.Ordinary, Invitation = Invitation.Invited } });
        yield return ("person/asked", open with { Person = person with { Standing = RosterStanding.Ordinary, Invitation = Invitation.AskedToJoin } });

        // The list when two sets of people walked in together: a small letter beside each.
        static RosterMember InGroup(RosterMember m, IReadOnlyDictionary<string, int> groups)
            => groups.TryGetValue(m.SubjectId, out var group) ? m with { CameInGroup = group } : m;

        var together = new Dictionary<string, int>
        {
            [Brindle.SubjectId] = 1,
            [Cosima.SubjectId] = 1,
            [Elowen.SubjectId] = 2,
            [Fennick.SubjectId] = 2,
        };
        yield return ("together/groups", roster with
        {
            Roster = new Cached<InstanceContext>(
                new InstanceContext(Instance, [.. roster.Roster.Value!.Members.Select(m => InGroup(m, together))]),
                Freshness.Fresh,
                TimeSpan.Zero),
        });

        // Heads-ups: the ones standing, and the one being written.
        var draft = new HeadsUpDraft(Fennick.SubjectId, Fennick.DisplayName, HeadsUpKind.Message, Text: "Watch the stage");
        var help = new HeadsUpDraft(Fennick.SubjectId, Fennick.DisplayName, HeadsUpKind.AskForHelp, "Stage");

        yield return ("headsup/list", roster with
        {
            HeadsUps =
            [
                new HeadsUp("h1", "keep_an_eye", Fennick.SubjectId, Fennick.DisplayName, "Was loud near the entrance", null, Aldric.DisplayName!, Now.AddMinutes(-9)),
                new HeadsUp("h2", "pin", Brindle.SubjectId, Brindle.DisplayName, null, null, Aldric.DisplayName!, Now.AddMinutes(-7)),
                new HeadsUp("h3", "message", Cosima.SubjectId, Cosima.DisplayName, "Asked to be left alone", null, Dorian.DisplayName!, Now.AddMinutes(-5)),
                new HeadsUp("h4", "ask_for_help", null, null, null, "Back room", Dorian.DisplayName!, Now.AddMinutes(-2)),
            ],
        });
        yield return ("headsup/draft", roster with { Draft = draft });
        yield return ("headsup/draft-place", roster with { Draft = help });
        yield return ("headsup/draft-problem", roster with { Draft = draft with { Problem = "Cannot reach " + Group + ". Not placed." } });
        yield return ("headsup/draft-empty", roster with { Draft = draft with { Text = string.Empty, Problem = "Write something." } });
        yield return ("headsup/draft-link", roster with { Draft = draft with { Text = "Watch the stage, see example.com", Problem = "Links are not allowed." } });
        yield return ("headsup/draft-no-place", roster with { Draft = help with { Place = null, Problem = "Pick a place." } });
        yield return ("headsup/draft-sending", roster with { Draft = draft with { Sending = true } });
    }

    /// <summary>The same list, as old as the Freshness says: twenty minutes.</summary>
    private static Cached<InstanceContext> Aged(Cached<InstanceContext> was, Freshness freshness)
        => new(was.Value, freshness, TimeSpan.FromMinutes(20));

    /// <summary>
    /// The screen as OverlayDriver.BuildNotSynced makes it: the people are only names (no standing, rank or flags,
    /// those come from a server), nobody can place a heads-up, and the heading says why there is no group.
    /// </summary>
    private static OverlayScreen NotSynced(OverlayScreen screen, bool otherGroup)
    {
        static RosterMember Plain(RosterMember m) => new(m.SubjectId, m.DisplayName, RosterStanding.Ordinary, 0, []);

        var context = new InstanceContext(Instance, [.. screen.Roster.Value!.Members.Select(Plain)]);

        return screen with
        {
            GroupLabel = null,
            Roster = new Cached<InstanceContext>(context, Freshness.Fresh, TimeSpan.Zero),
            Freshness = Freshness.Fresh,
            HeadsUps = null,
            CanPlaceHeadsUps = false,
            Left = [new RecentLeaver(Plain(Garrick), Now.AddSeconds(-20))],
            NotSynced = true,
            OtherGroup = otherGroup,
        };
    }

    /// <summary>One person's card, with what the server always sends and nothing it may leave out.</summary>
    private static UserSummary PersonCard() => new(
        Fennick.SubjectId,
        Fennick.DisplayName,
        RosterStanding.Member,
        0,
        Now.AddDays(-90),
        [],
        ["Greeter"],
        Fennick.TrustRank,
        TimesSeen: 12,
        FirstSeenAt: Now.AddDays(-80));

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
            "alert:namelike",
            "Flagged user joined · " + Group,
            Cosima.DisplayName!,
            "Name like " + Moderator.DisplayName,
            PopUpTone.Flagged,
            Cosima.TrustRank,
            true,
            Cosima.SubjectId),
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
