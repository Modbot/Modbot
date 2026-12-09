using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Modbot.Companion.Clips;
using Modbot.Companion.Overlay;
using Modbot.Companion.Talk;
using Modbot.Overlay.Interaction;
using Modbot.Core.Users;
using Modbot.Shared.HeadsUps;
using Modbot.Shared.Names;

namespace Modbot.Overlay.Views;

/// <summary>
/// Builds the Avalonia visual tree for one <see cref="OverlayScreen"/>.
/// </summary>
/// <remarks>
/// <para><strong>Glanceable, and readable from inside a headset.</strong> Reading is fine in VR;
/// scrolling and typing are hostile. So this is a short card and a short list, at the VR density
/// values — large targets, body text above the mush floor, two-pixel borders because one-pixel
/// ones vanish, and colours pulled back from pure black and white because panels bloom at the
/// extremes.</para>
/// <para><strong>Nothing here can act.</strong> There are no buttons that ban, kick or warn: a
/// moderator acting on what they see goes through the normal authenticated API as themselves,
/// because the client's device token is ingest-scoped and could not carry a moderation action
/// even if something here tried.</para>
/// <para><strong>Freshness is shown, never implied.</strong> Every panel that came from a server
/// carries the age of what it is showing. "Flagged — as of 20m ago" is something a
/// moderator can act on; a stale panel pretending to be current is not.</para>
/// <para><strong>Display names are hostile input.</strong> They are arbitrary user-controlled
/// text, so they are placed as text — never parsed, never interpreted as markup — and given a
/// fixed line count so a name built out of newlines cannot push the rest of the card off the
/// panel.</para>
/// </remarks>
public sealed partial class OverlayView
{
    private readonly OverlayLook _look;

    /// <summary>The picture for an address, from the companion's own cache; null when the host gave none.</summary>
    private readonly Func<string?, IImage?>? _picture;

    /// <summary>Each person's picture address on the screen being drawn, by their id.</summary>
    private IReadOnlyDictionary<string, string> _pictureOf = new Dictionary<string, string>();

    /// <summary>
    /// How far the list is scrolled in pixels, when the screen being drawn is the headset's, whose lists move by
    /// pixels (<see cref="OverlayScreen.ScrollOffset"/>); null for the desktop window's whole-row scrolling.
    /// </summary>
    private double? _scrollOffset;

    /// <summary>Whether the frame's title strip carries the Dictate button, so the screen under it does not draw a second one.</summary>
    private bool _stripHoldsDictate;

    /// <summary>
    /// The opacity of the wrist card's ground. It is thinned only when the card is the panel itself; a
    /// card inside the frame stays solid on the frame's ground.
    /// </summary>
    private byte _wristAlpha = 255;

    private OverlayView(OverlayLook look, Func<string?, IImage?>? picture)
    {
        _look = look;
        _picture = picture;
    }

    /// <summary>Whether the list is drawn whole and moved by pixels, with the whole of the list scrolling and a bar beside it.</summary>
    private bool Scrolled => _scrollOffset is not null;

    /// <summary>
    /// A list's rows in a window of the room left, scrolled to where the screen says, under what stays
    /// above it (the heading, which does not scroll).
    /// </summary>
    private Control Scrolling(StackPanel heading, StackPanel rows, OverlayPage list)
    {
        var window = new ScrollingList(rows, V.Heading, _scrollOffset ?? 0, BackToTop(list));

        return heading.Children.Count == 0
            ? window
            : new FillStack { Spacing = CardGap, Children = { heading, window } };
    }

    /// <summary>
    /// The small pill with an up arrow that takes a list scrolled down back to its top. Just the arrow: no
    /// words. A press on it is its own target, so it is not a press on the row under it.
    /// </summary>
    private Control BackToTop(OverlayPage list)
    {
        var arrow = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 0,8 L 9,0 L 18,8"),
            Stroke = V.Text,
            StrokeThickness = 3,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Width = 18,
            Height = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var pill = new Border
        {
            Tag = new OverlayTarget.BackToTop(list),
            CornerRadius = new CornerRadius(14),
            Width = 52,
            Height = 28,
            VerticalAlignment = VerticalAlignment.Center,
            Child = arrow,
        };

        Raise(pill, V.Button, false);
        return pill;
    }

