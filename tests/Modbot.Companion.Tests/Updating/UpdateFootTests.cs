using Modbot.Companion.Journal;
using Modbot.Companion.Presentation;
using Modbot.Companion.Updating;
using Modbot.TestSupport;

namespace Modbot.Companion.Tests.Updating;

/// <summary>What the sidebar's foot says and offers about updates.</summary>
public class UpdateFootTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "modbot-update-foot-tests", Guid.NewGuid().ToString("n"));

    private readonly FakeClock _clock = new();

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);

        GC.SuppressFinalize(this);
    }

    private CompanionAppState State() => new(_clock, new SentJournal(Path.Combine(_directory, "sent.jsonl"), _clock));

    private static UpdateTrouble Failed => new(UpdateTroubleKind.InstallFailed, "2026.9.3", "2026.9.2");

    [Fact]
    public void AFailedUpdateWithAGoBackOffersTheLineTryAgainAndGoBack()
    {
        // The acceptance case: update 2026.9.3 failed, still on 2026.9.2, 2026.9.1 to go back to.
        var state = State();
        state.UpdateTrouble = Failed;
        state.GoBackTo = "2026.9.1";
        state.CanCheckForUpdates = true;

        var foot = UpdateFoot.From(state.Snapshot());

        Assert.Equal("Update 2026.9.3 failed, still on 2026.9.2", foot.Line);
        Assert.True(foot.IsProblem);
        Assert.True(foot.ShowTryAgain);
        Assert.False(foot.ShowRestart);
        Assert.Equal("2026.9.1", foot.GoBackTo);
        Assert.Equal("Go back to 2026.9.1", foot.GoBackCaption);
        Assert.True(foot.ShowCheck);
    }

    [Fact]
    public void WithNothingToSayTheLineIsEmpty()
    {
        var state = State();
        state.CanCheckForUpdates = true;

        var foot = UpdateFoot.From(state.Snapshot());

        Assert.Equal("", foot.Line);
        Assert.False(foot.IsProblem);
        Assert.False(foot.ShowRestart);
        Assert.False(foot.ShowTryAgain);
        Assert.Null(foot.GoBackTo);
        Assert.Equal("", foot.GoBackCaption);
        Assert.True(foot.ShowCheck);
    }

    [Fact]
    public void ADownloadedUpdateTakesTheLineFromTheFailureAndHidesTryAgain()
    {
        var state = State();
        state.UpdateTrouble = Failed;
        state.UpdateReady = "2026.9.4";
        state.CanCheckForUpdates = true;

        var foot = UpdateFoot.From(state.Snapshot());

        Assert.Equal("Update 2026.9.4 is ready", foot.Line);
        Assert.False(foot.IsProblem);
        Assert.True(foot.ShowRestart);
        Assert.False(foot.ShowTryAgain);
        Assert.False(foot.ShowCheck);
    }

    [Fact]
    public void AnUpdateBeingDownloadedTakesTheLineFromTheFailureAndHidesTryAgain()
    {
        var state = State();
        state.UpdateTrouble = Failed;
        state.UpdateFound = "2026.9.4";
        state.CanCheckForUpdates = true;

        var foot = UpdateFoot.From(state.Snapshot());

        Assert.Equal("Downloading update 2026.9.4", foot.Line);
        Assert.False(foot.IsProblem);
        Assert.False(foot.ShowRestart);
        Assert.False(foot.ShowTryAgain);
        Assert.False(foot.ShowCheck);
    }

    [Theory]
    [InlineData(UpdateTroubleKind.InstallFailed, true)]
    [InlineData(UpdateTroubleKind.GoBackFailed, true)]
    [InlineData(UpdateTroubleKind.DidNotStart, false)]
    public void TryAgainIsOnlyForAnInstallThatDidNotHappen(UpdateTroubleKind kind, bool expected)
    {
        var state = State();
        state.UpdateTrouble = new UpdateTrouble(kind, "2026.9.3", "2026.9.2");

        var foot = UpdateFoot.From(state.Snapshot());

        Assert.True(foot.IsProblem);
        Assert.Equal(expected, foot.ShowTryAgain);
    }

    [Fact]
    public void AVersionThatDidNotStartStillOffersGoBack()
    {
        var state = State();
        state.UpdateTrouble = new UpdateTrouble(UpdateTroubleKind.DidNotStart, "2026.9.3", "2026.9.3");
        state.GoBackTo = "2026.9.2";

        var foot = UpdateFoot.From(state.Snapshot());

        Assert.Equal("2026.9.3 did not start properly", foot.Line);
        Assert.Equal("Go back to 2026.9.2", foot.GoBackCaption);
    }

    [Fact]
    public void CheckForUpdatesIsOnlyThereForACopyThatChecksAndIsNotBusy()
    {
        var off = State();
        Assert.False(UpdateFoot.From(off.Snapshot()).ShowCheck);

        var on = State();
        on.CanCheckForUpdates = true;
        Assert.True(UpdateFoot.From(on.Snapshot()).ShowCheck);

        on.UpdateFound = "2026.9.4";
        Assert.False(UpdateFoot.From(on.Snapshot()).ShowCheck);
    }
}
