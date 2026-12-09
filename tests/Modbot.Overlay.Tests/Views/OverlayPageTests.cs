using Avalonia.Controls;
using Avalonia.VisualTree;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.Rendering;
using Modbot.Overlay.Views;

namespace Modbot.Overlay.Tests.Views;

/// <summary>
/// The main panel's three screens: the tabs that move between them, the events list, and the
/// person card with the two things this client can honestly do about a person.
/// </summary>
public class OverlayPageTests
{
    private const int Size = 512;

    private static InstanceContext Roster() => new(
        "39911",
        [
            new RosterMember("usr_rin", "Rin", RosterStanding.Flagged, 2, ["kicked before"]),
            new RosterMember("usr_kai", "Kai", RosterStanding.Member, 0, []),
        ]);

    private static LiveEvent Event(string id, string kind) => new(
        id,
        id,
        kind,
        DateTimeOffset.UnixEpoch,
        "39911",
        new LivePerson("usr_rin", "Rin", null, RosterStanding.Flagged, 2, []),
        kind == LiveEventKinds.FlaggedJoin,
        "kicked before",
        false);

    private static OverlayScreen Screen(OverlayPage page, UserSummary? person = null, params LiveEvent[] events) => new(
        "Cat Lounge",
        new Cached<InstanceContext>(Roster(), Freshness.Fresh, TimeSpan.Zero),
        Freshness.Fresh,
        Person: person,
        Page: page,
        Events: events);

    private static IReadOnlyList<PlacedTarget> Targets(OverlayScreen screen) => AvaloniaTestHost.Run(() =>
    {
        using var renderer = new AvaloniaFrameRenderer(Size, Size);
        var root = OverlayView.Build(screen);
        renderer.Render(root);
        return OverlayTargets.Find(root);
    });

    private static byte[] Render(OverlayScreen screen) => AvaloniaTestHost.Run(() =>
    {
        using var renderer = new AvaloniaFrameRenderer(Size, Size);
        return renderer.Render(OverlayView.Build(screen)).ToArray();
    });

    [Fact]
    public void EveryScreenCarriesTheTabsThatLeaveIt()
    {
        // A panel a moderator can get into and not out of with a controller is worse than no
        // panel, so the tabs are on every screen. The wrist is not one of the three: it is not a
        // tab and cannot be reached from one, and the way off it is to take the panel off the
        // wrist.
        foreach (var page in Enum.GetValues<OverlayPage>().Where(p => p is not OverlayPage.Wrist))
        {
            var person = new UserSummary("usr_rin", "Rin", RosterStanding.Flagged, 2, null, [], []);
            var pages = Targets(Screen(page, person))
                .Select(t => t.Target)
                .OfType<OverlayTarget.GoTo>()
                .Select(t => t.Page)
                .ToList();

            Assert.Contains(OverlayPage.Instance, pages);
            Assert.Contains(OverlayPage.Events, pages);
        }
    }

    [Fact]
    public void ATapOnTheEventsTabIsTheEventsTabAndNotWhateverIsUnderIt()
    {
        // The same lookup the mouse over VRChat and a controller's ray both use, at the middle of
        // the drawn tab. The tab is the only way to the Events screen now that the feed under the
        // window over VRChat is gone.
        var target = AvaloniaTestHost.Run(() =>
        {
            using var renderer = new AvaloniaFrameRenderer(Size, Size);
            var root = OverlayView.Build(Screen(OverlayPage.Instance));
            renderer.Render(root);

            var tab = OverlayTargets
                .Find(root)
                .First(t => t.Target is OverlayTarget.GoTo { Page: OverlayPage.Events });

            return OverlayTargets.At(root, tab.Bounds.Center);
        });

        Assert.Equal(new OverlayTarget.GoTo(OverlayPage.Events), target);
    }

    [Fact]
    public void ThereIsNoPersonTabUntilSomebodyIsOpen()
    {
        // A tab that opens a blank card is a dead control.
        var pages = Targets(Screen(OverlayPage.Instance))
            .Select(t => t.Target)
            .OfType<OverlayTarget.GoTo>()
            .Select(t => t.Page)
            .ToList();

        Assert.DoesNotContain(OverlayPage.Person, pages);
    }

