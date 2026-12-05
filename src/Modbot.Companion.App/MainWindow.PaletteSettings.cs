using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;

namespace Modbot.Companion.App;

/// <summary>A titled card, marked so the palette can find it. See <see cref="Ui.Card"/>.</summary>
internal sealed record CardMark(string Title);

/// <summary>A field's label and its control. See <see cref="Ui.Field"/>.</summary>
internal sealed record FieldMark(TextBlock Label, Control Input);

/// <summary>An uppercase label's text as it was written. See <see cref="Ui.Label"/>.</summary>
internal sealed record LabelMark(string Text);

/// <summary>
/// A sub-heading inside a card that the palette finds by name. Picking it goes to the first setting
/// under it.
/// </summary>
internal sealed record SectionMark(string Named);

/// <summary>
/// An on/off switch and what the palette calls it: a card header's (<see cref="Ui.CardSwitch"/>),
/// or one in a card whose words alone do not say what it turns on.
/// </summary>
internal sealed record SwitchMark(string Named);

/// <summary>One thing on a settings page the palette can jump to. No label means the card itself.</summary>
internal sealed record SettingEntry(Page Page, string Card, string? Label);

/// <summary>The settings in the <c>Ctrl+K</c> palette: listing them and jumping to one.</summary>
/// <remarks>
/// The list is read from the cards as they are drawn, not written out by hand, so a card or a
/// control that is renamed or moved is found under its new name with nothing to change here.
/// </remarks>
public sealed partial class MainWindow
{
    private IReadOnlyList<SettingEntry> _settingEntries = [];

    // The setting last jumped to, while its card is highlighted; null at any other time.
    private Jump? _jump;

    /// <summary>
    /// Every titled card on the Alerts, Settings, Overlay, SteamVR and VRChat log pages, and the
    /// settings on each.
    /// </summary>
    internal IReadOnlyList<SettingEntry> SettingsIndex()
    {
        var entries = new List<SettingEntry>();

        foreach (var page in new[] { Page.Alerts, Page.Settings, Page.Overlay, Page.SteamVr, Page.Log })
        {
            ReadPage(page, drawn =>
            {
                foreach (var (title, card) in CardsIn(drawn))
                {
                    entries.Add(new SettingEntry(page, title, null));
                    entries.AddRange(SettingsIn(card)
                        .Where(s => s.Label.Length > 0)
                        .Select(s => new SettingEntry(page, title, s.Label))
                        .Distinct());
                }
            });
        }

        return entries;
    }

    /// <summary>
    /// Hands over a page's controls. The open page is read where it stands; another one is drawn
    /// into a spare panel first, which is never shown.
    /// </summary>
    private void ReadPage(Page page, Action<Control> read)
    {
        // Not drawn again when it is open: that would take the kept controls out of the window.
        if (_drawnPage == page)
        {
            read(_body);
            return;
        }

        Draw(() =>
        {
            var shown = _body;
            _body = new StackPanel();
            try
            {
                if (page is Page.Settings)
                {
                    RenderSettings();

                    // Some labels, and which controls show at all, are only set by the refresh.
                    RefreshSettings();
                }
                else if (page is Page.Alerts)
                {
                    RenderAlerts();
                    RefreshAlerts();
                }
                else if (page is Page.Log)
                {
                    RenderLog();
                    RefreshLog();
                }
                else if (page is Page.Overlay)
                {
                    RenderOverlayPage();
                    RefreshOverlayPage();
                }
                else
                {
                    RenderSteamVr();
                }

                read(_body);
            }
            finally
            {
                _body = shown;
            }
        });
    }

    /// <summary>The titled cards under a control that are showing, in the order they are drawn.</summary>
    private static IEnumerable<(string Title, Border Card)> CardsIn(Control control)
    {
        if (!control.IsVisible)
            yield break;

        if (control is Border { Tag: CardMark mark } card)
        {
            yield return (mark.Title, card);
            yield break;
        }

        foreach (var child in control.GetLogicalChildren().OfType<Control>())
        {
            foreach (var found in CardsIn(child))
                yield return found;
        }
    }

