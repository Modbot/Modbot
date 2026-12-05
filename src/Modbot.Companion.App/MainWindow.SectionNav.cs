using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Modbot.Companion.App;

/// <summary>
/// The open page's sections, listed under its sidebar row. Pressing one scrolls the page to it.
/// </summary>
/// <remarks>
/// Read from the page as it is drawn, like the palette's settings, so a section the page is not
/// showing is not listed. Only Alerts, Overlay and Settings have a list.
/// </remarks>
public sealed partial class MainWindow
{
    /// <summary>One section of the open page.</summary>
    /// <param name="Name">What its sidebar row says.</param>
    /// <param name="Top">Where the section starts: what is scrolled to the top.</param>
    /// <param name="Card">The title of its first card, which is the one highlighted.</param>
    private sealed record PageSection(string Name, Control Top, string Card);

    private readonly List<(string Name, Button Row)> _sectionRows = [];

    private Page? _sectionRowsPage;

    private IEnumerable<PageSection> PageSections() => _drawnPage switch
    {
        Page.Alerts or Page.Overlay => CardsIn(_body).Select(c => new PageSection(c.Title, c.Card, c.Title)),
        Page.Settings => HeadedSections(),
        _ => [],
    };

    /// <summary>The Settings page's sections: each heading with a card showing under it.</summary>
    private IEnumerable<PageSection> HeadedSections()
    {
        TextBlock? heading = null;

        foreach (var child in _body.Children)
        {
            if (child is TextBlock { IsVisible: true, Tag: LabelMark } text)
            {
                heading = text;
            }
            else if (heading is { Tag: LabelMark mark } && CardsIn(child).Select(c => c.Title).FirstOrDefault() is { } card)
            {
                yield return new PageSection(mark.Text, heading, card);
                heading = null;
            }
        }
    }

    /// <summary>
    /// Puts the open page's sections under its sidebar row. Run after every draw of the page; rows
    /// that would come out the same are left alone, with the hover and the focus on them.
    /// </summary>
    private void RenderSectionNav()
    {
        var names = PageSections().Select(s => s.Name).ToList();
        if (_sectionRowsPage == _drawnPage && names.SequenceEqual(_sectionRows.Select(r => r.Name)))
            return;

        foreach (var (_, row) in _sectionRows)
            _nav.Children.Remove(row);

        _sectionRows.Clear();
        _sectionRowsPage = _drawnPage;

        // Credits has no sidebar row to list under.
        if (_drawnPage is not { } page || !_navRows.TryGetValue(page, out var under))
            return;

        var at = _nav.Children.IndexOf(under.Button);
        foreach (var name in names)
        {
            var row = BuildSectionRow(name);
            _nav.Children.Insert(++at, row);
            _sectionRows.Add((name, row));
        }
    }

    /// <summary>A section's row: a page's row, indented and not as heavy.</summary>
    private Button BuildSectionRow(string name)
    {
        var button = new Button
        {
            Content = Ui.Text(name, Ui.T.Density.TextSmall, Ui.T.TextDimBrush, wrap: false),
            Height = Ui.T.Density.ControlHeight,
            Padding = new Thickness(20, 0, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(Ui.T.Density.Radius),
        };

        button.Click += (_, _) => ShowSection(name);
        return button;
    }

    /// <summary>
    /// Scrolls the open page so a section starts at the top of the view, or as near as the page's
    /// end allows, and highlights its first card the way a jump from the palette does. Focus stays
    /// on the sidebar row.
    /// </summary>
    private void ShowSection(string name)
    {
        // As on a page's own row.
        CancelTalkCapture();
        CancelDictateShortcutCapture();

        // Laid out first: a control with no size yet cannot be scrolled to.
        UpdateLayout();

        if (_drawnPage is not { } page || PageSections().FirstOrDefault(s => s.Name == name) is not { } section)
            return;

        var entry = new SettingEntry(page, section.Card, null);
        if (CardFor(entry) is not { } card)
            return;

        // Asked for as tall as the view, it ends up at the top rather than just inside the foot.
        var view = section.Top.FindAncestorOfType<ScrollViewer>()?.Viewport.Height ?? 0;
        section.Top.BringIntoView(new Rect(0, 0, section.Top.Bounds.Width, view));

        Highlight(entry, card, focused: null);
    }
}