    [Fact]
    public void TheEventsScreenListsWhatTheLiveLinkHeard()
    {
        var screen = Screen(
            OverlayPage.Events,
            null,
            Event("e2", LiveEventKinds.FlaggedJoin),
            Event("e1", LiveEventKinds.PersonLeft));

        var targets = Targets(screen).Select(t => t.Target).ToList();

        Assert.Contains(targets, t => t is OverlayTarget.Events);
        Assert.Contains(targets, t => t is OverlayTarget.Person { SubjectId: "usr_rin" });
        Assert.Contains(Render(screen), b => b != 0);
    }

    [Fact]
    public void AnEmptyEventsScreenStillDraws()
    {
        var pixels = Render(Screen(OverlayPage.Events));

        Assert.Equal(Size * Size * 4, pixels.Length);
        Assert.Contains(pixels, b => b != 0);
    }

    [Fact]
    public void ThePersonScreenOffersBackAndRefreshAndNothingThatActs()
    {
        // The client's device token is ingest-scoped: it could not carry a ban, a kick or a warn
        // even if a control here tried. This pins the absence, because "add a ban button" is
        // exactly the well-meant change that would break the pairing model.
        var person = new UserSummary("usr_rin", "Rin", RosterStanding.Flagged, 2, DateTimeOffset.UnixEpoch, ["kicked before"], ["Member"]);

        var targets = Targets(Screen(OverlayPage.Person, person)).Select(t => t.Target).ToList();

        Assert.Contains(targets, t => t is OverlayTarget.BackFromPerson);
        Assert.Contains(targets, t => t is OverlayTarget.RefreshPerson);
        Assert.Contains(targets, t => t is OverlayTarget.OpenPersonPage);
        Assert.Contains(targets, t => t is OverlayTarget.CopyName);

        // The whole list of target kinds the panel has. Anything new has to be added here on
        // purpose, which is the point.
        Assert.All(targets, t => Assert.True(Allowed(t), $"Unexpected overlay target {t.GetType().Name}."));
    }

    [Theory]
    [InlineData("Fluffy Fox", false, true, true)]
    [InlineData("Fluffy Fox", null, true, true)]
    [InlineData("Fluffy Fox", true, true, false)]
    [InlineData(null, null, true, false)]
    [InlineData("Fluffy Fox", false, false, false)]
    public void MarkAvatarShowsOnlyWithAnAvatarNotYetListedAndAPanelThatCanSendIt(string? avatar, bool? listed, bool canMark, bool shown)
    {
        var person = new UserSummary("usr_rin", "Rin", RosterStanding.Member, 0, null, [], [], AvatarName: avatar, AvatarListed: listed);
        var screen = Screen(OverlayPage.Person, person) with { CanMarkAvatar = canMark };

        var targets = Targets(screen).Select(t => t.Target).ToList();

        Assert.Equal(shown, targets.Any(t => t is OverlayTarget.MarkAvatar));
        Assert.Contains(targets, t => t is OverlayTarget.BackFromPerson);
        Assert.Contains(targets, t => t is OverlayTarget.CopyName);
    }

