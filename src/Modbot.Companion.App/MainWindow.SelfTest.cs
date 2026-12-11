using Avalonia.Controls;
using Avalonia.Media;
using Modbot.Overlay;

namespace Modbot.Companion.App;

/// <summary>
/// <strong>Test the panel</strong>: the button on the Overlay page's Headset card and on the Debug
/// page, and the lines the self-test answers with, one per line, under it.
/// </summary>
/// <remarks>
/// The lines are a kept panel, put in where they stand as each one is done, so the page being built
/// again in the middle of a run loses nothing.
/// </remarks>
public sealed partial class MainWindow
{
    internal const string SelfTestButtonLabel = "Test the panel";

    internal const string SelfTestResultName = "Test result";

    private readonly StackPanel _selfTestLines = new() { Spacing = 4, IsVisible = false };

    // The button the last build of the open page made; there is one page open at a time.
    private Button? _selfTestButton;

    private bool _selfTestRunning;

    /// <summary>The button: pressed only while SteamVR is attached and no run is going.</summary>
    private Button SelfTestButton()
    {
        var button = Ui.Button(SelfTestButtonLabel);
        button.Click += (_, _) => _ = RunSelfTestAsync();
        _selfTestButton = button;
        FillSelfTestButton();
        return button;
    }

    /// <summary>The lines under the button, kept from the last build of the page.</summary>
    private Control SelfTestLines()
    {
        DetachFromParent(_selfTestLines);
        return _selfTestLines;
    }

    /// <summary>The button follows SteamVR: it cannot be pressed while the panel is not attached, as with the rest of the card.</summary>
    private void FillSelfTestButton()
    {
        if (_selfTestButton is not null)
            _selfTestButton.IsEnabled = _snapshot.OverlayOrNone.Attached && !_selfTestRunning;
    }

    private async Task RunSelfTestAsync()
    {
        if (_selfTestRunning)
            return;

        _selfTestRunning = true;
        FillSelfTestButton();
        ShowSelfTest([], null, null, null);

        try
        {
            var report = await _actions.RunSelfTest(progress => ShowSelfTest(progress.Rows, progress.Asking, null, null));
            ShowSelfTest(report.Rows, null, report.Outcome, null);
        }
        catch (Exception problem)
        {
            ShowSelfTest([], null, SelfTestOutcome.CouldNotRun, problem.Message);
        }
        finally
        {
            _selfTestRunning = false;
            FillSelfTestButton();
        }
    }

    /// <summary>
    /// Puts the lines done so far in, then what the person is asked to do right now, then the whole
    /// run's outcome once there is one.
    /// </summary>
    private void ShowSelfTest(IReadOnlyList<SelfTestRow> rows, string? asking, SelfTestOutcome? outcome, string? reason)
    {
        _selfTestLines.Children.Clear();

        foreach (var row in rows)
            _selfTestLines.Children.Add(SelfTestLine(row.Name, SelfTestWords(row.Outcome), row.Reason, row.Outcome is SelfTestRowOutcome.Failed));

        if (asking is not null)
            _selfTestLines.Children.Add(Ui.Text(asking, Ui.T.Density.TextSmall, Ui.T.TextBrush, FontWeight.SemiBold));

        if (outcome is { } done)
            _selfTestLines.Children.Add(SelfTestLine(SelfTestResultName, SelfTestWords(done), reason, done is SelfTestOutcome.Failed));

        _selfTestLines.IsVisible = _selfTestLines.Children.Count > 0;
    }

    /// <summary>One line: what was tried, how it went, and why when it did not pass.</summary>
    private static Control SelfTestLine(string name, string outcome, string? reason, bool bad)
    {
        var caption = Ui.Text(name, Ui.T.Density.TextSmall, Ui.T.TextBrush);
        var how = Ui.Text(outcome, Ui.T.Density.TextSmall, bad ? Ui.T.DangerBrush : Ui.T.TextBrush, FontWeight.SemiBold);
        var why = Ui.Text(reason ?? "", Ui.T.Density.TextSmall, Ui.T.TextDimBrush);

        Grid.SetColumn(how, 1);
        Grid.SetColumn(why, 2);

        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("170,90,*"),
            ColumnSpacing = 8,
            Children = { caption, how, why },
        };
    }

    internal static string SelfTestWords(SelfTestRowOutcome outcome) => outcome switch
    {
        SelfTestRowOutcome.Passed => "Passed",
        SelfTestRowOutcome.Failed => "Failed",
        _ => "Skipped",
    };

    internal static string SelfTestWords(SelfTestOutcome outcome) => outcome switch
    {
        SelfTestOutcome.Passed => "Passed",
        SelfTestOutcome.Failed => "Failed",
        _ => "Could not run",
    };
}