    /// <summary>
    /// The line the desktop window puts at the top of a list it has scrolled by whole rows, counting the rows
    /// scrolled past, with the arrow back to the top beside it. Every such line is made here, so none is
    /// without the arrow.
    /// </summary>
    private Control MoreAbove(int skip, OverlayPage list, IBrush brush)
    {
        var words = Text(skip == 1 ? "1 more above" : skip + " more above", T.Density.TextSmall, brush);
        words.VerticalAlignment = VerticalAlignment.Center;

        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Children = { words, BackToTop(list) },
        };
    }

    /// <summary>The tokens this screen is drawn in: Modbot's colours, unless another look was asked for.</summary>
    private DesignTokens T => _look.Tokens;

    /// <summary>The colours and shapes the tokens have no word for.</summary>
    private VRChatLook V => _look.VRChat;

    /// <summary>How big the group's icon is drawn, in panel pixels.</summary>
    private const double IconSize = 28;

    /// <param name="icon">
    /// The group's picture for an address, or null when there is none yet. The companion's own
    /// cache — the same one the window's server cards draw from — so nothing here fetches anything
    /// and a picture that has not arrived leaves the name standing on its own.
    /// </param>
    public static Control Build(OverlayScreen screen, Func<string?, IImage?>? icon = null)
        => Build(screen, icon, OverlayLook.Headset);

    /// <param name="look">The colours to draw it in. The layout is the same in every look.</param>
    public static Control Build(OverlayScreen screen, Func<string?, IImage?>? icon, OverlayLook look)
    {
        ArgumentNullException.ThrowIfNull(look);
        return new OverlayView(look, icon).Draw(screen, icon);
    }

    /// <summary>How far the list in a laid-out tree from <see cref="Build(OverlayScreen, Func{string?, IImage?}?, OverlayLook)"/> can be scrolled, in layout pixels; 0 when it has none.</summary>
    public static double MaxScroll(Control tree)
    {
        ArgumentNullException.ThrowIfNull(tree);

        return ScrollingList.In(tree)?.MaxOffset ?? 0;
    }

    /// <summary>Scrolls the list in a tree from <see cref="Build(OverlayScreen, Func{string?, IImage?}?, OverlayLook)"/> to <paramref name="offset"/>, held inside its ends.</summary>
    /// <returns>Where the list now is, in layout pixels.</returns>
    public static double SetScroll(Control tree, double offset)
    {
        ArgumentNullException.ThrowIfNull(tree);

        if (ScrollingList.In(tree) is not { } list)
            return 0;

        list.Offset = Math.Clamp(offset, 0, list.MaxOffset);
        return list.Offset;
    }

    /// <summary>
    /// How far one row of a list is from the next, in layout pixels: a row and the gap under it. The Instance
    /// list's row, the one a wheel notch is counted in; the Audit Log's cards are taller.
    /// </summary>
    public const double RowPitch = RosterCardHeight + RosterCardGap;

    private Control Draw(OverlayScreen screen, Func<string?, IImage?>? icon)
    {
        ArgumentNullException.ThrowIfNull(screen);

        _scrollOffset = screen.ScrollOffset;

        // The pictures the screen's own data carries, by person, for the rows.
        _pictureOf = PicturesOn(screen);

        // With no server to speak for, and nothing of this PC's own log to list, the panel says
        // nothing: a card reading "not in a group instance" is a card in the moderator's face for
        // most of their VRChat time. The debug page can still ask for it, to see where the panel
        // sits. (With a server paired, a public or private instance, or an instance of a group no
        // paired server manages, is not idle: it lists the people from the log and says it is not
        // synced.)
        //
        // Save a clip still shows there. The recorder runs wherever VRChat
        // does, so a moment worth keeping can happen in a public instance as easily as a group
        // one, and a control the moderator cannot reach there is a control they do not have. It is
        // only ever drawn because they switched Clips on themselves.
        //
        // The Talk buttons are the same: swapping the microphone is something to do in any instance.
        // So is Dictate, which is on the panel wherever AI Chat is.

        // The instance tabs are the one thing that brings the frame up with nothing to list: with the
        // shown client between worlds, they are the only way to where another client is.
        if (screen.OffersInstancesWhileIdle)
        {
            var offered = new StackPanel { Spacing = 14, Children = { Backed(InstanceTabs(screen, V), fill: true) } };

            if (screen.Clips.IsVisible || screen.Talk.IsVisible)
                offered.Children.Add(ClipsAndTalk(screen.Clips, screen.Talk));

            return Framed(offered, screen.Cursor);
        }

        if (screen.IsIdle && !screen.ShowIdleCard)
        {
            var ownDictate = screen.Dictate is not null && !_stripHoldsDictate;

            if (!screen.Clips.IsVisible && !screen.Talk.IsVisible && !ownDictate)
                return new Border { Background = Brushes.Transparent };

            var idle = new StackPanel { Spacing = 14 };

            if (ownDictate && screen.Dictate is { } idleDictate)
            {
                var dictate = DictateButton(idleDictate);
                dictate.HorizontalAlignment = HorizontalAlignment.Left;
                idle.Children.Add(dictate);
            }

            if (screen.Clips.IsVisible || screen.Talk.IsVisible)
                idle.Children.Add(ClipsAndTalk(screen.Clips, screen.Talk));

            return new Border
            {
                Background = Brushes.Transparent,
                Padding = new Thickness(20),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = idle,
            };
        }

        // Worn on a wrist the panel is a sixth of the width it is in front of the head, so it gets
        // its own screen rather than a shrunken copy of the roster: four lines, drawn large.
        if (screen.Page is OverlayPage.Wrist)
            return Framed(WristCard(screen, icon), screen.Cursor);

        // The headset's list takes the room the cards above it leave, so it has a window to scroll in.
        Panel stack = Scrolled
            ? new FillStack { Spacing = 14 }
            : new StackPanel { Spacing = 14 };

        // Whose community this is: the title strip above carries the group's name and icon, so inside a
        // group's instance this says nothing at all, and anywhere else it is the large heading alone: the
        // strip carries the small "not synced" tag instead of a second copy of the heading. Dictate is in
        // the strip too (the shared frame, OverlayView.Frame.cs).
        if (screen.GroupLabel is null)
            stack.Children.Add(Heading(screen));

        if (screen.Health is { Length: > 0 } health)
            stack.Children.Add(HealthBanner(health));

        if (screen.Alert is { } alert)
            stack.Children.Add(AlertCard(alert, screen.GroupLabel));

        // Which VRChat client's instance this is, over the tabs for what to see about it. Only
        // there while there is more than one to choose between.
        if (screen.Instances is { Count: > 0 })
            stack.Children.Add(Backed(InstanceTabs(screen, V), fill: true));

        stack.Children.Add(Backed(VRChatTabs(screen, V), fill: true));

        // Under the tabs, above whichever screen is showing, so it is one press away from all
        // three rather than behind a page (clips design spec §11). Next to it, as small icons on
        // the same row: where the microphone is, and the two Discord switches.
        if (screen.Clips.IsVisible || screen.Talk.IsVisible)
            stack.Children.Add(ClipsAndTalk(screen.Clips, screen.Talk));

        // Find a person by name, on the screens that show people.
        if (screen.Find is { } find && screen.Page is OverlayPage.Instance or OverlayPage.Events or OverlayPage.Person)
            stack.Children.Add(FindStrip(screen, find));

        // The list's own filters, between the tabs and the list, and the open one's choices under
        // them. Each list keeps its own. Not over an empty list, where they would have nothing to
        // filter, unless something is picked and has to be seen to be cleared.
        if (screen.ShownFilters is { } filters && (HasRows(screen) || filters.AnyPicked || filters.IsExpanded))
        {
            var row = FilterRow(screen, screen.Page, filters);

            // The row and the open filter's choices stand on one backing, so they read as one block
            // over the list and the cursor stays on the panel in the space between them.
            if (filters.Open is { } open)
                stack.Children.Add(Backed(new StackPanel { Spacing = 8, Children = { row, Choices(screen.Page, open, filters) } }, fill: true, shown: true));
            else
                stack.Children.Add(Backed(row));
        }

        // A heads-up being written takes the place of a filter's choices, over the roster it was
        // opened from; the ones standing here sit above the roster, where the eye lands first.
        if (screen.Page is OverlayPage.Instance)
        {
            if (screen.Draft is { } draft)
                stack.Children.Add(DraftStrip(draft, screen.NoKeyboard));

            if (screen.HeadsUpsOrNone.Count > 0)
                stack.Children.Add(HeadsUpList(screen.HeadsUpsOrNone, screen.CanPlaceHeadsUps));
        }

        // One screen at a time. A panel that stacked all three would need scrolling to reach the
        // bottom of, and scrolling in a headset is the thing to design out.
        stack.Children.Add(screen.Page switch
        {
            OverlayPage.Events => EventsPanel(screen),
            OverlayPage.Rules => RulesPanel(screen),
            OverlayPage.Rule when screen.OpenRule is { } rule => RulePanel(screen, rule),
            OverlayPage.Standing => StandingPanel(screen),
            OverlayPage.Person when screen.Person is { } person => PersonPanel(screen, person),
            _ => RosterPanel(screen),
        });

        return Framed(stack, screen.Cursor);
    }

    /// <summary>
    /// The open person card. Where the panel scrolls by pixels, a card taller than the room left moves as the
    /// lists do. It has no arrow back to the top, as the desktop window's card has none.
    /// </summary>
    private Control PersonPanel(OverlayScreen screen, UserSummary person)
    {
        var card = PersonCard(person, WasHereBefore(screen, person.SubjectId), screen);

        return Scrolled
            ? new Border
            {
                Tag = new OverlayTarget.PersonCard(),
                Background = Brushes.Transparent,
                Child = new ScrollingList(card, V.Heading, _scrollOffset ?? 0),
            }
            : card;
    }

    /// <summary>
    /// The group's rules by number and title, one row for each; a tap opens that rule's text. Where the panel
    /// scrolls by pixels the whole of the list is drawn in a window that moves it.
    /// </summary>
    private Control RulesPanel(OverlayScreen screen)
    {
        var rows = new StackPanel { Spacing = CardGap };
        Control body = rows;

        if (screen.RulesProblem is { Length: > 0 } problem)
        {
            var why = Text(problem, T.Density.TextSmall, T.DangerBrush);
            why.TextWrapping = TextWrapping.Wrap;
            why.MaxLines = 3;
            rows.Children.Add(why);
        }

        var rules = screen.RulesOrNone;

        if (rules.Count == 0)
        {
            rows.Children.Add(InfoCard("Nothing yet."));
        }
        else if (Scrolled)
        {
            var list = new StackPanel { Spacing = CardGap };

            foreach (var rule in rules)
                list.Children.Add(RuleRow(rule));

            body = Scrolling(rows, list, OverlayPage.Rules);
        }
        else
        {
            foreach (var rule in rules)
                rows.Children.Add(RuleRow(rule));
        }

        return new Border { Tag = new OverlayTarget.Rules(), Background = Brushes.Transparent, Child = body };
    }

    /// <summary>One rule in the list: its number and title on one line, cut with an ellipsis when the title is long.</summary>
    private Control RuleRow(RuleItem rule)
    {
        var v = V!;
        var words = Text(rule.Number + "  " + rule.Title, T.Density.TextBase, v.Text, FontWeight.Bold);
        words.VerticalAlignment = VerticalAlignment.Center;

        return new Border
        {
            Tag = new OverlayTarget.Rule(rule.Id.ToString()),
            Height = CardHeight,
            Padding = new Thickness(14, 0),
            CornerRadius = new CornerRadius(VRChatLook.CardRadius),
            Background = T.Surface3Brush,
            BorderBrush = v.RaisedEdge,
            BorderThickness = new Thickness(VRChatLook.EdgeWidth),
            BoxShadow = v.CardShadow,
            Child = words,
        };
    }

    /// <summary>
    /// The open rule: its number and title, the whole of its text, and Back and Put in chat under it. A rule
    /// longer than the room left scrolls where the panel scrolls by pixels, as a person card does; it is never cut.
    /// </summary>
    private Control RulePanel(OverlayScreen screen, RuleItem rule)
    {
        var lines = new StackPanel { Spacing = 10 };

        var title = Text(rule.Number + "  " + rule.Title, T.Density.TextBase * 1.4, T.TextBrush, FontWeight.SemiBold);
        title.TextWrapping = TextWrapping.Wrap;
        title.MaxLines = 0;
        title.TextTrimming = TextTrimming.None;
        lines.Children.Add(title);

        var text = Text(rule.Text, T.Density.TextBase, T.TextBrush);
        text.TextWrapping = TextWrapping.Wrap;
        text.MaxLines = 0;
        text.TextTrimming = TextTrimming.None;
        lines.Children.Add(text);

        lines.Children.Add(new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 10,
            LineSpacing = 10,
            Margin = new Thickness(0, 8, 0, 0),
            Children =
            {
                Press("Back", new OverlayTarget.BackFromRule()),
                Press("Put in chat", new OverlayTarget.PutRuleInChat()),
            },
        });

        var card = new Border
        {
            Background = T.SurfaceBrush,
            BorderBrush = T.AccentForegroundBrush,
            BorderThickness = new Thickness(6, T.Density.Hairline, T.Density.Hairline, T.Density.Hairline),
            CornerRadius = T.CornerRadius,
            Padding = new Thickness(18, 14),
            Child = lines,
        };

        return new Border
        {
            Tag = new OverlayTarget.RuleCard(),
            Background = Brushes.Transparent,
            Child = Scrolled ? new ScrollingList(card, V.Heading, _scrollOffset ?? 0) : card,
        };
    }

    /// <summary>
    /// The panel's own frame: the cards on nothing, with the cursor over them.
    /// </summary>
    /// <remarks>
    /// Nothing behind the cards. The texture is square and the cards fill its top, so an opaque
    /// ground would hang a dark slab over half the moderator's view; each card paints its own
    /// surface, and the rest of the panel lets the world through. The cursor sits over everything,
    /// drawn into the same frame: SteamVR draws lasers only for dashboard overlays and OpenXR
    /// draws none, so the panel shows its own.
    /// </remarks>
    private Control Framed(Control content, PanelCursor? cursor)
    {
        var panel = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(16, 14),
            Child = content,
        };

        // The panel is as wide as it is given, whatever is on it: which tab is showing, what is
        // filtered, how long a name is.
        Control root = new FillWidth { Child = panel };

        return cursor is { } where
            ? new Panel { Children = { root, new CursorLayer(where) } }
            : root;
    }

    /// <summary>
    /// A frame that is exactly as wide as the room it is given and as tall as what is in it. What it
    /// holds is laid out in that width and cut to it, and never makes the panel wider.
    /// </summary>
    /// <remarks>
    /// A panel's width used to follow its widest line, so the Instance list and the Audit Log, whose
    /// rows were made of different parts, came out different widths. Rows now fit the width they are
    /// given by cutting their words; this is what makes sure that nothing else can change it.
    /// </remarks>
    private sealed class FillWidth : Decorator
    {
        public FillWidth() => ClipToBounds = true;

        protected override Size MeasureOverride(Size availableSize)
        {
            if (Child is null)
                return default;

            Child.Measure(availableSize);

            var width = double.IsInfinity(availableSize.Width) ? Child.DesiredSize.Width : availableSize.Width;
            return new Size(width, Child.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            Child?.Arrange(new Rect(finalSize));
            return finalSize;
        }
    }

    /// <summary>
    /// What a panel worn on the wrist says: whose community, how many are here, and the one thing
    /// worth looking down for.
    /// </summary>
    /// <remarks>
    /// <para><strong>Why not the roster.</strong> The wrist panel is 0.16 m across where the head
    /// panel is 0.45 m, on the same texture — everything on it is a third the size it was. A list
    /// of twenty names at that size is a grey smear, and a moderator is not going to read a list
    /// off their arm anyway. What a watch is for is the glance: is anything wrong, and how busy is
    /// it. So this is the pop-up's shape rather than the roster's — one thing said large — with
    /// the group and the head count above it so the glance answers both questions at once.</para>
    /// <para>The alert is tappable and clears, exactly as it does on the big panel; there is
    /// nothing else to press, because there is nothing else a wrist is the right place to do.
    /// Pointing at it with the other hand works like pointing at any other placement.</para>
    /// </remarks>
    private Control WristCard(OverlayScreen screen, Func<string?, IImage?>? icon)
    {
        var lines = new StackPanel { Spacing = 10 };
        lines.Children.Add(GroupLine(screen, icon, T.Density.TextBase * 1.6, IconSize * 1.6));

        if (screen.NotSynced)
            lines.Children.Add(NotSyncedNote(T.Density.TextBase * 1.2));

        var here = screen.HereCount;
        lines.Children.Add(Text(
            here == 1 ? "1 here" : here + " here",
            T.Density.TextBase * 1.4,
            screen.Freshness == Freshness.Fresh ? T.TextDimBrush : T.WarnBrush,
            FontWeight.SemiBold));

        if (screen.Health is { Length: > 0 } health)
        {
            lines.Children.Add(Text(health, T.Density.TextBase * 1.3, T.WarnBrush, FontWeight.SemiBold));
        }
        else if (screen.Alert is { } alert)
        {
            lines.Children.Add(Text(alert.IsCrash ? "Possible crash" : alert.DisplayName ?? alert.SubjectId, T.Density.TextBase * 1.7, T.TextBrush, FontWeight.SemiBold));
            lines.Children.Add(Text(alert.Reason, T.Density.TextBase * 1.3, T.DangerBrush));
        }
        else if (screen.EventsOrNone.Count > 0)
        {
            var newest = screen.EventsOrNone[0];
            if (newest.IsModeration)
            {
                // The server's sentence is the row, so it is the line, and where it comes from is
                // under it. Three lines at most: a name made of words cannot take the whole wrist.
                var sentence = Text(newest.Sentence ?? "", T.Density.TextBase * 1.3, T.TextDimBrush);
                sentence.TextWrapping = TextWrapping.Wrap;
                sentence.MaxLines = 3;
                lines.Children.Add(sentence);

                if (newest.Origin is { Length: > 0 } origin)
                    lines.Children.Add(Text(origin, T.Density.TextBase * 1.3, T.TextDimBrush));
            }
            else
            {
                lines.Children.Add(Text(
                    newest.Person?.DisplayName ?? newest.Person?.SubjectId ?? Words(newest.Kind),
                    T.Density.TextBase * 1.5,
                    T.TextDimBrush));
                lines.Children.Add(Text(EventWords(newest, screen), T.Density.TextBase * 1.3, T.TextDimBrush));
            }
        }

        return new Border
        {
            // The alert is the one thing on here worth being able to clear, and a tap anywhere on
            // the card clears it, because a wrist is a poor place to land on a small target.
            Tag = screen.Alert is null ? null : new OverlayTarget.DismissAlert(),
            Background = T.SurfaceGround(_wristAlpha),
            BorderBrush = screen.Alert is null ? T.BorderBrush : T.DangerBrush,
            BorderThickness = new Thickness(screen.Alert is null ? T.Density.Hairline : 10, T.Density.Hairline, T.Density.Hairline, T.Density.Hairline),
            CornerRadius = T.CornerRadius,
            Padding = new Thickness(24, 20),
            Child = lines,
        };
    }

    /// <summary>A ring where a controller points, placed by fractions of the panel.</summary>
    internal sealed class CursorLayer : Panel
    {
        private const double Radius = 14;
        private PanelCursor _cursor;
        private Size _size;

        public CursorLayer(PanelCursor cursor)
        {
            _cursor = cursor;
            IsHitTestVisible = false;
            Children.Add(new Ellipse
            {
                Width = Radius * 2,
                Height = Radius * 2,
                Stroke = DesignTokens.Vr.TextBrush,
                StrokeThickness = 3,
                Fill = new SolidColorBrush(DesignTokens.Vr.Palette.Text, 0.25),
            });
        }

        /// <summary>
        /// Where the ring is: set again on a laid-out panel to move it without building the panel again. The
        /// ring is moved as a render transform, as <see cref="ScrollingList"/> moves its rows, because a
        /// laid-out tree with no window over it is not arranged again for a change.
        /// </summary>
        public PanelCursor At
        {
            get => _cursor;
            set
            {
                _cursor = value;
                Place();
                InvalidateVisual();
            }
        }

        /// <summary>The ring a frame was made with (<see cref="PanelFrame"/> puts it beside the panel), or null when it has none.</summary>
        public static CursorLayer? In(Visual root)
            => (root is Zoom zoom ? zoom.GetVisualChildren().FirstOrDefault() ?? root : root)
                .GetVisualChildren().OfType<CursorLayer>().FirstOrDefault();

        private void Place()
        {
            var x = (_cursor.Across * _size.Width) - Radius;
            var y = (_cursor.Down * _size.Height) - Radius;
            foreach (var child in Children)
                child.RenderTransform = new TranslateTransform(x, y);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _size = finalSize;
            foreach (var child in Children)
                child.Arrange(new Rect(0, 0, Radius * 2, Radius * 2));

            Place();
            return finalSize;
        }
    }

    /// <summary>
    /// Whose community this panel is speaking for: the group's icon and the group's name.
    /// </summary>
    /// <remarks>
    /// A moderator knows their community by its name and its picture, not by the address of the
    /// machine their server happens to run on. The address is what this falls back to when a
    /// pairing was made before servers gave their group's name, and it is never the first choice.
    /// </remarks>
    /// <param name="size">How big the name is drawn; the wrist panel asks for more.</param>
    /// <param name="iconSize">How big the picture is drawn, in panel pixels.</param>
    private Control GroupLine(OverlayScreen screen, Func<string?, IImage?>? icon, double? size = null, double? iconSize = null)
    {
        var picture = iconSize ?? IconSize;

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Height = picture,
        };

        if (icon?.Invoke(screen.GroupIconUrl) is { } image)
        {
            row.Children.Add(new Border
            {
                Width = picture,
                Height = picture,
                CornerRadius = new CornerRadius(picture / 2),
                ClipToBounds = true,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Image { Source = image, Stretch = Stretch.UniformToFill },
            });
        }

        var name = Text(
            screen.GroupLabel ?? screen.NoGroupWords,
            size ?? T.Density.TextBase,
            screen.GroupLabel is null ? T.TextDimBrush : T.TextBrush,
            FontWeight.SemiBold);
        name.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(name);

        return row;
    }

    /// <summary>
    /// The one line a list made from this PC's own log carries, directly under the heading: the
    /// people are real, and the group is not being asked about them.
    /// </summary>
    /// <remarks>
    /// In the dim text colour of the look in use, so it is read as a note and not as a warning.
    /// </remarks>
    private Control NotSyncedNote(double size)
        => Text(NotSyncedWords, size, V.Subtext);

    /// <summary>What the panel says while its lists come from this PC's log and not from the group.</summary>
    public const string NotSyncedWords = "Not synced with the group";

    /// <summary>
    /// A row of header buttons on a slim backing of the panel's ground colour, as wide and tall as
    /// the row and a little more: the cursor stays on it between the buttons, and a press there is
    /// caught by the panel and not passed through to VRChat.
    /// </summary>
    /// <remarks>
    /// The panel decides where it is being pointed at by what is drawn (<see cref="OverlayTargets.Drawn"/>),
    /// and the gaps between buttons are clear ground, so the ray left the panel at every gap and the
    /// cursor vanished. A backing makes the gaps drawn without a slab over the empty space beside the
    /// row: it is shaped to the row (left-aligned and no wider than its buttons), one per row.
    /// </remarks>
    /// <param name="row">The buttons.</param>
    /// <param name="fill">Whether the row spreads across the panel, as VRChat's tabs do, rather than being as wide as its buttons.</param>
    /// <param name="shown">
    /// Whether the backing is a panel to look at and not only ground to stand on: the
    /// title strip's colour, where the ground colour is the panel's own and cannot be told from it.
    /// </param>
    private Control Backed(Control row, bool fill = false, bool shown = false) => new Border
    {
        Background = shown ? V.Bar() : T.BackgroundBrush,
        Padding = new Thickness(BackingPadding),
        CornerRadius = new CornerRadius(T.Density.Radius + BackingPadding),
        HorizontalAlignment = fill ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
        Child = row,
    };

    private const double BackingPadding = 6;

    /// <summary>
    /// The large heading at the top of the panel, drawn only where the title strip
    /// has no group's name to say: what stands in for the group when there is none.
    /// </summary>
    private Control Heading(OverlayScreen screen)
    {
        // In the look's heading colour, as VRChat's own "Here" is, and not the colour of the names under it.
        var words = Text(screen.GroupLabel ?? screen.NoGroupWords, HeadingSize, V.Heading, FontWeight.Bold);
        words.LetterSpacing = 0.2;
        return words;
    }

    private const double HeadingSize = 26;

    /// <summary>A person's head and shoulders, on the mock's 24-unit square.</summary>
    private const string PersonIcon = "F1 M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zm0 2c-3.3 0-8 1.7-8 5v1h16v-1c0-3.3-4.7-5-8-5z";

    /// <summary>A sheet of paper with a folded corner, on the mock's 24-unit square.</summary>
    private const string PageIcon = "F1 M6 3h9l5 5v13H6zM14 4v5h5M8 12h8v2H8zm0 4h8v2H8z";

    /// <summary>Three short lines, each with a bullet, on the mock's 24-unit square.</summary>
    private const string RulesIcon = "F1 M4 6h2v2H4zm4 0h12v2H8zM4 11h2v2H4zm4 0h12v2H8zM4 16h2v2H4zm4 0h12v2H8z";

    /// <summary>
    /// The tabs as the mock has them: equal rounded buttons, each with an icon and a bold label,
    /// and the one showing in the highlights colour. The Person tab is there only while a person is
    /// open, because a tab that opens nothing is a dead control.
    /// </summary>
    private Control VRChatTabs(OverlayScreen screen, VRChatLook v)
    {
        var tabs = new List<Control>
        {
            VRChatTab(v, "Instance", PersonIcon, OverlayPage.Instance, screen.Page),
            VRChatTab(v, "Audit Log", PageIcon, OverlayPage.Events, screen.Page),

            // Chosen while a rule is open too: the open rule is a part of the Rules list, as the Person tab's card is not.
            VRChatTab(v, "Rules", RulesIcon, OverlayPage.Rules, screen.Page is OverlayPage.Rule ? OverlayPage.Rules : screen.Page),
            VRChatTab(v, "Standing", PersonIcon, OverlayPage.Standing, screen.Page),
        };

        if (screen.Person is { } person)
            tabs.Add(VRChatTab(v, person.DisplayName ?? person.SubjectId, PersonIcon, OverlayPage.Person, screen.Page));

        var row = new Grid { ColumnSpacing = 10 };
        for (var i = 0; i < tabs.Count; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            Grid.SetColumn(tabs[i], i);
            row.Children.Add(tabs[i]);
        }

        return row;
    }

    /// <summary>How many instance tabs stand side by side before the next ones wrap under them.</summary>
    private const int InstanceTabsAcross = 2;

    /// <summary>The most of a tab an instance number may take, so the name beside it keeps some room.</summary>
    private const double WidestInstanceNumber = 110;

    /// <summary>
    /// One tab for each instance there is to choose between, the one showing marked as the chosen page
    /// tab is. Two to a row, so that each keeps room for a world's name; a longer name is cut with an
    /// ellipsis inside its own half, in front of the instance number where there is one.
    /// </summary>
    private Control InstanceTabs(OverlayScreen screen, VRChatLook v)
    {
        var instances = screen.Instances ?? [];
        var across = Math.Min(instances.Count, InstanceTabsAcross);
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };

        for (var column = 0; column < across; column++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));

        for (var i = 0; i < instances.Count; i++)
        {
            if (i % across == 0)
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

            var instance = instances[i];
            Control label = TabLabel(v, instance.Label, instance.Shown);

            if (instance.Number is { } number)
            {
                // Docked first, so it is measured first and the name is cut to what is left.
                var end = TabLabel(v, $" · {number}", instance.Shown);
                end.MaxWidth = WidestInstanceNumber;
                DockPanel.SetDock(end, Avalonia.Controls.Dock.Right);

                label = new DockPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Left,
                    LastChildFill = true,
                    Children = { end, label },
                };
            }

            var tab = TabButton(v, instance.Shown, new OverlayTarget.ShowInstance(instance.Client), label);

            Grid.SetRow(tab, i / across);
            Grid.SetColumn(tab, i % across);
            grid.Children.Add(tab);
        }

        return grid;
    }

    private Control VRChatTab(VRChatLook v, string caption, string icon, OverlayPage page, OverlayPage showing)
    {
        var chosen = page == showing;

        var glyph = new Viewbox
        {
            Width = 22,
            Height = 22,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(icon),
                Fill = chosen ? v.BrightText : v.Icon,
                Width = 24,
                Height = 24,
            },
        };
        glyph.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(glyph, Avalonia.Controls.Dock.Left);

        var label = TabLabel(v, caption, chosen);

        return TabButton(v, chosen, new OverlayTarget.GoTo(page), new DockPanel { LastChildFill = true, Children = { glyph, label } });
    }

    private TextBlock TabLabel(VRChatLook v, string caption, bool chosen)
    {
        var label = Text(caption, 18, chosen ? v.BrightText : v.Text, FontWeight.ExtraBold);
        label.VerticalAlignment = VerticalAlignment.Center;
        return label;
    }

    /// <summary>
    /// A tab's button, standing up as VRChat's buttons do: a lighter edge along the top and a darker
    /// one along the bottom, and the one showing in the highlights colour at full strength.
    /// </summary>
    private static Border TabButton(VRChatLook v, bool chosen, OverlayTarget target, Control content) => new()
    {
        Tag = target,
        Background = chosen ? v.Bright : v.Button,
        BorderBrush = chosen ? v.RaisedBrightEdge : v.RaisedEdge,
        BorderThickness = new Thickness(VRChatLook.EdgeWidth),
        CornerRadius = new CornerRadius(VRChatLook.CardRadius),
        BoxShadow = v.CardShadow,
        Padding = new Thickness(12, 10),
        Child = content,
    };

    /// <summary>
    /// A list's filters behind one Filters button, which says how many are on. Opened, each filter
    /// names itself until something is picked, then says what is. Clear is there only while something
    /// is picked.
    /// </summary>
    /// <remarks>
    /// <para>Taps, not typing, because typing is hostile in a headset: every filter but the name is
    /// a handful of choices under one tap (<see cref="Choices"/>). The row wraps rather than
    /// running off the panel when every filter is saying something long.</para>
    /// <para>Name is left off a headset that has no keyboard, unless a name was typed on the
    /// desktop window, because then it is hiding people and has to say so.</para>
    /// <para>Shut, the row is one line, so the list gets the room the filters would take.</para>
    /// </remarks>
    private Control FilterRow(OverlayScreen screen, OverlayPage list, ListFilters filters)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };

        var count = filters.PickedCount;
        row.Children.Add(Chip(
            count == 0 ? "Filters" : "Filters (" + count + ")",
            set: count > 0,
            open: filters.IsExpanded,
            new OverlayTarget.FiltersToggle(list)));

        if (!filters.IsExpanded)
        {
            if (filters.AnyPicked)
                row.Children.Add(Choice("Clear", false, new OverlayTarget.ClearFilters(list)));

            return row;
        }

        // Who is a member or staff, and what rank somebody holds, are things a group's server says.
        // A list made from this PC's log has neither, so a filter on them would only ever be empty.
        if (!screen.NotSynced)
        {
            row.Children.Add(FilterChip(list, FilterPart.Who, filters, filters.Who is Who.All ? null : WhoWords(filters.Who)));
            row.Children.Add(FilterChip(list, FilterPart.Rank, filters, filters.Ranks.IsEmpty ? null : RankWords(filters.Ranks)));

            if (list is OverlayPage.Instance)
                row.Children.Add(FilterChip(list, FilterPart.EighteenPlus, filters, filters.EighteenPlus is EighteenPlusPick.Any ? null : filters.EighteenPlus is EighteenPlusPick.Yes ? "18+" : "Not 18+"));
        }

        if (list is OverlayPage.Events)
            row.Children.Add(FilterChip(list, FilterPart.Kind, filters, filters.Kinds.IsEmpty ? null : KindWords(filters.Kinds)));

        row.Children.Add(FilterChip(list, FilterPart.Time, filters, filters.Time is TimeWindow.Any ? null : WindowWords(filters.Time)));

        if (!screen.NoKeyboard || filters.Name is not null)
            row.Children.Add(FilterChip(list, FilterPart.Name, filters, filters.Name));

        if (list is OverlayPage.Instance)
            row.Children.Add(FilterChip(list, FilterPart.Sort, filters, filters.Order is RosterOrder.Standing ? null : OrderWords(filters.Order)));

        if (filters.AnyPicked)
            row.Children.Add(Choice("Clear", false, new OverlayTarget.ClearFilters(list)));

        return row;
    }

    /// <summary>Whether the list showing has anything in it before any filter.</summary>
    private bool HasRows(OverlayScreen screen) => screen.Page switch
    {
        OverlayPage.Instance => screen.Roster.Value is { Members.Count: > 0 } || screen.LeftOrNone.Count > 0,
        OverlayPage.Events => screen.EventsOrNone.Count > 0,
        _ => false,
    };

    /// <summary>A filter's own name on its chip: "Joined" on the Instance list, "When" on the Audit Log.</summary>
    private string PartName(OverlayPage list, FilterPart part) => part switch
    {
        FilterPart.Who => "Who",
        FilterPart.Rank => "Rank",
        FilterPart.EighteenPlus => "18+",
        FilterPart.Time => list is OverlayPage.Instance ? "Joined" : "When",
        FilterPart.Name => "Name",
        FilterPart.Sort => "Sort",
        _ => "Kind",
    };

    /// <param name="picked">What is picked, in words, or null while nothing is.</param>
    private Control FilterChip(OverlayPage list, FilterPart part, ListFilters filters, string? picked)
    {
        var set = picked is not null;

        return Chip(
            set ? PartName(list, part) + ": " + picked : PartName(list, part),
            set,
            filters.Open == part,
            new OverlayTarget.Filter(list, part));
    }

    /// <summary>A button in the filter row: the Filters button and each filter in it.</summary>
    /// <param name="set">Something is picked behind it.</param>
    /// <param name="open">Its choices are showing.</param>
    private Control Chip(string words, bool set, bool open, OverlayTarget target)
    {
        // A chip nobody has picked is an ordinary button in the full text colour, not dim words on a
        // flat grey that read as switched off; one that is picked is the selected colour. Both stand
        // up like the tabs do.
        var label = Text(
            words + (open ? "  ▴" : "  ▾"),
            T.Density.TextSmall,
            set ? V.SelectedText : V.Text,
            FontWeight.Bold);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.MaxWidth = 260;

        var chip = new Border
        {
            Tag = target,
            CornerRadius = T.CornerRadius,
            MinWidth = 96,
            MinHeight = ChipHeight,
            Padding = new Thickness(14, 6),
            Child = label,
        };

        Raise(chip, set ? V.Selected : V.Button, set || open);

        return chip;
    }

    /// <summary>
    /// Gives a button, a chip or a tab VRChat's raised shape: the fill, an edge lighter on top and darker
    /// below, and a soft shadow. <paramref name="lit"/> is the highlights colour's edge rather than
    /// the button colour's.
    /// </summary>
    private void Raise(Border button, IBrush fill, bool lit)
    {
        button.Background = fill;
        button.BorderBrush = lit ? V.RaisedBrightEdge : V.RaisedEdge;
        button.BorderThickness = new Thickness(VRChatLook.EdgeWidth);
        button.BoxShadow = V.CardShadow;
    }

    /// <summary>How tall a filter or a choice is: short of a tab, still an easy target for a ray.</summary>
    private const double ChipHeight = 38;

    /// <summary>
    /// The open filter's choices, in a strip under the row. One tap picks; a filter that takes
    /// several (rank, kind) stays open so the next can be ticked.
    /// </summary>
    private Control Choices(OverlayPage list, FilterPart part, ListFilters filters)
    {
        var strip = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };

        switch (part)
        {
            case FilterPart.Who:
                foreach (var who in Enum.GetValues<Who>())
                    strip.Children.Add(Choice(who is Who.All ? "All" : WhoWords(who), filters.Who == who, new OverlayTarget.Pick(list, part, (int)who)));
                break;

            case FilterPart.Rank:
                foreach (var rank in RankPick.Offered)
                {
                    strip.Children.Add(Choice(
                        rank is { } known ? TrustRanks.Name(known) : "Not known",
                        filters.Ranks.Has(rank),
                        new OverlayTarget.Pick(list, part, rank is { } value ? (int)value : -1),
                        rank));
                }

                break;

            case FilterPart.EighteenPlus:
                foreach (var pick in Enum.GetValues<EighteenPlusPick>())
                {
                    strip.Children.Add(Choice(
                        pick switch { EighteenPlusPick.Yes => "18+", EighteenPlusPick.No => "Not 18+", _ => "Any" },
                        filters.EighteenPlus == pick,
                        new OverlayTarget.Pick(list, part, (int)pick)));
                }

                break;

            case FilterPart.Time:
                foreach (var window in Enum.GetValues<TimeWindow>())
                {
                    strip.Children.Add(Choice(
                        window switch
                        {
                            TimeWindow.Any => "Any time",
                            TimeWindow.FiveMinutes => "Last 5m",
                            TimeWindow.FifteenMinutes => "Last 15m",
                            TimeWindow.Hour => "Last 1h",
                            _ => "Earlier",
                        },
                        filters.Time == window,
                        new OverlayTarget.Pick(list, part, (int)window)));
                }

                break;

            case FilterPart.Sort:
                foreach (var order in Enum.GetValues<RosterOrder>())
                    strip.Children.Add(Choice(OrderWords(order), filters.Order == order, new OverlayTarget.Pick(list, part, (int)order)));
                break;

            case FilterPart.Kind:
                for (var i = 0; i < KindPick.Offered.Count; i++)
                {
                    var kind = KindPick.Offered[i];
                    strip.Children.Add(Choice(Words(kind), filters.Kinds.Has(kind), new OverlayTarget.Pick(list, part, i)));
                }

                break;

            case FilterPart.Name:
                strip.Children.Add(NameBox(list, filters.Name));
                if (filters.Name is not null)
                    strip.Children.Add(Choice("Clear", false, new OverlayTarget.Pick(list, part, 0)));
                break;
        }

        return new Border
        {
            Background = T.SurfaceBrush,
            BorderBrush = T.AccentForegroundBrush,
            BorderThickness = new Thickness(T.Density.Hairline),
            CornerRadius = T.CornerRadius,
            Padding = new Thickness(12, 10),
            Child = strip,
        };
    }

    /// <param name="rank">A rank's colour mark beside its name, for the rank choices.</param>
    private Control Choice(string caption, bool chosen, OverlayTarget target, TrustRank? rank = null)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };

        if (rank is { } known)
        {
            line.Children.Add(new Ellipse
            {
                Width = 10,
                Height = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = DesignTokens.Brush(Color.Parse(TrustRanks.Colour(known))),
            });
        }

        var label = Text(
            chosen ? "✓ " + caption : caption,
            T.Density.TextSmall,
            chosen ? V.SelectedText : V.Text,
            FontWeight.Bold);
        label.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(label);
        line.VerticalAlignment = VerticalAlignment.Center;
        line.HorizontalAlignment = HorizontalAlignment.Center;

        var choice = new Border
        {
            Tag = target,
            CornerRadius = T.CornerRadius,
            MinHeight = ChipHeight,
            MinWidth = 72,
            Padding = new Thickness(12, 6),
            Child = line,
        };

        Raise(choice, chosen ? V.Selected : V.Button, chosen);

        return choice;
    }

    /// <summary>
    /// The name searched for, in a box that looks like one. The text is drawn as text, never
    /// read as anything else, like every name on the panel.
    /// </summary>
    private Control NameBox(OverlayPage list, string? name)
    {
        var label = Text((name ?? string.Empty) + "|", T.Density.TextBase, T.TextBrush);
        label.VerticalAlignment = VerticalAlignment.Center;

        return new Border
        {
            Tag = new OverlayTarget.TypeName(list, name ?? string.Empty),
            Background = T.Surface3Brush,
            BorderBrush = T.Border2Brush,
            BorderThickness = new Thickness(T.Density.Hairline),
            CornerRadius = T.CornerRadius,
            Width = 360,
            MinHeight = ChipHeight,
            Padding = new Thickness(12, 6),
            Child = label,
        };
    }

    private string WhoWords(Who who) => who switch
    {
        Who.Flagged => "Flagged",
        Who.Members => "Members",
        Who.Staff => "Staff",
        Who.NotInGroup => "Not in group",
        _ => "All",
    };

    private string RankWords(RankPick ranks)
    {
        var first = ranks.Picked.First();
        var name = first is { } known ? TrustRanks.Name(known) : "Not known";
        return ranks.Count == 1 ? name : name + " +" + (ranks.Count - 1);
    }

    private string KindWords(KindPick kinds)
    {
        var picked = kinds.Picked.ToList();
        return picked.Count switch
        {
            1 => Words(picked[0]),
            2 => Words(picked[0]) + ", " + Words(picked[1]),
            _ => Words(picked[0]) + " +" + (picked.Count - 1),
        };
    }

    /// <summary>The time filter's chip, as a window rather than a length: "5m", "15m", "1h", "earlier".</summary>
    private string WindowWords(TimeWindow window) => window switch
    {
        TimeWindow.FiveMinutes => "5m",
        TimeWindow.FifteenMinutes => "15m",
        TimeWindow.Hour => "1h",
        TimeWindow.Earlier => "earlier",
        _ => "any time",
    };

    private string OrderWords(RosterOrder order) => order switch
    {
        RosterOrder.Newest => "Newest",
        RosterOrder.Name => "Name",
        _ => "Standing",
    };

    /// <summary>
    /// What the live link has heard for this instance, newest first: who joined, who left, who
    /// was already here, and a watch ending.
    /// </summary>
    /// <remarks>
    /// Drawn from what the drive loop already drained. Nothing is asked of a server to fill this
    /// screen — opening it makes no request at all.
    /// </remarks>
    private Control EventsPanel(OverlayScreen screen)
    {
        var rows = new StackPanel { Spacing = CardGap };
        Control body = rows;

        var filters = screen.EventFiltersOrNone;
        var all = screen.EventsOrNone;
        var events = ListFiltering.Events(all, filters, screen.Now);

        // How many the filters left, said only while they are hiding something.
        if (filters.Hides)
            rows.Children.Add(Text(events.Count + " of " + all.Count, T.Density.TextSmall, T.TextDimBrush, FontWeight.SemiBold));

        if (events.Count == 0)
        {
            var nothing = all.Count > 0 ? "Nothing matches." : "Nothing yet.";
            rows.Children.Add(InfoCard(nothing));
        }
        else if (Scrolled)
        {
            // The whole of the list, in a window that scrolls it by pixels.
            var list = new StackPanel { Spacing = CardGap };

            foreach (var @event in events)
                list.Children.Add(VRChatEventRow(@event, screen));

            body = Scrolling(rows, list, OverlayPage.Events);
        }
        else
        {
            // Scrolled-past rows are counted, not hidden without a word.
            var skip = Math.Clamp(screen.EventSkip, 0, Math.Max(0, events.Count - 1));
            if (skip > 0)
                rows.Children.Add(MoreAbove(skip, OverlayPage.Events, V.Subtext));

            foreach (var @event in events.Skip(skip).Take(MostEventRows))
                rows.Children.Add(VRChatEventRow(@event, screen));
        }

        // Every row is a card of its own, so there is nothing to put them in.
        return new Border { Tag = new OverlayTarget.Events(), Background = Brushes.Transparent, Child = body };
    }

    /// <summary>How many event rows fit the panel. More than this and the oldest simply are not drawn.</summary>
    private const int MostEventRows = 10;

    /// <summary>An event kind in plain words. An unknown kind is shown as it came, never guessed at.</summary>
    private string Words(string kind) => kind switch
    {
        LiveEventKinds.PersonJoined => "Joined",
        LiveEventKinds.FlaggedJoin => "Flagged join",
        LiveEventKinds.PersonLeft => "Left",
        LiveEventKinds.PersonHere => ListFiltering.HereBeforeYou,
        LiveEventKinds.WatchStopped => "Watch ended",
        LiveEventKinds.ChangedAvatar => "Changed avatar",
        LiveEventKinds.Moderation => "Actions",
        _ => kind,
    };

    /// <summary>
    /// What an event row says of its kind: the same words as <see cref="Words(string)"/>, except that
    /// somebody who was here before the moderator also says how long the moderator has been here, which
    /// is the least long they have been (<see cref="ListFiltering.HereBeforeYouWords"/>).
    /// </summary>
    private string EventWords(LiveEvent @event, OverlayScreen screen)
        => @event.Kind == LiveEventKinds.PersonHere
            ? ListFiltering.HereBeforeYouWords(screen.ModeratorArrived, screen.Now)
            : Words(@event.Kind);

    /// <summary>
    /// One person, opened from their roster row: what the roster already knew and what the
    /// server's profile read added, with Back and Refresh under it.
    /// </summary>
    /// <param name="hereBefore">They were already here when the moderator arrived: the card says so.</param>
    /// <param name="screen">
    /// What decides Mark avatar: it shows only when the server named the avatar they wear, it is not
    /// listed yet and this panel can send it; once listed the card says Problem avatar instead.
    /// </param>
    private Control PersonCard(UserSummary person, bool hereBefore = false, OverlayScreen? screen = null)
    {
        var lines = new StackPanel { Spacing = 6 };

        var name = Text(person.DisplayName ?? person.SubjectId, T.Density.TextBase * 1.4, T.TextBrush, FontWeight.SemiBold);

        if (person.CompanionRunning == true)
        {
            name.VerticalAlignment = VerticalAlignment.Center;
            lines.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children = { name, CompanionRunningMark() },
            });
        }
        else
        {
            lines.Children.Add(name);
        }

        var standing = person.Standing switch
        {
            RosterStanding.Flagged => "Flagged",
            RosterStanding.Staff => "Staff",
            RosterStanding.Member => "Member",
            _ => person.Invitation is { } invitation ? InvitationWords(invitation) : "Not a member",
        };
        // Why somebody is Flagged -- kicks and bans among the rest -- is the flags line below, in
        // the server's words, so the count is not repeated here.
        lines.Children.Add(Text(
            standing,
            T.Density.TextBase,
            person.Standing == RosterStanding.Flagged ? T.DangerBrush : T.TextDimBrush));

        if (person.Roles.Count > 0)
            lines.Children.Add(Text(string.Join(" · ", person.Roles), T.Density.TextSmall, T.TextDimBrush));

        if (person.Flags.Count > 0)
            lines.Children.Add(Text(string.Join(" · ", person.Flags), T.Density.TextSmall, T.DangerBrush));

        if (person.JoinedAt is { } joined)
            lines.Children.Add(Text("Joined " + joined.ToString("yyyy-MM-dd"), T.Density.TextSmall, T.TextDimBrush));

        // The list's row carries only the time; the words for it are here.
        if (hereBefore)
            lines.Children.Add(Text(ListFiltering.HereBeforeYouLabel, T.Density.TextSmall, T.TextDimBrush));

        // What the server holds about them, a label and a value each, seven short lines at most, and a card taller than the room
        // scrolls (PersonPanel). Whatever it did not send, or has nothing on, is left out.
        foreach (var line in PersonDetailLines(person))
            lines.Children.Add(Text(line, T.Density.TextSmall, T.TextDimBrush));

        if (person.AvatarName is not null && person.AvatarListed == true)
            lines.Children.Add(Text("Problem avatar", T.Density.TextSmall, T.DangerBrush));

        if (screen?.AvatarProblem is { Length: > 0 } avatarProblem)
            lines.Children.Add(Text(avatarProblem, T.Density.TextSmall, T.DangerBrush));

        // What this panel can honestly do about a person: go back, read their summary again, open
        // their page in Modbot on this PC's browser, and copy their name. None of them changes
        // anything about the person: there is no ban, kick or warn here and there will not be one —
        // the client's device token is ingest-scoped and could not carry one. They wrap, so four
        // buttons still fit a narrow headset panel.
        var buttons = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 10,
            LineSpacing = 10,
            Margin = new Thickness(0, 8, 0, 0),
            Children =
            {
                Press("Back", new OverlayTarget.BackFromPerson()),
                Press("Refresh", new OverlayTarget.RefreshPerson()),
                Press("Open in Modbot", new OverlayTarget.OpenPersonPage()),
                Press("Copy name", new OverlayTarget.CopyName()),
            },
        };

        if (screen?.CanMarkAvatar == true && person.AvatarName is not null && person.AvatarListed != true)
            buttons.Children.Add(Press("Mark avatar", new OverlayTarget.MarkAvatar()));

        lines.Children.Add(buttons);

        return new Border
        {
            Background = T.SurfaceBrush,
            BorderBrush = T.AccentForegroundBrush,
            BorderThickness = new Thickness(6, T.Density.Hairline, T.Density.Hairline, T.Density.Hairline),
            CornerRadius = T.CornerRadius,
            Padding = new Thickness(18, 14),
            Child = lines,
        };
    }

    /// <summary>
    /// The lines under a person card's name for what the server knows of them: "VRChat account made
    /// 2021-04-09", "Discord linked · 18+ checked 2026-01-02", "Was called Old Name", "Open report", "Seen 12 ·
    /// First seen 2026-03-02", "Notes 2 · Watched", "Last action Ban · 2026-11-10". A part the server did not
    /// send (an older server, or a moderator who may not read it) or has nothing on (nobody saw them arrive, no
    /// notes, no action, not watched, no report) is left out, and a line with no part is left out with it. An
    /// open report says that one is waiting and never who made it: the server does not send that.
    /// </summary>
    public static IReadOnlyList<string> PersonDetailLines(UserSummary person)
    {
        List<string?> made =
        [
            person.AccountMadeOn is { } madeOn ? "VRChat account made " + madeOn.ToString("yyyy-MM-dd") : null,
        ];

        List<string?> accounts =
        [
            person.DiscordLinked switch { true => "Discord linked", false => "Discord not linked", null => null },
            person.EighteenPlusCheckedAt is { } checkedAt ? "18+ checked " + checkedAt.ToString("yyyy-MM-dd") : null,
        ];

        List<string?> names =
        [
            person.OlderNames is { Count: > 0 } older ? "Was called " + string.Join(", ", older) : null,
        ];

        List<string?> report =
        [
            person.OpenReport == true ? "Open report" : null,
        ];

        List<string?> seen =
        [
            person.TimesSeen is > 0 ? $"Seen {person.TimesSeen}" : null,
            person.FirstSeenAt is { } first ? "First seen " + first.ToString("yyyy-MM-dd") : null,
        ];

        List<string?> standing =
        [
            person.NoteCount is > 0 ? $"Notes {person.NoteCount}" : null,
            person.Watched == true ? "Watched" : null,
        ];

        List<string?> action =
        [
            person.LastAction is { Length: > 0 } what
                ? person.LastActionAt is { } at ? $"Last action {what} · {at:yyyy-MM-dd}" : $"Last action {what}"
                : null,
        ];

        return
        [
            .. new[] { made, accounts, names, report, seen, standing, action }
                .Select(parts => string.Join(" · ", parts.Where(p => p is not null)))
                .Where(line => line.Length > 0),
            .. TogetherLine("Came in with: ", person.CameInWith, withVisits: false),
            .. TogetherLine("Often here with: ", person.OftenWith, withVisits: true),
        ];
    }

    /// <summary>
    /// "Came in with: Rin (Nuisance rank), Sam" or "Often here with: Rin (4 times · Nuisance rank)": each name, then in
    /// brackets how many visits they shared (the second line only) and their own flag when they have one. No line when
    /// there is nobody. Nothing is said about what it means.
    /// </summary>
    private static IEnumerable<string> TogetherLine(string heading, IReadOnlyList<TogetherPerson>? people, bool withVisits)
    {
        if (people is not { Count: > 0 })
            yield break;

        yield return heading + string.Join(", ", people.Select(person =>
        {
            var name = person.DisplayName is { Length: > 0 } shown ? shown : person.SubjectId;

            List<string> inBrackets = [];
            if (withVisits && person.Visits is { } visits)
                inBrackets.Add(visits == 1 ? "1 time" : $"{visits} times");

            if (person.Flag is { Length: > 0 } flag)
                inBrackets.Add(flag);

            return inBrackets.Count == 0 ? name : $"{name} ({string.Join(" · ", inBrackets)})";
        }));
    }

    /// <summary>
    /// Credentials rejected, ingest stopped, a WAF block. Inside VRChat there is no email, no
    /// Discord and no browser, so for the person doing moderation at the moment it matters, this
    /// is the entire notification surface.
    /// </summary>
    private Control HealthBanner(string message) => new Border
    {
        // The tint sits on the surface colour rather than on the world behind the panel.
        Background = T.SurfaceBrush,
        CornerRadius = T.CornerRadius,
        Child = new Border
        {
            Background = new SolidColorBrush(T.Palette.Warn, 0.16),
            BorderBrush = T.WarnBrush,
            BorderThickness = new Thickness(T.Density.Hairline),
            CornerRadius = T.CornerRadius,
            Padding = new Thickness(16, 12),
            Child = Text(message, T.Density.TextBase, T.WarnBrush, FontWeight.SemiBold),
        },
    };

    /// <summary>
    /// The highest-value thing the overlay does: somebody with prior kicks, an active warning or a
    /// flag has just walked into this instance.
    /// </summary>
    private Control AlertCard(FlaggedJoinAlert alert, string? groupLabel)
    {
        var lines = new StackPanel { Spacing = 6 };

        var title = alert.IsCrash ? "Possible crash" : "Flagged user joined";

        lines.Children.Add(Text(
            groupLabel is null ? title : $"{title} · {groupLabel}",
            T.Density.TextSmall,
            T.TextDimBrush,
            FontWeight.SemiBold));

        // A possible crash is about the instance: the large line is how many left, and the people
        // it names follow as buttons, each one tap from their card (deepest target wins, so a
        // press opens the person and a tap anywhere else on the card still clears it).
        if (alert.IsCrash)
        {
            lines.Children.Add(Text(alert.Reason, T.Density.TextBase * 1.4, T.TextBrush, FontWeight.SemiBold));

            var named = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 10, LineSpacing = 10 };
            foreach (var person in alert.People ?? [])
                named.Children.Add(Press((person.DisplayName ?? person.SubjectId) + " · " + person.What, new OverlayTarget.Person(person.SubjectId)));

            if (named.Children.Count > 0)
                lines.Children.Add(named);

            return AlertBorder(lines);
        }

        lines.Children.Add(Text(
            alert.DisplayName ?? alert.SubjectId,
            T.Density.TextBase * 1.4,
            T.TextBrush,
            FontWeight.SemiBold));

        if (alert.TrustRank is { } rank)
            lines.Children.Add(PersonMarks.RankMark(rank, T));

        // The reason already names every rule that matched, kicks and bans included.
        lines.Children.Add(Text(alert.Reason, T.Density.TextBase, T.TextBrush));

        return AlertBorder(lines);
    }

    private Border AlertBorder(Control lines)
    {
        return new Border
        {
            Tag = new OverlayTarget.DismissAlert(),
            Background = T.SurfaceBrush,
            BorderBrush = T.DangerBrush,

            // A thicker left edge rather than a full border: the eye finds it at a glance without
            // the card becoming a box inside a box.
            BorderThickness = new Thickness(6, T.Density.Hairline, T.Density.Hairline, T.Density.Hairline),
            CornerRadius = T.CornerRadius,
            Padding = new Thickness(18, 14),
            MinHeight = T.Density.RowHeight * 2,
            Child = lines,
        };
    }

    private Control RosterPanel(OverlayScreen screen)
    {
        var rows = new StackPanel { Spacing = RosterCardGap };

        // The people go in a list of their own, under the heading, when the headset scrolls it by pixels.
        var list = Scrolled ? new StackPanel { Spacing = RosterCardGap } : rows;

        // Who is here: only the people present. The rows of people who just left are drawn among
        // them, greyed, and are never part of the count.
        var present = screen.Roster.Value?.Members ?? [];
        var here = screen.HereCount;
        var filters = screen.RosterFiltersOrNone;
        var arrivals = screen.ArrivalsOrNone;
        var everyone = ListFiltering.Everyone(present, screen.LeftOrNone);
        var shown = ListFiltering.Roster(everyone, filters, arrivals, screen.Now);

        var secondsLeft = screen.LeftOrNone
            .GroupBy(leaver => leaver.Member.SubjectId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().SecondsLeft(screen.Now), StringComparer.Ordinal);
        var presentIds = present.Select(member => member.SubjectId).ToHashSet(StringComparer.Ordinal);
        bool JustLeft(RosterMember member) => !presentIds.Contains(member.SubjectId) && secondsLeft.ContainsKey(member.SubjectId);
        var shownHere = shown.Count(member => !JustLeft(member));

        // Always stated, on every panel that came from a server. A list made from this PC's log has
        // no server to be as old as, so it says nothing of the kind.
        var freshness = screen.NotSynced ? null : screen.Roster.Describe();
        var freshnessBrush = screen.Freshness == Freshness.Fresh ? T.TextDimBrush : T.WarnBrush;

        string? nobody = everyone.Count == 0
            ? screen.Freshness == Freshness.Never ? "No roster loaded for this instance." : "Nobody here."
            : shown.Count == 0 ? "Nobody matches." : null;

        // VRChat's own heading over its list of users: "Users" and how many are here, with how old
        // the list is at the far end. The people go under it, each in a card of theirs.
        var users = filters.Hides ? $"Users ({shownHere} of {here})" : $"Users ({here})";
        rows.Children.Add(UsersHeading(users, ListFiltering.HereCounts(present), freshness, freshnessBrush));

        if (nobody is not null)
            rows.Children.Add(InfoCard(nobody));
        else
            AddVRChatRoster(Scrolled && screen.PinOwnRow ? rows : list, list, screen, shown, arrivals, JustLeft, secondsLeft);

        Control body = Scrolled && list.Children.Count > 0 ? Scrolling(rows, list, OverlayPage.Instance) : rows;

        return new Border { Tag = new OverlayTarget.Roster(), Background = Brushes.Transparent, Child = body };
    }

    /// <summary>
    /// How long somebody has been here, from this PC's own log, in words; null when the log never
    /// mentioned them, rather than a guess. Somebody who was here before the moderator reads only the time
    /// ("~1h 4m+"), never the words for it, which are on their card. Null for the moderator themself when they
    /// were here before the log began: "here before you" is not a thing to say to the person it is about.
    /// </summary>
    private static string? JoinedWordsFor(OverlayScreen screen, IReadOnlyDictionary<string, DateTimeOffset?> arrivals, RosterMember member)
    {
        if (!arrivals.TryGetValue(member.SubjectId, out var at) || screen.Now == default)
            return null;

        if (at is null && IsModerator(screen, member.SubjectId))
            return null;

        return ListFiltering.JoinedWords(at, screen.Now, screen.ModeratorArrived);
    }

    /// <summary>
    /// Whether somebody was already here when the moderator arrived, from this PC's own log. Never the moderator
    /// themself: "here before you" is not a thing to say to the person it is about.
    /// </summary>
    private static bool WasHereBefore(OverlayScreen screen, string subjectId)
        => screen.Now != default
            && screen.ArrivalsOrNone.TryGetValue(subjectId, out var at)
            && at is null
            && !IsModerator(screen, subjectId);

    private static bool IsModerator(OverlayScreen screen, string subjectId)
        => screen.ModeratorId is { Length: > 0 } me && string.Equals(subjectId, me, StringComparison.Ordinal);

    /// <summary>
    /// Whether somebody joined in the last two minutes, from this PC's own log and the drive loop's clock. Never the
    /// moderator themself: their own arrival is not news to them.
    /// </summary>
    private static bool JoinedJustNow(OverlayScreen screen, IReadOnlyDictionary<string, DateTimeOffset?> arrivals, RosterMember member)
    {
        if (screen.ModeratorId is { Length: > 0 } me && string.Equals(member.SubjectId, me, StringComparison.Ordinal))
            return false;

        return arrivals.TryGetValue(member.SubjectId, out var at) && ListFiltering.IsNew(at, screen.Now);
    }

    /// <summary>
    /// Where the wearer stands on the automatic roles: one card per rule, a tick or a cross for each of
    /// its conditions, the words of the press that fixes a cross beside it, and under them what was taken.
    /// Short enough to read without scrolling.
    /// </summary>
    private Control StandingPanel(OverlayScreen screen)
    {
        var rows = new StackPanel { Spacing = CardGap };
        var standing = screen.Standing;

        if (standing is null || (standing.Rules.Count == 0 && standing.Taken.Count == 0))
        {
            rows.Children.Add(InfoCard("Nothing yet."));
            return rows;
        }

        foreach (var rule in standing.Rules)
        {
            var lines = new StackPanel { Spacing = 6 };
            lines.Children.Add(Text(rule.Name, 19, V.Text, FontWeight.Bold));

            foreach (var condition in rule.Conditions)
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                line.Children.Add(TickOrCross(condition.Met));
                line.Children.Add(Text(condition.Label, 17, V.Text));

                if (!condition.Met && condition.Fix is { } fix)
                    line.Children.Add(Text(fix, 17, V.Subtext));

                lines.Children.Add(line);
            }

            rows.Children.Add(StandingCard(lines));
        }

        if (standing.Taken.Count > 0)
        {
            var lines = new StackPanel { Spacing = 6 };
            lines.Children.Add(Text("Taken", 19, V.Text, FontWeight.Bold));

            foreach (var taken in standing.Taken)
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                line.Children.Add(TickOrCross(false));
                line.Children.Add(Text(taken.Role, 17, V.Text));
                line.Children.Add(Text(taken.Reason, 17, V.Subtext));
                lines.Children.Add(line);
            }

            rows.Children.Add(StandingCard(lines));
        }

        return rows;
    }

    private Control StandingCard(Control content) => new Border
    {
        Background = V.Button,
        BorderBrush = V.RaisedEdge,
        BorderThickness = new Thickness(VRChatLook.EdgeWidth),
        CornerRadius = new CornerRadius(VRChatLook.CardRadius),
        BoxShadow = V.CardShadow,
        Padding = new Thickness(14, 12),
        Child = content,
    };

    /// <summary>A tick in the OK colour or a cross in the danger colour, drawn as lines so no font is needed.</summary>
    private Control TickOrCross(bool met) => new Avalonia.Controls.Shapes.Path
    {
        Data = Geometry.Parse(met ? "M 1,10 L 7,16 L 19,2" : "M 2,2 L 18,18 M 18,2 L 2,18"),
        Stroke = met ? T.OkBrush : T.DangerBrush,
        StrokeThickness = 3,
        StrokeLineCap = PenLineCap.Round,
        StrokeJoin = PenLineJoin.Round,
        Width = 20,
        Height = 20,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>
    /// A card that says one thing large: "Nothing yet", or why the list is empty.
    /// </summary>
    private Control InfoCard(string big)
    {
        return new Border
        {
            Background = V.Button,
            BorderBrush = V.RaisedEdge,
            BorderThickness = new Thickness(VRChatLook.EdgeWidth),
            CornerRadius = new CornerRadius(VRChatLook.CardRadius),
            BoxShadow = V.CardShadow,
            Padding = new Thickness(14, 12),
            Child = Text(big, 19, V.Text, FontWeight.Bold),
        };
    }

    /// <summary>
    /// The marks a roster row carries for who the person is to the group and how long they have been here:
    /// "Invited", "Asked to join" or "Not invited" when the server says they are not a member ("Not in group" from
    /// a server too old to say which; nothing from one too old to say at all), "New" when they joined in the last
    /// two minutes, and "First visit" when the server says this is their first time in any of the group's instances.
    /// </summary>
    private List<Control> ArrivalMarks(RosterMember member, bool isNew)
    {
        var marks = new List<Control>();

        if (member.IsMember == false)
            marks.Add(TagChip(member.Invitation is { } invitation ? InvitationWords(invitation) : "Not in group", T.Palette.Warn, T.WarnBrush));

        if (isNew)
            marks.Add(TagChip("New", T.Palette.Info, T.InfoBrush));

        if (member.FirstVisit == true)
            marks.Add(TagChip(FirstVisitWords, T.Palette.Ok, T.OkBrush));

        return marks;
    }

    /// <summary>
    /// The small letter on the row of somebody who arrived with others: the same letter for everybody who
    /// came in together. A fact about when they arrived and nothing more, so it is the neutral colour.
    /// </summary>
    private Control CameInGroupMark(int group)
    {
        var mark = TagChip(GroupLetter(group), T.Palette.TextDim, T.TextDimBrush);
        AutomationProperties.SetName(mark, "Came in together, group " + GroupLetter(group));

        return mark;
    }

    /// <summary>The letter a group number is shown as: 1 is A, 26 is Z, 27 is AA.</summary>
    internal static string GroupLetter(int group)
    {
        var letters = "";

        for (var n = Math.Max(group, 1); n > 0; n = (n - 1) / 26)
            letters = (char)('A' + (n - 1) % 26) + letters;

        return letters;
    }

    /// <summary>What a roster row says of somebody on their first visit to the group's instances.</summary>
    public const string FirstVisitWords = "First visit";

    /// <summary>What a row and a card say of somebody who is not in the group.</summary>
    internal static string InvitationWords(Invitation invitation) => invitation switch
    {
        Invitation.Invited => "Invited",
        Invitation.AskedToJoin => "Asked to join",
        _ => "Not invited",
    };

    /// <summary>A small tinted word on a roster row, drawn the way the "Left" tag is.</summary>
    private Control TagChip(string caption, Color colour, IBrush brush)
    {
        var label = Text(caption, T.Density.TextTiny, brush, FontWeight.Bold);
        label.VerticalAlignment = VerticalAlignment.Center;

        return new Border
        {
            Background = new SolidColorBrush(colour, 0.16),
            BorderBrush = brush,
            BorderThickness = new Thickness(T.Density.Hairline),
            CornerRadius = SmallCorner,
            Padding = new Thickness(8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = label,
        };
    }

    /// <summary>How much of its strength a row keeps once somebody has left.</summary>
    private const double LeftRowOpacity = 0.5;

    /// <summary>The "Left" tag on the row of somebody who has just gone.</summary>
    private Control LeftChip()
    {
        var label = Text("Left", T.Density.TextTiny, T.TextDimBrush, FontWeight.Bold);
        label.VerticalAlignment = VerticalAlignment.Center;

        return new Border
        {
            Background = new SolidColorBrush(T.Palette.TextDim, 0.16),
            BorderBrush = T.TextDimBrush,
            BorderThickness = new Thickness(T.Density.Hairline),
            CornerRadius = SmallCorner,
            Padding = new Thickness(8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = label,
        };
    }

    /// <summary>The words a screen reader gives the mark that says somebody's companion is running.</summary>
    public const string CompanionRunningName = "Companion running";

    /// <summary>
    /// The Modbot logo, for somebody whose Modbot companion is running now, as tall as the rank block beside
    /// it. No words: the picture is the whole mark, and a screen reader says <see cref="CompanionRunningName"/>.
    /// </summary>
    private Control CompanionRunningMark()
    {
        // As tall as the rank block: a line of words in the same size, and the block's padding and edge around it.
        var line = Text(" ", T.Density.TextTiny, T.TextBrush, FontWeight.Bold);
        line.Measure(Size.Infinity);

        var mark = ModbotMark.Create(line.DesiredSize.Height + 6);
        mark.VerticalAlignment = VerticalAlignment.Center;

        AutomationProperties.SetName(mark, CompanionRunningName);

        return mark;
    }

    /// <summary>
    /// The kind of the heads-up standing on a person, for the chip on their row: Keep an eye before
    /// Message, because it is the one that outlasts them leaving.
    /// </summary>
    private HeadsUpKind? HeadsUpOn(IReadOnlyList<HeadsUp> headsUps, string subjectId)
    {
        HeadsUpKind? found = null;

        foreach (var headsUp in headsUps)
        {
            if (!string.Equals(headsUp.SubjectId, subjectId, StringComparison.Ordinal) || headsUp.KindOrNull is not { } kind)
                continue;

            if (kind is HeadsUpKind.KeepAnEye)
                return kind;

            found ??= kind;
        }

        return found;
    }

    /// <summary>A heads-up's kind as a mark on the row of the person it is about.</summary>
    private Control HeadsUpChip(string caption)
    {
        var label = Text(caption, T.Density.TextTiny, T.AccentForegroundBrush, FontWeight.Bold);
        label.VerticalAlignment = VerticalAlignment.Center;

        return new Border
        {
            Background = T.AccentDimBrush,
            BorderBrush = T.AccentBrush,
            BorderThickness = new Thickness(T.Density.Hairline),
            CornerRadius = SmallCorner,
            Padding = new Thickness(8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = label,
        };
    }

    /// <summary>
    /// The "+" at a roster row's far end, which starts a heads-up from that row. Its own target
    /// inside the row's, so it wins over opening the person.
    /// </summary>
    private Control AddHeadsUpPress(string subjectId)
    {
        // A square button standing up, like the ones VRChat puts at the end of a user's row. The "+" is
        // drawn as two strokes and not as a letter: a font's "+" sits low and to the right of its own
        // box, and this one is in the middle of the square by how it is made.
        var plus = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 0,8 L 16,8 M 8,0 L 8,16"),
            Stroke = V.Text,
            StrokeThickness = 4,
            Width = 16,
            Height = 16,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        var square = new Border
        {
            Tag = new OverlayTarget.AddHeadsUp(subjectId),
            CornerRadius = new CornerRadius(VRChatLook.CardRadius),
            Width = SquareButton,
            Height = SquareButton,
            VerticalAlignment = VerticalAlignment.Center,
            Child = plus,
        };

        Raise(square, V.Button, false);
        return square;
    }

    /// <summary>
    /// A heads-up being written: its kind, the place for Ask for help, its words, and Place and
    /// Cancel. Nothing in it has left the PC until Place is pressed.
    /// </summary>
    private Control DraftStrip(HeadsUpDraft draft, bool noKeyboard)
    {
        var lines = new StackPanel { Spacing = 10 };

        lines.Children.Add(Text(
            draft.AboutPerson ? "Heads-up · " + (draft.SubjectName ?? draft.SubjectId) : "Heads-up",
            T.Density.TextBase,
            T.TextBrush,
            FontWeight.SemiBold));

        var kinds = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        foreach (var kind in Enum.GetValues<HeadsUpKind>())
            kinds.Children.Add(Choice(HeadsUpRules.Name(kind), draft.Kind == kind, new OverlayTarget.HeadsUpKindPick(kind)));
        lines.Children.Add(kinds);

        if (draft.Kind is HeadsUpKind.Message)
        {
            lines.Children.Add(new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                ItemSpacing = 8,
                LineSpacing = 8,
                Children =
                {
                    Choice(draft.SubjectName ?? draft.SubjectId, !draft.OnInstance, new OverlayTarget.HeadsUpAboutPick(false)),
                    Choice("Instance", draft.OnInstance, new OverlayTarget.HeadsUpAboutPick(true)),
                },
            });
        }

        if (draft.Kind is HeadsUpKind.AskForHelp)
        {
            var places = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
            foreach (var place in HeadsUpRules.Places)
                places.Children.Add(Choice(place, string.Equals(draft.Place, place, StringComparison.Ordinal), new OverlayTarget.HeadsUpPlacePick(place)));
            lines.Children.Add(places);
        }

        // A headset with no keyboard cannot write anything, so it gets no box to write in; the
        // kinds that need no words can still be placed from it.
        if (!noKeyboard || draft.Text.Length > 0)
            lines.Children.Add(HeadsUpBox(draft.Text));

        if (draft.Problem is { Length: > 0 } problem)
            lines.Children.Add(Text(problem, T.Density.TextSmall, T.WarnBrush, FontWeight.SemiBold));

        lines.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children =
            {
                Press(draft.Sending ? "Placing…" : "Place", new OverlayTarget.PlaceHeadsUp()),
                Press("Cancel", new OverlayTarget.CancelHeadsUp()),
            },
        });

        return new Border
        {
            Background = T.SurfaceBrush,
            BorderBrush = T.AccentForegroundBrush,
            BorderThickness = new Thickness(T.Density.Hairline),
            CornerRadius = T.CornerRadius,
            Padding = new Thickness(18, 14),
            Child = lines,
        };
    }

    /// <summary>
    /// A heads-up's words, in a box that looks like one, wrapping onto a second line rather than
    /// trimming what the moderator is still writing.
    /// </summary>
    private Control HeadsUpBox(string text)
    {
        var label = Text(text + "|", T.Density.TextBase, T.TextBrush);
        label.TextWrapping = TextWrapping.Wrap;
        label.MaxLines = 3;
        label.VerticalAlignment = VerticalAlignment.Center;

        return new Border
        {
            Tag = new OverlayTarget.TypeHeadsUp(text),
            Background = T.Surface3Brush,
            BorderBrush = T.Border2Brush,
            BorderThickness = new Thickness(T.Density.Hairline),
            CornerRadius = T.CornerRadius,
            MinHeight = ChipHeight,
            Padding = new Thickness(12, 6),
            Child = label,
        };
    }

    /// <summary>
    /// The heads-ups standing here, oldest first: what kind, about whom or where, the words, and who
    /// placed it, with Clear on each.
    /// </summary>
    /// <remarks>
    /// Every word in it is another moderator's or a display name, so each is placed as text and cut
    /// to its line, like every name on the panel.
    /// </remarks>
    private Control HeadsUpList(IReadOnlyList<HeadsUp> headsUps, bool canClear)
    {
        var rows = new StackPanel { Spacing = CardGap };

        foreach (var headsUp in headsUps)
        {
            if (headsUp.KindOrNull is not { } kind)
                continue;

            // Clear stays on the right with who placed it beside it, and the words fill what is
            // left and wrap, so a long note grows the row instead of running under the button.
            var row = new DockPanel { LastChildFill = true, MinHeight = RowBoxHeight };

            if (canClear)
            {
                var clear = Choice("Clear", false, new OverlayTarget.ClearHeadsUp(headsUp.Id));
                clear.MinHeight = 32;
                clear.VerticalAlignment = VerticalAlignment.Center;
                clear.Margin = new Thickness(10, 0, 0, 0);
                DockPanel.SetDock(clear, Avalonia.Controls.Dock.Right);
                row.Children.Add(clear);
            }

            var by = Text("· " + headsUp.PlacedBy, T.Density.TextSmall, T.TextDimBrush);
            by.VerticalAlignment = VerticalAlignment.Center;
            by.MaxWidth = 160;
            by.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(by, Avalonia.Controls.Dock.Right);
            row.Children.Add(by);

            var what = Text(HeadsUpRules.Name(kind), T.Density.TextSmall, T.AccentForegroundBrush, FontWeight.SemiBold);
            what.VerticalAlignment = VerticalAlignment.Center;
            what.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(what, Avalonia.Controls.Dock.Left);
            row.Children.Add(what);

            if (headsUp.About is { } about)
            {
                var whom = Text(about, T.Density.TextBase, T.TextBrush, FontWeight.SemiBold);
                whom.VerticalAlignment = VerticalAlignment.Center;
                whom.MaxWidth = 200;
                whom.Margin = new Thickness(0, 0, 10, 0);
                DockPanel.SetDock(whom, Avalonia.Controls.Dock.Left);
                row.Children.Add(whom);
            }

            if (headsUp.Text is { } words)
            {
                // Another moderator's words: wrapped, but still cut to a few lines, never a wall.
                var said = Text(words, T.Density.TextBase, T.TextBrush);
                said.VerticalAlignment = VerticalAlignment.Center;
                said.TextWrapping = TextWrapping.Wrap;
                said.MaxLines = 4;
                row.Children.Add(said);
            }
            else
            {
                row.Children.Add(new Panel());
            }

            rows.Children.Add(row);
        }

        return new Border
        {
            Background = T.SurfaceBrush,
            BorderBrush = T.AccentBrush,
            BorderThickness = new Thickness(6, T.Density.Hairline, T.Density.Hairline, T.Density.Hairline),
            CornerRadius = T.CornerRadius,
            Padding = new Thickness(18, 10),
            Child = rows,
        };
    }

    /// <summary>How tall one heads-up's row is, in panel pixels: easy to land a controller's ray on.</summary>
    private const double RowBoxHeight = 56;

    /// <summary>
    /// What is known against a person — "1 kick or ban", "5 warns", "Nuisance" — as a mark on their own
    /// row.
    /// </summary>
    /// <remarks>
    /// A tinted chip rather than loose red words, so it reads as belonging to the row it sits on.
    /// It used to be plain text at the end of a horizontal row, which put it wherever the name
    /// happened to leave it — usually far to the right, next to nobody.
    /// </remarks>
    private Control FlagChip(string caption)
    {
        var label = Text(caption, T.Density.TextTiny, T.DangerBrush, FontWeight.Bold);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.MaxWidth = 200;

        return new Border
        {
            Background = new SolidColorBrush(T.Palette.Danger, 0.16),
            BorderBrush = T.DangerBrush,
            BorderThickness = new Thickness(T.Density.Hairline),
            CornerRadius = SmallCorner,
            Padding = new Thickness(8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = label,
        };
    }

    /// <summary>
    /// Modbot's 18+ mark on a roster row. Shown only on those who carry it, so somebody without it
    /// gets no mark at all.
    /// </summary>
    private Control EighteenPlusChip()
        => PersonMarks.EighteenPlusChip(T, new CornerRadius(VRChatLook.PillRadius), T.Density.TextTiny);

    /// <summary>How round a small mark on a row is: the mock's smaller corner.</summary>
    private static CornerRadius SmallCorner => new(VRChatLook.PillRadius);

    /// <summary>
    /// Save a clip: keep the last few minutes of VRChat as a file on this PC.
    /// </summary>
    /// <remarks>
    /// <para><strong>It never looks pressable while nothing is being kept.</strong> Inside a
    /// headset there is no settings screen, no file explorer and no notification, so a control that
    /// appeared to work and quietly did nothing would leave a moderator believing they had kept a
    /// moment they had not. The switch off, VRChat not running, a folder that cannot be written to,
    /// a machine that cannot record — each gives the caption for that and a control the tap path
    /// refuses (<see cref="ClipButtonRule"/>).</para>
    /// <para><strong>And it says when a clip landed</strong>, for a few seconds, because that is
    /// the only way to find out from inside VR.</para>
    /// </remarks>
    /// <param name="shared">The Talk icons are on the same row, so the bar is only as wide as its icon and word, and a long caption wraps in the room they leave.</param>
    private Control SaveClipBar(ClipButton clip, bool shared = false)
    {
        var captionBrush = clip.State switch
        {
            ClipButtonState.Saved => T.OkBrush,
            ClipButtonState.NotSaved => T.DangerBrush,
            ClipButtonState.Stopped => T.TextDimBrush,
            _ => T.TextBrush,
        };
        var label = Text(clip.Caption ?? string.Empty, T.Density.TextBase, captionBrush, FontWeight.SemiBold);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.HorizontalAlignment = HorizontalAlignment.Center;

        if (shared)
        {
            label.TextWrapping = TextWrapping.Wrap;
            label.TextAlignment = TextAlignment.Center;
            label.MaxLines = 2;
        }

        return new Border
        {
            // No target at all while nothing is being kept, so a tap lands on nothing rather than
            // on a control that would have to decide to ignore it.
            Tag = clip.CanPress ? new OverlayTarget.SaveClip() : null,
            Background = clip.CanPress ? T.Surface2Brush : T.SurfaceBrush,
            BorderBrush = clip.State switch
            {
                ClipButtonState.Saved => T.OkBrush,
                ClipButtonState.NotSaved => T.DangerBrush,
                ClipButtonState.Stopped => T.BorderBrush,
                _ => T.AccentForegroundBrush,
            },
            BorderThickness = new Thickness(T.Density.Hairline),
            CornerRadius = T.CornerRadius,

            // A target a hand in a headset can land on without aiming.
            MinWidth = shared ? 0 : 240,
            MinHeight = T.Density.RowHeight,
            Padding = new Thickness(16, 8),

            // The clapperboard goes with the words a press can have: while nothing is being kept the
            // caption is a reason, and that wraps to two lines without it.
            Child = clip.CanPress
                ? new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children = { ClapperIcon(captionBrush), label },
                }
                : label,
        };
    }

    /// <summary>A control a controller can press, sized for a hand in a headset.</summary>
    private Control Press(string caption, OverlayTarget target)
    {
        var label = Text(caption, T.Density.TextBase, T.TextBrush, FontWeight.SemiBold);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.HorizontalAlignment = HorizontalAlignment.Center;

        return new Border
        {
            Tag = target,
            Background = T.Surface2Brush,
            BorderBrush = T.Border2Brush,
            BorderThickness = new Thickness(T.Density.Hairline),
            CornerRadius = T.CornerRadius,
            MinWidth = 140,
            MinHeight = T.Density.RowHeight,
            Padding = new Thickness(16, 8),
            Child = label,
        };
    }

    private TextBlock Text(
        string content,
        double size,
        IBrush brush,
        FontWeight weight = FontWeight.Normal) => new()
        {
            Text = content,
            FontSize = size,
            FontFamily = new FontFamily(DesignTokens.FontFamily),
            FontWeight = weight,
            Foreground = brush,

            // Names are arbitrary user-controlled text. Clipping to one line means a name made of
            // newlines cannot push the rest of the panel out of the headset's view.
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };

    private Control Dock(Control control, Dock side)
    {
        DockPanel.SetDock(control, side);
        return control;
    }
}