    /// <summary>
    /// The whole list of target kinds the panel has. Anything new has to be added here on purpose,
    /// which is the point. The filter row's four only choose what a list shows; the last three are
    /// the bar's, which the headset draws under the panel (PanelFrameTests).
    /// </summary>
    private static bool Allowed(OverlayTarget target) =>
        target is OverlayTarget.GoTo or OverlayTarget.Person or OverlayTarget.BackFromPerson
            or OverlayTarget.RefreshPerson or OverlayTarget.OpenPersonPage or OverlayTarget.CopyName
            or OverlayTarget.MarkAvatar
            or OverlayTarget.Roster or OverlayTarget.Events or OverlayTarget.PersonCard
            or OverlayTarget.DismissAlert
            or OverlayTarget.Filter or OverlayTarget.FiltersToggle or OverlayTarget.Pick or OverlayTarget.ClearFilters or OverlayTarget.TypeName
            or OverlayTarget.Bar or OverlayTarget.Lock or OverlayTarget.ClickThrough;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThePersonCardOffersOpenInModbotAndCopyNameInEveryLook(bool inVRChatLook)
    {
        // One card is drawn for the desktop window and for the headset, in the headset's own look
        // or in VRChat's; every way of drawing it carries both buttons.
        var person = new UserSummary("usr_rin", "Rin", RosterStanding.Flagged, 2, DateTimeOffset.UnixEpoch, [], []);
        var look = inVRChatLook ? AuditLogRowsTests.VRChatLook() : OverlayLook.Headset;

        var targets = AvaloniaTestHost.Run(() =>
        {
            using var renderer = new AvaloniaFrameRenderer(Size, Size);
            var root = OverlayView.Build(Screen(OverlayPage.Person, person), null, look);
            renderer.Render(root);
            return OverlayTargets.Find(root);
        }).Select(t => t.Target).ToList();

        Assert.Contains(targets, t => t is OverlayTarget.OpenPersonPage);
        Assert.Contains(targets, t => t is OverlayTarget.CopyName);
    }

    [Fact]
    public void EveryFilterStateStillOffersNothingThatActsOnAPerson()
    {
        var events = new[] { Event("e1", LiveEventKinds.PersonJoined) };

        foreach (var part in Enum.GetValues<FilterPart>())
        {
            var filters = new ListFilters(Who: Who.Flagged, Name: "ri", Open: part);
            var screens = new[]
            {
                Screen(OverlayPage.Instance) with { RosterFilters = filters },
                Screen(OverlayPage.Events, null, events) with { EventFilters = filters },
            };

            foreach (var screen in screens)
                Assert.All(Targets(screen).Select(t => t.Target), t => Assert.True(Allowed(t), $"Unexpected overlay target {t.GetType().Name}."));
        }
    }

    private static IReadOnlyList<FilterPart> Parts(OverlayScreen screen) =>
        [.. Targets(screen).Select(t => t.Target).OfType<OverlayTarget.Filter>().Select(f => f.Part)];

    [Fact]
    public void TheInstanceListAndTheAuditLogEachHaveTheirOwnFilters()
    {
        Assert.Equal(
            [FilterPart.Who, FilterPart.Rank, FilterPart.EighteenPlus, FilterPart.Time, FilterPart.Name, FilterPart.Sort],
            Parts(Screen(OverlayPage.Instance) with { RosterFilters = new ListFilters(Shown: true) }));

        Assert.Equal(
            [FilterPart.Who, FilterPart.Rank, FilterPart.Kind, FilterPart.Time, FilterPart.Name],
            Parts(Screen(OverlayPage.Events, null, Event("e1", LiveEventKinds.PersonJoined)) with { EventFilters = new ListFilters(Shown: true) }));
    }

    [Fact]
    public void AClosedFilterRowIsOneFiltersButtonThatCountsTheFiltersOn()
    {
        var screen = Screen(OverlayPage.Instance) with { RosterFilters = new ListFilters(Who: Who.Flagged, Name: "ri") };

        var targets = Targets(screen).Select(t => t.Target).ToList();
        var texts = AvaloniaTestHost.Run(() => OverlayView.Build(screen).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList());

        Assert.Single(targets.OfType<OverlayTarget.FiltersToggle>());
        Assert.Empty(targets.OfType<OverlayTarget.Filter>());
        // The button adds its own open/shut arrow after the words.
        Assert.Contains(texts, t => t is not null && t.StartsWith("Filters (2)", StringComparison.Ordinal));
    }

    [Fact]
    public void AFilterRowTapIsForTheListItIsOver()
    {
        var lists = Targets(Screen(OverlayPage.Events, null, Event("e1", LiveEventKinds.PersonJoined)) with { EventFilters = new ListFilters(Shown: true) })
            .Select(t => t.Target)
            .OfType<OverlayTarget.Filter>()
            .Select(f => f.List)
            .Distinct();

        Assert.Equal([OverlayPage.Events], lists);
    }

    [Fact]
    public void AnEmptyAuditLogHasNoFiltersToShow()
    {
        Assert.Empty(Parts(Screen(OverlayPage.Events)));
    }

