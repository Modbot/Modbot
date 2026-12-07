using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Modbot.Shared.Standing;
using StandingReport = Modbot.Shared.Standing.Standing;

namespace Modbot.Companion.App;

/// <summary>
/// The Settings page's Where you stand section: a tick or a cross for each condition of each
/// automatic role the owner is held to, with a button on a cross for the press that fixes it.
/// </summary>
/// <remarks>
/// <para>What it shows is what the standing watcher last read from each paired server, the same
/// ticks and crosses the website shows. It is built once and filled in by
/// <see cref="RefreshStanding"/> on every tick, like the Clips card, so a button under the pointer
/// is not rebuilt out from under it. A server with no rule that applies adds nothing, and with no
/// rule anywhere the heading and the card are hidden.</para>
/// <para>The buttons are the press the server named, as <see cref="FixKeys"/>: Clips opens the Clips
/// card, Test clip records and plays back a test clip. A cross with no press only says what failed.</para>
/// </remarks>
public sealed partial class MainWindow
{
    private const string StandingTitle = "Where you stand";

    private readonly StackPanel _standingRows = new() { Spacing = 12 };

    private TextBlock? _standingHeading;
    private Border? _standingCard;

    // What the rows were last built from, so an unchanged standing leaves them alone.
    private string _standingDrawn = "";

    private Control StandingCard()
    {
        DetachFromParent(_standingRows);
        return _standingRows;
    }

    /// <summary>The section's heading and card, in their place on the Settings page.</summary>
    private void AddStandingSection()
    {
        _standingHeading = SectionHeading(StandingTitle);
        _standingCard = Ui.Card(StandingCard(), StandingTitle, showTitle: false);
        _body.Children.Add(_standingHeading);
        _body.Children.Add(_standingCard);
    }

    /// <summary>Puts what each server last said into the section, and hides it when there is nothing to show.</summary>
    private void RefreshStanding()
    {
        var shown = new List<(string Group, StandingReport Standing)>();
        foreach (var server in _snapshot.Servers)
        {
            if (_actions.StandingFor(server.ServerId) is { Rules.Count: > 0 } standing)
                shown.Add((server.GroupName, standing));
        }

        var any = shown.Count > 0;
        if (_standingHeading is not null)
            _standingHeading.IsVisible = any;
        if (_standingCard is not null)
            _standingCard.IsVisible = any;

        var drawn = string.Join('\n', shown.Select(s =>
            $"{s.Group}|{string.Join(';', s.Standing.Rules.Select(r => $"{r.Name}:{string.Join(',', r.Conditions.Select(c => $"{c.Label}/{c.Met}/{c.Reason}/{c.Fix}/{c.FixKey}"))}"))}"));
        if (drawn == _standingDrawn)
            return;

        _standingDrawn = drawn;
        _standingRows.Children.Clear();

        foreach (var (group, standing) in shown)
        {
            foreach (var rule in standing.Rules)
            {
                var name = shown.Count > 1 ? $"{group}: {rule.Name}" : rule.Name;
                var rows = new StackPanel { Spacing = 6 };
                rows.Children.Add(Ui.Text(name, Ui.T.Density.TextSmall, Ui.T.TextBrush, FontWeight.SemiBold));

                foreach (var condition in rule.Conditions)
                    rows.Children.Add(StandingRow(condition));

                _standingRows.Children.Add(rows);
            }
        }
    }

    /// <summary>One condition: tick or cross, its name, and on a cross what failed and the press that fixes it.</summary>
    private Control StandingRow(StandingCondition condition)
    {
        var mark = Ui.Text(
            condition.Met ? "✓" : "✕",
            Ui.T.Density.TextSmall,
            condition.Met ? Ui.T.OkBrush : Ui.T.DangerBrush,
            FontWeight.Bold,
            wrap: false);
        mark.Width = 16;

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Ui.Text(condition.Label, Ui.T.Density.TextSmall, Ui.T.TextBrush));
        if (!condition.Met && !string.IsNullOrEmpty(condition.Reason))
            text.Children.Add(Ui.Faint(condition.Reason));

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        row.Children.Add(mark);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);

        if (!condition.Met && FixButton(condition) is { } fix)
        {
            Grid.SetColumn(fix, 2);
            fix.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(fix);
        }

        return row;
    }

    /// <summary>The button for a cross's press, or null when the server named none this window knows.</summary>
    private Button? FixButton(StandingCondition condition)
    {
        switch (condition.FixKey)
        {
            case FixKeys.Clips:
                var open = Ui.Button("Open Clips");
                open.Click += (_, _) => JumpTo(new SettingEntry(Page.Settings, "Clips", null));
                return open;
            case FixKeys.TestClip:
                var test = Ui.Button("Test clip");
                test.Click += (_, _) => _actions.TestClip();
                return test;
            default:
                return null;
        }
    }
}
