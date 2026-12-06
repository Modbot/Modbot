using Modbot.Companion.Updating;

namespace Modbot.Companion.Tests.Updating;

/// <summary>
/// What a start learns from the update record: one test per row of the decision, because each row
/// is a different thing the moderator sees (nothing, a failed update, a version that did not
/// start, a start that opens only the window).
/// </summary>
public class UpdateDecisionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static UpdateRecord Record(
        string from = "2026.9.2",
        string to = "2026.9.3",
        int tries = 1,
        bool back = false,
        int starts = 0,
        bool confirmed = false,
        string? skip = null,
        string? previous = "2026.9.1",
        DateTimeOffset? at = null)
        => new()
        {
            From = from,
            To = to,
            Tries = tries,
            Back = back,
            Starts = starts,
            Confirmed = confirmed,
            Skip = skip,
            Previous = previous,
            At = at ?? Now.AddDays(-1),
        };

    [Fact]
    public void WithNoRecordAndNothingDownloadedNothingHappens()
    {
        var verdict = UpdateDecision.Decide(null, "2026.9.2", null, Now);

        Assert.Null(verdict.Trouble);
        Assert.Null(verdict.GoBackTo);
        Assert.Equal(UpdateInstall.None, verdict.Install);
        Assert.False(verdict.SafeStart);
        Assert.Null(verdict.Write);
    }

    [Fact]
    public void WithNoRecordADownloadedUpdateIsInstalled()
    {
        var verdict = UpdateDecision.Decide(null, "2026.9.2", "2026.9.3", Now);

        Assert.Equal(UpdateInstall.Pending, verdict.Install);
        Assert.Null(verdict.Trouble);
    }

    [Fact]
    public void ARunningVersionThatWasConfirmedOffersGoBackForFourteenDays()
    {
        var record = Record(confirmed: true, tries: 0, at: Now.AddDays(-13));

        var verdict = UpdateDecision.Decide(record, "2026.9.3", null, Now);

        Assert.Equal("2026.9.1", verdict.GoBackTo);
        Assert.Null(verdict.Trouble);
        Assert.Null(verdict.Write);
        Assert.False(verdict.SafeStart);
    }

    [Fact]
    public void GoBackIsNotOfferedAfterFourteenDays()
    {
        var record = Record(confirmed: true, tries: 0, at: Now.AddDays(-15));

        Assert.Null(UpdateDecision.Decide(record, "2026.9.3", null, Now).GoBackTo);
    }

    [Fact]
    public void GoBackIsNotOfferedWhenThereIsNoVersionBefore()
    {
        var record = Record(confirmed: true, tries: 0, previous: null);

        Assert.Null(UpdateDecision.Decide(record, "2026.9.3", null, Now).GoBackTo);
    }

    [Fact]
    public void ANewVersionOnItsFirstStartWritesThatItStartedAndShowsNothing()
    {
        var verdict = UpdateDecision.Decide(Record(starts: 0), "2026.9.3", null, Now);

        Assert.Null(verdict.Trouble);
        Assert.Null(verdict.GoBackTo);
        Assert.False(verdict.SafeStart);
        Assert.Equal(1, verdict.Write?.Starts);
    }

    [Fact]
    public void ANewVersionThatStartedOnceWithoutLastingDidNotStartProperlyAndOffersTheOldOne()
    {
        var verdict = UpdateDecision.Decide(Record(starts: 1), "2026.9.3", null, Now);

        Assert.Equal(UpdateTroubleKind.DidNotStart, verdict.Trouble?.Kind);
        Assert.Equal("2026.9.3 did not start properly", verdict.Trouble?.Line);
        Assert.Equal("2026.9.2", verdict.GoBackTo);
        Assert.False(verdict.SafeStart);
        Assert.Equal(2, verdict.Write?.Starts);
    }

    [Fact]
    public void ANewVersionThatStartedTwiceWithoutLastingOpensOnlyTheWindow()
    {
        var verdict = UpdateDecision.Decide(Record(starts: 2), "2026.9.3", null, Now);

        Assert.True(verdict.SafeStart);
        Assert.Equal(UpdateTroubleKind.DidNotStart, verdict.Trouble?.Kind);
        Assert.Equal("2026.9.2", verdict.GoBackTo);
        Assert.Equal(3, verdict.Write?.Starts);
    }

    [Fact]
    public void AVersionReachedByGoingBackOffersNoGoBackEvenWhenItDoesNotStart()
    {
        var record = Record(from: "2026.9.3", to: "2026.9.2", back: true, starts: 1);

        var verdict = UpdateDecision.Decide(record, "2026.9.2", null, Now);

        Assert.Equal(UpdateTroubleKind.DidNotStart, verdict.Trouble?.Kind);
        Assert.Null(verdict.GoBackTo);
    }

    [Fact]
    public void AnUpdateThatWasAskedForAndNotTriedYetIsInstalled()
    {
        var verdict = UpdateDecision.Decide(Record(tries: 0), "2026.9.2", "2026.9.3", Now);

        Assert.Equal(UpdateInstall.Pending, verdict.Install);
        Assert.Null(verdict.Trouble);
    }

    [Fact]
    public void AGoBackThatWasAskedForAndNotTriedYetIsInstalled()
    {
        var record = Record(from: "2026.9.3", to: "2026.9.2", tries: 0, back: true);

        var verdict = UpdateDecision.Decide(record, "2026.9.3", null, Now);

        Assert.Equal(UpdateInstall.GoBack, verdict.Install);
        Assert.Null(verdict.Trouble);
    }

    [Fact]
    public void AnUpdateThatWasTriedAndLeftTheOldVersionRunningFailedAndIsNotTriedAgainByItself()
    {
        var verdict = UpdateDecision.Decide(Record(tries: 1), "2026.9.2", "2026.9.3", Now);

        Assert.Equal(UpdateTroubleKind.InstallFailed, verdict.Trouble?.Kind);
        Assert.Equal("Update 2026.9.3 failed, still on 2026.9.2", verdict.Trouble?.Line);
        Assert.Equal(UpdateInstall.None, verdict.Install);
    }

    [Fact]
    public void AFailedUpdateStillOffersGoBackWhileTheVersionBeforeIsFresh()
    {
        var record = Record(tries: 1, previous: "2026.9.1", at: Now.AddHours(-2));

        var verdict = UpdateDecision.Decide(record, "2026.9.2", "2026.9.3", Now);

        Assert.Equal(UpdateTroubleKind.InstallFailed, verdict.Trouble?.Kind);
        Assert.Equal("2026.9.1", verdict.GoBackTo);
        Assert.Equal(UpdateInstall.None, verdict.Install);
    }

    [Fact]
    public void ADifferentDownloadedVersionIsInstalledEvenAfterAFailure()
    {
        var verdict = UpdateDecision.Decide(Record(tries: 1), "2026.9.2", "2026.9.4", Now);

        Assert.Equal(UpdateInstall.Pending, verdict.Install);
        Assert.Equal(UpdateTroubleKind.InstallFailed, verdict.Trouble?.Kind);
    }

    [Fact]
    public void AGoBackThatWasTriedAndLeftTheNewVersionRunningFailedToo()
    {
        var record = Record(from: "2026.9.3", to: "2026.9.2", tries: 1, back: true);

        var verdict = UpdateDecision.Decide(record, "2026.9.3", null, Now);

        Assert.Equal(UpdateTroubleKind.GoBackFailed, verdict.Trouble?.Kind);
        Assert.Equal("Could not go back to 2026.9.2", verdict.Trouble?.Line);
        Assert.Equal(UpdateInstall.None, verdict.Install);
    }

    [Fact]
    public void ARecordFromAnEarlierUpdateSaysNothingAboutThisVersion()
    {
        var verdict = UpdateDecision.Decide(Record(), "2026.9.5", "2026.9.6", Now);

        Assert.Null(verdict.Trouble);
        Assert.Null(verdict.GoBackTo);
        Assert.Null(verdict.Write);
        Assert.Equal(UpdateInstall.Pending, verdict.Install);
    }

    [Fact]
    public void AVersionTheModeratorWentBackFromIsNotInstalledAgainByAStart()
    {
        var record = Record(from: "2026.9.3", to: "2026.9.2", back: true, confirmed: true, tries: 0, skip: "2026.9.3");

        Assert.Equal(UpdateInstall.None, UpdateDecision.Decide(record, "2026.9.2", "2026.9.3", Now).Install);
        Assert.Equal(UpdateInstall.Pending, UpdateDecision.Decide(record, "2026.9.2", "2026.9.4", Now).Install);
    }

    [Fact]
    public void AnInstallingRecordWhosePendingUpdateWasNotAppliedGivesInstallFailedWithGoBack()
    {
        // The state Updates.InstallDownloadedUpdate leaves behind when the installer did not swap
        // the files: tried once, the old version is still running, the version before is fresh.
        var installing = UpdateRecords.Installing(
            Record(from: "2026.9.2", to: "2026.9.2", confirmed: true, tries: 0, previous: "2026.9.1", at: Now.AddHours(-3)),
            "2026.9.2",
            "2026.9.3",
            back: false);

        var verdict = UpdateDecision.Decide(installing, "2026.9.2", "2026.9.3", Now);

        Assert.Equal(UpdateTroubleKind.InstallFailed, verdict.Trouble?.Kind);
        Assert.Equal("2026.9.3", verdict.Trouble?.Version);
        Assert.Equal("2026.9.1", verdict.GoBackTo);
        Assert.Equal(UpdateInstall.None, verdict.Install);
    }

    [Fact]
    public void ConfirmMarksTheRunningVersionAsWorkingAndRemembersTheOneBefore()
    {
        var confirmed = UpdateDecision.Confirm(Record(starts: 2), "2026.9.3", Now);

        Assert.NotNull(confirmed);
        Assert.True(confirmed.Confirmed);
        Assert.Equal("2026.9.2", confirmed.Previous);
        Assert.Equal(0, confirmed.Starts);
        Assert.Equal(0, confirmed.Tries);
        Assert.Equal(Now, confirmed.At);
    }

    [Fact]
    public void ConfirmAfterGoingBackRemembersNoVersionBefore()
    {
        var confirmed = UpdateDecision.Confirm(
            Record(from: "2026.9.3", to: "2026.9.2", back: true), "2026.9.2", Now);

        Assert.NotNull(confirmed);
        Assert.Null(confirmed.Previous);
        Assert.Null(UpdateDecision.GoBackOffer(confirmed, Now));
    }

    [Fact]
    public void ConfirmChangesNothingForARecordThatIsAlreadyConfirmedOrIsAboutAnotherVersionOrIsMissing()
    {
        Assert.Null(UpdateDecision.Confirm(Record(confirmed: true), "2026.9.3", Now));
        Assert.Null(UpdateDecision.Confirm(Record(), "2026.9.2", Now));
        Assert.Null(UpdateDecision.Confirm(null, "2026.9.3", Now));
    }

    [Fact]
    public void AfterACleanExitAnUnconfirmedVersionIsNotCountedAsAFailedStart()
    {
        var after = UpdateDecision.AfterCleanExit(Record(starts: 2), "2026.9.3");

        Assert.Equal(0, after?.Starts);
    }

    [Fact]
    public void AfterACleanExitNothingChangesWhenThereIsNothingToClear()
    {
        Assert.Null(UpdateDecision.AfterCleanExit(Record(starts: 0), "2026.9.3"));
        Assert.Null(UpdateDecision.AfterCleanExit(Record(starts: 2, confirmed: true), "2026.9.3"));
        Assert.Null(UpdateDecision.AfterCleanExit(Record(starts: 2), "2026.9.2"));
        Assert.Null(UpdateDecision.AfterCleanExit(null, "2026.9.3"));
    }
}