    [Fact]
    public void APickedFilterStaysInSightOverAListItEmptied()
    {
        // Otherwise a list the filters emptied would have no way back but to leave the instance.
        var screen = Screen(OverlayPage.Instance) with { RosterFilters = new ListFilters(Name: "nobody by this name") };

        Assert.Contains(Targets(screen), t => t.Target is OverlayTarget.FiltersToggle);
        Assert.Contains(Targets(screen), t => t.Target is OverlayTarget.ClearFilters);
        Assert.DoesNotContain(Targets(screen), t => t.Target is OverlayTarget.Person);
    }

    [Fact]
    public void ClearIsOfferedOnlyWhileSomethingIsPicked()
    {
        Assert.DoesNotContain(Targets(Screen(OverlayPage.Instance)), t => t.Target is OverlayTarget.ClearFilters);
        Assert.Contains(
            Targets(Screen(OverlayPage.Instance) with { RosterFilters = new ListFilters(Order: RosterOrder.Name) }),
            t => t.Target is OverlayTarget.ClearFilters);
    }

    [Fact]
    public void AnOpenRankFilterOffersEveryRankAndNotKnown()
    {
        var screen = Screen(OverlayPage.Instance) with { RosterFilters = new ListFilters(Open: FilterPart.Rank) };

        var choices = Targets(screen)
            .Select(t => t.Target)
            .OfType<OverlayTarget.Pick>()
            .Where(p => p.Part is FilterPart.Rank)
            .Select(p => p.Choice)
            .ToList();

        Assert.Equal(RankPick.Offered.Select(r => r is { } rank ? (int)rank : -1), choices);
    }

    [Fact]
    public void AnOpenNameFilterIsABoxHoldingTheName()
    {
        var screen = Screen(OverlayPage.Instance) with { RosterFilters = new ListFilters(Name: "ri", Open: FilterPart.Name) };

        var box = Assert.Single(Targets(screen).Select(t => t.Target).OfType<OverlayTarget.TypeName>());
        Assert.Equal(new OverlayTarget.TypeName(OverlayPage.Instance, "ri"), box);
    }

    [Fact]
    public void AFilteredRosterDrawsOnlyWhoItKept()
    {
        var screen = Screen(OverlayPage.Instance) with { RosterFilters = new ListFilters(Who: Who.Flagged) };

        var people = Targets(screen).Select(t => t.Target).OfType<OverlayTarget.Person>().Select(p => p.SubjectId);

        Assert.Equal(["usr_rin"], people);
    }

    [Fact]
    public void AFilteredAuditLogDrawsOnlyTheKindsPicked()
    {
        var events = new[] { Event("e1", LiveEventKinds.PersonJoined), Event("e2", LiveEventKinds.PersonLeft) };
        var joined = new KindPick().Toggle(LiveEventKinds.PersonJoined);

        var screen = Screen(OverlayPage.Events, null, events) with { EventFilters = new ListFilters(Kinds: joined) };

        Assert.Single(Targets(screen), t => t.Target is OverlayTarget.Person);
    }

    [Fact]
    public void AChangedFilterIsAChangeWorthRedrawing()
    {
        var plain = Screen(OverlayPage.Instance);

        Assert.False(plain.LooksTheSameAs(plain with { RosterFilters = new ListFilters(Open: FilterPart.Who) }));
        Assert.False(plain.LooksTheSameAs(plain with { EventFilters = new ListFilters(Who: Who.Staff) }));
        Assert.True(plain.LooksTheSameAs(plain with { RosterFilters = ListFilters.None }));
    }

    [Fact]
    public void TheClockRedrawsAListOncePerMinuteAndNothingElse()
    {
        var at = new DateTimeOffset(2026, 9, 26, 21, 0, 10, TimeSpan.Zero);
        var list = Screen(OverlayPage.Instance) with { Now = at };

        Assert.True(list.LooksTheSameAs(list with { Now = at.AddSeconds(30) }));
        Assert.False(list.LooksTheSameAs(list with { Now = at.AddMinutes(1) }));

        var person = new UserSummary("usr_rin", "Rin", RosterStanding.Flagged, 2, null, [], []);
        var card = Screen(OverlayPage.Person, person) with { Now = at };
        Assert.True(card.LooksTheSameAs(card with { Now = at.AddMinutes(5) }));
    }