    /// <summary>The settings under a control that are showing: each one's name and its control.</summary>
    private static IEnumerable<(string Label, Control Target)> SettingsIn(Control control)
    {
        if (!control.IsVisible)
            yield break;

        switch (control)
        {
            case { Tag: FieldMark field }:
                yield return (field.Label.Text ?? "", field.Input);
                break;

            // The header switches all say "On", so each goes by its card's name instead.
            case CheckBox { Tag: SwitchMark switched } header:
                yield return ($"{switched.Named} on", header);
                yield break;

            case CheckBox box:
                if ((box.Content as string ?? (box.Content as TextBlock)?.Text) is { } text)
                    yield return (text, box);
                yield break;

            case ComboBox or TextBox or Slider:
                yield break;
        }

        var children = control.GetLogicalChildren().OfType<Control>().ToList();

        // A table of tick boxes: the name is in the first column, the boxes beside it have no words.
        if (control is Grid)
        {
            foreach (var name in children.OfType<TextBlock>().Where(t => t.IsVisible && Grid.GetColumn(t) == 0))
            {
                var box = children.OfType<CheckBox>().FirstOrDefault(
                    b => b.IsVisible && b.Content is null && Grid.GetRow(b) == Grid.GetRow(name));

                if (box is not null)
                    yield return ((name.Tag as LabelMark)?.Text ?? name.Text ?? "", box);
            }
        }

        for (var index = 0; index < children.Count; index++)
        {
            // A label with its control straight under it, written without a field around them.
            if (control is StackPanel
                && children[index] is TextBlock { IsVisible: true, Tag: LabelMark mark }
                && index + 1 < children.Count
                && children[index + 1] is ComboBox or TextBox or Slider or CheckBox
                && children[index + 1].IsVisible)
            {
                yield return (mark.Text, children[index + 1]);
            }

            // A sub-heading with its settings under it.
            if (children[index] is TextBlock { IsVisible: true, Tag: SectionMark section }
                && index + 1 < children.Count
                && SettingsIn(children[index + 1]).FirstOrDefault().Target is { } first)
            {
                yield return (section.Named, first);
            }

            foreach (var found in SettingsIn(children[index]))
                yield return found;
        }
    }

    private IEnumerable<PaletteItem> SettingItems() => _settingEntries.Select(entry => new PaletteItem(
        "Settings",
        entry.Label ?? entry.Card,
        null,
        () => JumpTo(entry),
        $"{PageName(entry.Page)} › {entry.Card}"));

    /// <summary>A page that has settings, as the sidebar calls it.</summary>
    private static string PageName(Page page) => page switch
    {
        Page.Alerts => "Alerts",
        Page.Overlay => "Overlay",
        Page.SteamVr => "SteamVR",
        Page.Log => "VRChat log",
        _ => "Settings",
    };

    /// <summary>
    /// Among the settings only, moves those whose name starts with what was typed to the front, so
    /// Enter picks "Minutes" over a longer name that only has the word in it.
    /// </summary>
    private static void SettingsThatStartWithFirst(List<PaletteItem> items, string typed)
    {
        var first = items.FindIndex(item => item.Where is not null);
        if (first < 0 || typed.Length == 0)
            return;

        // The settings are last in the list, and OrderBy keeps the drawn order within each half.
        var sorted = items
            .Skip(first)
            .OrderBy(item => item.Label.StartsWith(typed, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ToList();

        items.RemoveRange(first, sorted.Count);
        items.AddRange(sorted);
    }

    /// <summary>Opens a setting's page, then shows the setting once the page has been laid out.</summary>
    private void JumpTo(SettingEntry entry)
    {
        GoTo(entry.Page);
        Dispatcher.UIThread.Post(() => ShowSetting(entry), DispatcherPriority.Background);
    }

    private void ShowSetting(SettingEntry entry)
    {
        if (_drawnPage != entry.Page || CardFor(entry) is not { } card)
            return;

        card.BringIntoView();

        // Focus scrolls to its control too. Until the first scroll is laid out, that second one
        // measures from where the page was, and goes the same distance again.
        UpdateLayout();
        Highlight(entry, card, FocusSetting(card, entry));
    }

    /// <summary>A setting's card on the page that is drawn.</summary>
    private Border? CardFor(SettingEntry entry) => CardsIn(_body).FirstOrDefault(c => c.Title == entry.Card).Card;

    /// <summary>Puts focus on a setting's control, and says which control that was.</summary>
    private static Control? FocusSetting(Border card, SettingEntry entry)
    {
        var target = entry.Label is null
            ? null
            : SettingsIn(card).FirstOrDefault(s => s.Label == entry.Label).Target;

        var own = target is null ? [] : FocusableIn(target).ToList();

        // Inside one setting, the control that holds the value comes before a step button. A card,
        // or a setting that is turned off, gives focus to the first control the card has, so the
        // keyboard is not left with nowhere to be.
        var chosen = own.FirstOrDefault(c => c is Slider or CheckBox or TextBox or ComboBox)
            ?? InChoiceRow(InFolderField(own.FirstOrDefault() ?? FocusableIn(card).FirstOrDefault(c => c != card)));

        // A card whose controls are all turned off takes focus itself, for as long as it has it.
        if (chosen is null)
        {
            card.Focusable = true;
            card.LostFocus -= StopTakingFocus;
            card.LostFocus += StopTakingFocus;
            chosen = card;
        }

        chosen.Focus(NavigationMethod.Tab);
        return chosen;
    }

    /// <summary>Takes a card out of the Tab order again once focus has left the card itself.</summary>
    private static void StopTakingFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is Border card && ReferenceEquals(e.Source, card))
            card.Focusable = false;
    }

