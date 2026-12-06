using Modbot.Companion.Instances;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;
using Modbot.Companion.Sounds;
using Modbot.Companion.Voice;
using Modbot.TestSupport;

namespace Modbot.Companion.Tests.Presentation;

/// <summary>
/// A flagged person walking in is told once: the flagged pop-up, sound and voice, and no plain
/// "Joined" beside it. Either can come first: the log's own join line, or the paired server's
/// alert.
/// </summary>
public class FlaggedJoinIsOneAlertTests
{
    private readonly FakeClock _clock = new();

    private static InstanceLocation Instance()
    {
        Assert.True(InstanceLocation.TryParse("wrld_4b34:39911~group(grp_cats)~groupAccessType(members)~region(use)", out var location));
        return location;
    }

    private ObservedPresence Joined(string id, string name)
        => new(PresenceKind.Joined, _clock.UtcNow.DateTime, id, name, Instance());

    private static FlaggedJoinAlert Alert(string id, string name)
        => new("a-" + id, id, name, "39911", "kicked before", 1, DateTimeOffset.UnixEpoch);

    /// <summary>What the overlay does when the server's alert is accepted.</summary>
    private static void ServerAlert(PopUps popUps, FlaggedJoinAlert alert)
        => popUps.Show(PopUp.FlaggedJoin(alert, null, null), NotificationKind.FlaggedJoin);

    private EventNotifier Notifier(PopUps popUps, Func<ObservedPresence, bool>? infoComing = null) => new(
        () => "usr_me",
        (popUp, kind) => popUps.Show(popUp, kind),
        clock: _clock,
        infoComingFor: infoComing);

    private static string[] Headings(PopUps popUps) => [.. popUps.Current().Select(p => p.Heading)];

    // Pop-ups

    [Fact]
    public void PlainJoinFirstIsTakenDownWhenTheFlaggedOneComes()
    {
        var popUps = new PopUps(_clock);
        var notifier = Notifier(popUps);

        notifier.Offer([Joined("usr_rin", "Rin")]);
        Assert.Equal(["Joined"], Headings(popUps));

        ServerAlert(popUps, Alert("usr_rin", "Rin"));

        Assert.Equal(["Flagged user joined"], Headings(popUps));
    }

    [Fact]
    public void FlaggedFirstMeansThePlainJoinIsNeverShown()
    {
        var popUps = new PopUps(_clock);
        var notifier = Notifier(popUps);

        ServerAlert(popUps, Alert("usr_rin", "Rin"));
        _clock.Advance(TimeSpan.FromSeconds(1));
        notifier.Offer([Joined("usr_rin", "Rin")]);

        Assert.Equal(["Flagged user joined"], Headings(popUps));
    }

    [Fact]
    public void AJoinStillWaitingForInfoIsNotShownOnceTheFlaggedOneIsUp()
    {
        var popUps = new PopUps(_clock);
        var notifier = Notifier(popUps, _ => true);

        notifier.Offer([Joined("usr_rin", "Rin")]);
        Assert.Empty(popUps.Current());

        ServerAlert(popUps, Alert("usr_rin", "Rin"));
        _clock.Advance(EventNotifier.InfoWait);
        notifier.TellWaiting();

        Assert.Equal(["Flagged user joined"], Headings(popUps));
    }

    [Fact]
    public void PlainJoinStaysWhenTheModeratorHasFlaggedJoinOff()
    {
        var popUps = new PopUps(_clock) { Wanted = kind => kind is not NotificationKind.FlaggedJoin };
        var notifier = Notifier(popUps);

        // Plain first, then the flagged one the filters refuse: nothing is taken down.
        notifier.Offer([Joined("usr_rin", "Rin")]);
        ServerAlert(popUps, Alert("usr_rin", "Rin"));
        Assert.Equal(["Joined"], Headings(popUps));

        // Flagged first, refused: the plain one still goes up.
        ServerAlert(popUps, Alert("usr_kai", "Kai"));
        notifier.Offer([Joined("usr_kai", "Kai")]);
        Assert.Equal(["Joined", "Joined"], Headings(popUps));
    }

    [Fact]
    public void SomebodyElsesPlainJoinIsLeftAlone()
    {
        var popUps = new PopUps(_clock);
        var notifier = Notifier(popUps);

        notifier.Offer([Joined("usr_kai", "Kai")]);
        ServerAlert(popUps, Alert("usr_rin", "Rin"));
        notifier.Offer([Joined("usr_mio", "Mio")]);

        Assert.Equal(["Joined", "Flagged user joined", "Joined"], Headings(popUps));
    }

    [Fact]
    public void ARejoinLongAfterTheFlaggedOneIsAPlainJoinAgain()
    {
        var popUps = new PopUps(_clock) { Dwell = TimeSpan.FromMinutes(5) };
        var notifier = Notifier(popUps);

        ServerAlert(popUps, Alert("usr_rin", "Rin"));
        _clock.Advance(FlaggedJoinMemory.Window + TimeSpan.FromSeconds(1));
        notifier.Offer([Joined("usr_rin", "Rin")]);

        Assert.Equal(["Joined", "Flagged user joined"], Headings(popUps));
    }

    [Fact]
    public void ALeaveAndQuickRejoinIsAPlainJoinAgain()
    {
        var popUps = new PopUps(_clock) { Dwell = TimeSpan.FromMinutes(5) };
        var notifier = Notifier(popUps);

        ServerAlert(popUps, Alert("usr_rin", "Rin"));
        _clock.Advance(TimeSpan.FromSeconds(2));
        notifier.Offer([new ObservedPresence(PresenceKind.Left, _clock.UtcNow.DateTime, "usr_rin", "Rin", Instance())]);
        _clock.Advance(TimeSpan.FromSeconds(2));
        notifier.Offer([Joined("usr_rin", "Rin")]);

        Assert.Contains("Joined", Headings(popUps));
    }