    [Fact]
    public void ChangedArrivalTimesAreAChangeWorthRedrawing()
    {
        var at = new DateTimeOffset(2026, 9, 26, 21, 0, 0, TimeSpan.Zero);
        var screen = Screen(OverlayPage.Instance) with { Arrivals = new Dictionary<string, DateTimeOffset?> { ["usr_rin"] = at } };

        Assert.True(screen.LooksTheSameAs(screen with { Arrivals = new Dictionary<string, DateTimeOffset?> { ["usr_rin"] = at } }));
        Assert.False(screen.LooksTheSameAs(screen with { Arrivals = new Dictionary<string, DateTimeOffset?> { ["usr_rin"] = null } }));
        Assert.False(screen.LooksTheSameAs(screen with { Arrivals = null }));
    }

    [Fact]
    public void AskingForThePersonScreenWithNobodyOpenShowsTheRoster()
    {
        var targets = Targets(Screen(OverlayPage.Person)).Select(t => t.Target).ToList();

        Assert.Contains(targets, t => t is OverlayTarget.Roster);
    }

    [Fact]
    public void ChangingScreenIsAChangeWorthRedrawing()
    {
        var instance = Screen(OverlayPage.Instance);
        var events = Screen(OverlayPage.Events);

        Assert.False(instance.LooksTheSameAs(events));
        Assert.True(instance.LooksTheSameAs(Screen(OverlayPage.Instance)));
    }

    [Fact]
    public void ANewEventIsAChangeWorthRedrawing()
    {
        var one = Screen(OverlayPage.Events, null, Event("e1", LiveEventKinds.PersonJoined));
        var two = Screen(OverlayPage.Events, null, Event("e2", LiveEventKinds.PersonJoined), Event("e1", LiveEventKinds.PersonJoined));

        Assert.False(one.LooksTheSameAs(two));
    }

    /// <summary>
    /// The wrist screen is not the roster with smaller type: no tabs, no rows, nothing to scroll.
    /// A panel a sixth the width has room for a glance and nothing else.
    /// </summary>
    [Fact]
    public void TheWristScreenCarriesNoTabsAndNoRosterRows()
    {
        var targets = Targets(Screen(OverlayPage.Wrist)).Select(t => t.Target).ToList();

        Assert.DoesNotContain(targets, t => t is OverlayTarget.GoTo);
        Assert.DoesNotContain(targets, t => t is OverlayTarget.Person);
        Assert.DoesNotContain(targets, t => t is OverlayTarget.Roster);
    }

    /// <summary>A flagged arrival is the one thing on the wrist worth pressing, and it clears.</summary>
    [Fact]
    public void AFlaggedArrivalOnTheWristCanBeCleared()
    {
        var alert = new FlaggedJoinAlert("a1", "usr_rin", "Rin", "39911", "kicked before", 2, DateTimeOffset.UnixEpoch);
        var screen = Screen(OverlayPage.Wrist) with { Alert = alert };

        var targets = Targets(screen).Select(t => t.Target).ToList();

        Assert.Contains(targets, t => t is OverlayTarget.DismissAlert);
    }

    /// <summary>A possible crash names the people who were there just before it, and each is one press from their card.</summary>
    [Fact]
    public void APossibleCrashCardHasAPressForEachPersonItNames_AndStillClears()
    {
        var alert = new FlaggedJoinAlert(
            "a1", "", null, "39911", "5 people left within 5 seconds", 0, DateTimeOffset.UnixEpoch,
            Kind: FlaggedJoinAlert.CrashKind,
            People: [new CrashPerson("usr_changer", "Changer", "changed avatar"), new CrashPerson("usr_joiner", "Joiner", "joined")]);
        // The roster would add a press for each of its own rows, so a filter that keeps nobody leaves
        // the crash card's presses alone.
        var screen = Screen(OverlayPage.Instance) with { Alert = alert, RosterFilters = new ListFilters(Name: "nobody by this name") };

        var targets = Targets(screen).Select(t => t.Target).ToList();

        Assert.Equal(["usr_changer", "usr_joiner"], targets.OfType<OverlayTarget.Person>().Select(p => p.SubjectId));
        Assert.Contains(targets, t => t is OverlayTarget.DismissAlert);
    }