    /// <summary>
    /// Where focus goes instead of a folder field's button, which is drawn ahead of its box: the
    /// box, which holds the value.
    /// </summary>
    private static Control? InFolderField(Control? first)
        => first is Button { Parent: Grid { Tag: FieldMark { Input: TextBox { IsEffectivelyEnabled: true } box } } }
            ? box
            : first;

    /// <summary>
    /// Where focus goes instead of a button in a row of choices: the current choice, because
    /// Enter or Space on any other one changes the setting. A row with none chosen (a hold time
    /// typed into the settings file, a panel placed by hand) takes focus itself, where those keys
    /// do nothing and Tab goes on to its first button.
    /// </summary>
    private static Control? InChoiceRow(Control? first)
    {
        if (first?.Parent is not Panel row || !row.Classes.Contains(Ui.ChoiceRowClass))
            return first;

        if (row.Children.OfType<Button>().FirstOrDefault(b => b.Classes.Contains(Ui.ChosenClass)) is { } current)
            return current;

        row.Focusable = true;
        return row;
    }

    private static IEnumerable<Control> FocusableIn(Control control)
    {
        if (!control.IsVisible)
            yield break;

        if (control.Focusable && control.IsEffectivelyEnabled)
            yield return control;

        foreach (var child in control.GetLogicalChildren().OfType<Control>())
        {
            foreach (var found in FocusableIn(child))
                yield return found;
        }
    }

    /// <summary>Gives a card an accent border for a moment. Only one card has it at a time.</summary>
    private void Highlight(SettingEntry entry, Border card, Control? focused)
    {
        EndJump();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        timer.Tick += (_, _) => EndJump();

        _jump = new Jump(entry, timer, card) { Focused = focused };
        card.BorderBrush = Ui.T.AccentBrush;
        timer.Start();
    }

    private void EndJump()
    {
        if (_jump is not { } jump)
            return;

        jump.Timer.Stop();
        jump.Card.BorderBrush = jump.OwnBorder;
        _jump = null;
    }

    /// <summary>
    /// Called before the page is built again, which can happen while a highlight is running.
    /// What this returns, run once the page is built, moves that highlight to the new card. It
    /// ends when it would have.
    /// </summary>
    private Action? KeepJump()
    {
        if (_jump is not { } jump)
            return null;

        // Asked before the build: that takes the old control out of the window, and focus with it.
        jump.FocusLost |= jump.Focused is not null && ReferenceEquals(FocusManager?.GetFocusedElement(), jump.Focused);

        return () => MoveJump(jump);
    }

    private void MoveJump(Jump jump)
    {
        if (_drawnPage != jump.Entry.Page || CardFor(jump.Entry) is not { } card)
        {
            jump.FocusLost = false;
            return;
        }

        jump.Card.BorderBrush = jump.OwnBorder;
        jump.Card = card;
        jump.OwnBorder = card.BorderBrush;
        card.BorderBrush = Ui.T.AccentBrush;

        // After the layout: a control with no size yet cannot be scrolled to.
        if (jump.FocusLost)
            Dispatcher.UIThread.Post(() => FocusAgain(jump), DispatcherPriority.Background);
    }

    private void FocusAgain(Jump jump)
    {
        if (!jump.FocusLost || !ReferenceEquals(_jump, jump))
            return;

        jump.FocusLost = false;

        // Focus that has gone somewhere else meanwhile stays there.
        if (FocusManager?.GetFocusedElement() is null)
            jump.Focused = FocusSetting(jump.Card, jump.Entry);
    }

    /// <summary>A jump whose card is still highlighted.</summary>
    private sealed class Jump(SettingEntry entry, DispatcherTimer timer, Border card)
    {
        public SettingEntry Entry { get; } = entry;

        public DispatcherTimer Timer { get; } = timer;

        public Border Card { get; set; } = card;

        /// <summary>The border the card had before the highlight.</summary>
        public IBrush? OwnBorder { get; set; } = card.BorderBrush;

        /// <summary>The control the jump gave focus to.</summary>
        public Control? Focused { get; set; }

        /// <summary>Building the page took focus off that control, and it has not had it back.</summary>
        public bool FocusLost { get; set; }
    }
}
