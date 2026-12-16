using Modbot.Overlay.Views;

namespace Modbot.Overlay.Tests.TestRemote;

/// <summary>What the test remote says when it runs the self-test: the outcome, then one entry per line.</summary>
public class SelfTestReportTests
{
    [Fact]
    public void TheReportSaysTheOutcomeAndEveryLineInPlainWords()
    {
        var report = TestRemoteState.SelfTest(new SelfTestReport(
            SelfTestOutcome.Failed,
            [
                new SelfTestRow("Panel shown", SelfTestRowOutcome.Passed),
                new SelfTestRow("Your tap", SelfTestRowOutcome.Failed, "The row did not move"),
                new SelfTestRow("Your grip", SelfTestRowOutcome.Skipped, "No squeeze in 20 seconds"),
            ]));

        Assert.Equal("failed", (string)report["outcome"]!);

        var rows = report["rows"]!.AsArray();
        Assert.Equal(3, rows.Count);
        Assert.Equal("Panel shown", (string)rows[0]!["name"]!);
        Assert.Equal("passed", (string)rows[0]!["outcome"]!);
        Assert.Null(rows[0]!["reason"]);
        Assert.Equal("failed", (string)rows[1]!["outcome"]!);
        Assert.Equal("The row did not move", (string)rows[1]!["reason"]!);
        Assert.Equal("skipped", (string)rows[2]!["outcome"]!);
    }

    [Fact]
    public void ARunThatCouldNotStartHasNoLines()
    {
        var report = TestRemoteState.SelfTest(new SelfTestReport(SelfTestOutcome.CouldNotRun, []));

        Assert.Equal("could-not-run", (string)report["outcome"]!);
        Assert.Empty(report["rows"]!.AsArray());
    }
}