    /// <summary>Moving on or off the wrist redraws, because the panel shows something else there.</summary>
    [Fact]
    public void GoingToTheWristIsAChangeWorthRedrawing()
    {
        Assert.False(Screen(OverlayPage.Instance).LooksTheSameAs(Screen(OverlayPage.Wrist)));
        Assert.True(Screen(OverlayPage.Wrist).LooksTheSameAs(Screen(OverlayPage.Wrist)));
    }

    private static UserSummary Person(
        int? timesSeen = null,
        DateTimeOffset? firstSeenAt = null,
        int? noteCount = null,
        string? lastAction = null,
        DateTimeOffset? lastActionAt = null,
        bool? watched = null,
        DateOnly? accountMadeOn = null,
        bool? discordLinked = null,
        DateTimeOffset? eighteenPlusCheckedAt = null,
        IReadOnlyList<string>? olderNames = null,
        bool? openReport = null,
        IReadOnlyList<TogetherPerson>? cameInWith = null,
        IReadOnlyList<TogetherPerson>? oftenWith = null) =>
        new("usr_rin", "Rin", RosterStanding.Flagged, 2, null, [], [],
            TimesSeen: timesSeen, FirstSeenAt: firstSeenAt, NoteCount: noteCount,
            LastAction: lastAction, LastActionAt: lastActionAt, Watched: watched,
            AccountMadeOn: accountMadeOn, DiscordLinked: discordLinked,
            EighteenPlusCheckedAt: eighteenPlusCheckedAt, OlderNames: olderNames, OpenReport: openReport,
            CameInWith: cameInWith, OftenWith: oftenWith);

    /// <summary>A label and a value each, in the order seen, notes, last action: three short lines at most.</summary>
    [Fact]
    public void ThePersonCardSaysWhatTheServerHoldsInThreeShortLines()
    {
        var lines = OverlayView.PersonDetailLines(Person(
            12, new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero),
            2, "Ban", new DateTimeOffset(2026, 11, 10, 18, 0, 0, TimeSpan.Zero), true));

