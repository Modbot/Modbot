using Avalonia.Controls;
using Avalonia.Layout;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.App;

/// <summary>
/// The Check my setup page: one button, and under it each part with pass or fail and how to fix it.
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
        var check = Ui.Button(SetupCheck.Title, primary: true);
        check.HorizontalAlignment = HorizontalAlignment.Left;
        check.Click += (_, _) => _actions.CheckSetup();

        _body.Children.Add(Ui.Card(check, SetupCheck.Title, showTitle: false));

        if (_snapshot.Setup is not { } result)
            return;

        foreach (var row in result.Rows)
            _body.Children.Add(SetupRowCard(row));
    }

    private static Control SetupRowCard(SetupRow row)
    {
        var pill = row.Passed
            ? Ui.Pill("Passed", Ui.T.Palette.Ok, Ui.T.Palette.OkDim)
            : Ui.Pill("Failed", Ui.T.Palette.Danger, Ui.T.Palette.DangerDim);

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Ui.Text(row.Detail, Ui.T.Density.TextSmall, Ui.T.TextDimBrush));

        if (row.Fix is { } fix)
            body.Children.Add(Ui.Note("How to fix: " + fix, Ui.T.Palette.Warn));

        return Ui.Card(body, row.Name, pill);
    }
}