    // Voice

    [Fact]
    public void VoiceSaysOnlyTheFlaggedLineWhenThePlainJoinIsStillWaiting()
    {
        var queue = new AnnouncementQueue(_clock);

        queue.Add(AnnouncementKind.Joined, "Rin", "usr_rin");
        queue.Add(AnnouncementKind.FlaggedJoin, "Flagged user Rin joined", "usr_rin");

        Assert.Equal("Flagged user Rin joined", queue.Next());
        Assert.Null(queue.Next());
    }

    [Fact]
    public void VoiceDoesNotQueueAPlainJoinAfterTheFlaggedLine()
    {
        var queue = new AnnouncementQueue(_clock);

        queue.Add(AnnouncementKind.FlaggedJoin, "Flagged user Rin joined", "usr_rin");
        queue.Add(AnnouncementKind.Joined, "Rin", "usr_rin");

        Assert.Equal("Flagged user Rin joined", queue.Next());
        Assert.Null(queue.Next());
    }

    [Fact]
    public void VoiceStillSaysTheOthersWhoJoinedWithAFlaggedPerson()
    {
        var queue = new AnnouncementQueue(_clock);

        queue.Add(AnnouncementKind.Joined, "Rin", "usr_rin");
        queue.Add(AnnouncementKind.Joined, "Kai", "usr_kai");
        queue.Add(AnnouncementKind.FlaggedJoin, "Flagged user Rin joined", "usr_rin");

        Assert.Equal("Flagged user Rin joined", queue.Next());
        Assert.Equal("Kai joined your world", queue.Next());
    }

    [Fact]
    public void VoiceKeepsThePlainJoinWhenNoFlaggedLineWasQueued()
    {
        // The flagged voice off: the announcer never queues it, so nothing holds the plain one back.
        var queue = new AnnouncementQueue(_clock);

        queue.Add(AnnouncementKind.Joined, "Rin", "usr_rin");

        Assert.Equal("Rin joined your world", queue.Next());
    }

    [Fact]
    public void VoiceSaysAPlainJoinAgainAfterTheWindow()
    {
        var queue = new AnnouncementQueue(_clock);

        queue.Add(AnnouncementKind.FlaggedJoin, "Flagged user Rin joined", "usr_rin");
        Assert.NotNull(queue.Next());
        _clock.Advance(FlaggedJoinMemory.Window + TimeSpan.FromSeconds(1));
        queue.Add(AnnouncementKind.Joined, "Rin", "usr_rin");

        Assert.Equal("Rin joined your world", queue.Next());
    }

    [Fact]
    public void VoiceSaysAPlainJoinAgainWhenTheyLeftAndCameBack()
    {
        var queue = new AnnouncementQueue(_clock);

        queue.Add(AnnouncementKind.FlaggedJoin, "Flagged user Rin joined", "usr_rin");
        Assert.NotNull(queue.Next());
        queue.Left("usr_rin");
        queue.Add(AnnouncementKind.Joined, "Rin", "usr_rin");

        Assert.Equal("Rin joined your world", queue.Next());
    }

    // Sound

    [Fact]
    public void SoundIsOnlyTheFlaggedOneWhenTheAlertCameFirst()
    {
        var rule = new BleepRule(_clock);

        Assert.Equal(Tune.Alert, rule.Ask(NotificationKind.FlaggedJoin, "usr_rin"));
        _clock.Advance(TimeSpan.FromSeconds(6));

        Assert.Null(rule.Ask(NotificationKind.Joined, "usr_rin"));
    }

    [Fact]
    public void SoundIsStillTheFlaggedOneWhenThePlainChimeAlreadyPlayed()
    {
        var rule = new BleepRule(_clock);

        Assert.Equal(Tune.Chime, rule.Ask(NotificationKind.Joined, "usr_rin"));
        _clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(Tune.Alert, rule.Ask(NotificationKind.FlaggedJoin, "usr_rin"));
    }

    [Fact]
    public void SoundKeepsThePlainChimeForSomebodyNoAlertWasAbout()
    {
        var rule = new BleepRule(_clock);

        Assert.Equal(Tune.Alert, rule.Ask(NotificationKind.FlaggedJoin, "usr_rin"));
        _clock.Advance(TimeSpan.FromSeconds(6));

        Assert.Equal(Tune.Chime, rule.Ask(NotificationKind.Joined, "usr_kai"));
    }

    [Fact]
    public void SoundKeepsThePlainChimeOnceTheWindowHasPassed()
    {
        var rule = new BleepRule(_clock);

        Assert.Equal(Tune.Alert, rule.Ask(NotificationKind.FlaggedJoin, "usr_rin"));
        _clock.Advance(FlaggedJoinMemory.Window + TimeSpan.FromSeconds(1));

        Assert.Equal(Tune.Chime, rule.Ask(NotificationKind.Joined, "usr_rin"));
    }

    [Fact]
    public void SoundIsAPlainChimeAgainWhenTheyLeftAndCameBack()
    {
        var rule = new BleepRule(_clock);

        Assert.Equal(Tune.Alert, rule.Ask(NotificationKind.FlaggedJoin, "usr_rin"));
        _clock.Advance(TimeSpan.FromSeconds(6));
        rule.Left("usr_rin");

        Assert.Equal(Tune.Chime, rule.Ask(NotificationKind.Joined, "usr_rin"));
    }
}