        Assert.Equal(
            ["Seen 12 · First seen 2026-03-02", "Notes 2 · Watched", "Last action Ban · 2026-11-10"],
            lines);
    }

    /// <summary>Somebody new to the group has nothing to say, so the card has no lines.</summary>
    [Fact]
    public void ThePersonCardHasNoDetailLinesForSomebodyTheServerHasNothingOn()
    {
        Assert.Empty(OverlayView.PersonDetailLines(Person(watched: false)));
    }

    /// <summary>A server too old to send the new values leaves them null, and the lines stay out.</summary>
    [Fact]
    public void ThePersonCardLeavesOutWhatAnOldServerDoesNotSend()
    {
        Assert.Empty(OverlayView.PersonDetailLines(Person()));
    }

    /// <summary>A line with only one part carries that part and no stray separator.</summary>
    [Fact]
    public void ALineWithOnePartCarriesNoSeparator()
    {
        var lines = OverlayView.PersonDetailLines(Person(noteCount: 1, lastAction: "Kick"));

        Assert.Equal(["Notes 1", "Last action Kick"], lines);
    }

    /// <summary>The new lines come first, then the older ones, each with the parts the server sent.</summary>
    [Fact]
    public void ThePersonCardShowsAccountAgeDiscordEighteenPlusOlderNamesAndAnOpenReport()
    {
        var lines = OverlayView.PersonDetailLines(Person(
            12, new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero),
            accountMadeOn: new DateOnly(2021, 4, 9),
            discordLinked: true,
            eighteenPlusCheckedAt: new DateTimeOffset(2026, 1, 2, 9, 0, 0, TimeSpan.Zero),
            olderNames: ["Rin Old", "Rinny"],
            openReport: true));

        Assert.Equal(
            [
                "VRChat account made 2021-04-09",
                "Discord linked · 18+ checked 2026-01-02",
                "Was called Rin Old, Rinny",
                "Open report",
                "Seen 12 · First seen 2026-03-02",
            ],
            lines);
    }

    /// <summary>A person with no Discord link says so, and a card without that knowledge says nothing.</summary>
    [Fact]
    public void ThePersonCardSaysDiscordNotLinkedOnlyWhenTheServerSaidSo()
    {
        Assert.Equal(["Discord not linked"], OverlayView.PersonDetailLines(Person(discordLinked: false)));
        Assert.Empty(OverlayView.PersonDetailLines(Person(discordLinked: null)));
    }

    /// <summary>No older names, no open report and a false report flag leave their lines out.</summary>
    [Fact]
    public void ThePersonCardLeavesOutNamesAndReportWhenThereIsNothingBehindThem()
    {
        Assert.Empty(OverlayView.PersonDetailLines(Person(olderNames: [], openReport: false)));
        Assert.Empty(OverlayView.PersonDetailLines(Person(olderNames: null, openReport: null)));
    }

    /// <summary>The open report line says one is waiting and nothing about who made it.</summary>
    [Fact]
    public void TheOpenReportLineNamesNobody()
    {
        var lines = OverlayView.PersonDetailLines(Person(openReport: true));

        Assert.Equal(["Open report"], lines);
    }

    /// <summary>The card is redrawn when one of the new lines changes.</summary>
    [Fact]
    public void TheScreenIsRedrawnWhenAnOpenReportAppears()
    {
        var before = Screen(OverlayPage.Wrist, Person(openReport: false));
        var after = Screen(OverlayPage.Wrist, Person(openReport: true));

        Assert.False(before.LooksTheSameAs(after));
    }

    /// <summary>Each name, then in brackets how many visits (the second line only) and their own flag; "1 time" for one.</summary>
    [Fact]
    public void ThePersonCardNamesWhoCameInWithAndWhoIsOftenHereWith()
    {
        var lines = OverlayView.PersonDetailLines(Person(
            cameInWith: [new TogetherPerson("usr_a", "Rin", "Nuisance"), new TogetherPerson("usr_b", "Sam")],
            oftenWith:
            [
                new TogetherPerson("usr_a", "Rin", "Nuisance", 4),
                new TogetherPerson("usr_b", "Sam", null, 3),
                new TogetherPerson("usr_c", "Kit", null, 1),
            ]));

        Assert.Equal(
            [
                "Came in with: Rin (Nuisance), Sam",
                "Often here with: Rin (4 times · Nuisance), Sam (3 times), Kit (1 time)",
            ],
            lines);
    }

    /// <summary>A name that is not known is shown as the id; no list, or an empty one, leaves its line out.</summary>
    [Fact]
    public void ThePersonCardLeavesOutAnEmptyCameInWithAndOftenHereWithLine()
    {
        Assert.Empty(OverlayView.PersonDetailLines(Person(cameInWith: null, oftenWith: null)));
        Assert.Empty(OverlayView.PersonDetailLines(Person(cameInWith: [], oftenWith: [])));
        Assert.Equal(
            ["Came in with: usr_x"],
            OverlayView.PersonDetailLines(Person(cameInWith: [new TogetherPerson("usr_x", null)])));
    }

    [Fact]
    public void TheScreenIsRedrawnWhenSomebodyWhoCameInWithAppears()
    {
        var before = Screen(OverlayPage.Wrist, Person());
        var after = Screen(OverlayPage.Wrist, Person(cameInWith: [new TogetherPerson("usr_a", "Rin")]));

        Assert.False(before.LooksTheSameAs(after));
        Assert.True(after.LooksTheSameAs(Screen(OverlayPage.Wrist, Person(cameInWith: [new TogetherPerson("usr_a", "Rin")]))));
    }

    [Theory]
    [InlineData(1, "A")]
    [InlineData(2, "B")]
    [InlineData(26, "Z")]
    [InlineData(27, "AA")]
    [InlineData(28, "AB")]
    public void AGroupNumberIsShownAsALetter(int group, string letter)
    {
        Assert.Equal(letter, OverlayView.GroupLetter(group));
    }
}
