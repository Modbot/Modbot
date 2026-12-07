using Avalonia.Controls;
using Avalonia.Layout;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.App;

/// <summary>
/// The Check my setup page: one button, and under it each part with passed, failed, off or not tested
/// and how to fix what failed.
/// </summary>
/// <remarks>
/// The rules are in <see cref="SetupCheck"/>. The press asks the application to run them, because
/// the same answer is also put up in the headset; this file only draws what came back, which is the
/// snapshot's <see cref="CompanionAppSnapshot.Setup"/>.
/// </remarks>
public sealed partial class MainWindow
{
    private void RenderSetup()
    {
        var running = _snapshot.SetupRunning;
        var check = Ui.Button(running ? SetupCheck.Checking : SetupCheck.Title, primary: true);
        check.HorizontalAlignment = HorizontalAlignment.Left;
        check.IsEnabled = !running;
        check.Click += (_, _) => _actions.CheckSetup();

        _body.Children.Add(Ui.Card(check, SetupCheck.Title, showTitle: false));

        if (_snapshot.Setup is not { } result)
            return;

        foreach (var row in result.Rows)
            _body.Children.Add(SetupRowCard(row));
    }

    private static Control SetupRowCard(SetupRow row)
    {
        var pill = row.Outcome switch
        {
            SetupOutcome.Passed => Ui.Pill("Passed", Ui.T.Palette.Ok, Ui.T.Palette.OkDim),
            SetupOutcome.Off => Ui.Pill("Off", Ui.T.Palette.Info, Ui.T.Palette.InfoDim),
            SetupOutcome.NotTested => Ui.Pill("Not tested", Ui.T.Palette.Info, Ui.T.Palette.InfoDim),
            _ => Ui.Pill("Failed", Ui.T.Palette.Danger, Ui.T.Palette.DangerDim),
        };

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Ui.Text(row.Detail, Ui.T.Density.TextSmall, Ui.T.TextDimBrush));

        if (row.Fix is { } fix)
            body.Children.Add(Ui.Note("How to fix: " + fix, Ui.T.Palette.Warn));

        return Ui.Card(body, row.Name, pill);
    }
}
