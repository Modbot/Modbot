using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Modbot.Companion.App;
using Modbot.Companion.Startup;

namespace Modbot.UiBoard;

/// <summary>
/// The small windows outside the main window: the notice by the clock, and the two things Windows draws for the app (the tray
/// menu with its tooltip, and the message boxes). Windows draws the last two itself, so the board has only stand-in cards for
/// them: the app's own words, in a card that says it is a stand-in.
/// </summary>
internal static partial class Surfaces
{
    /// <summary>The strip at the top of every stand-in card.</summary>
    private const string StandInLabel = "Stand-in: Windows draws this, not Modbot";

    /// <summary>
    /// Where the app's data folder is on the made-up PC, and so where the log is. The refused start's words name the real
    /// folder, so this is what <see cref="DataFolder.Choose"/> works from.
    /// </summary>
    private const string SampleAppData = @"C:\Users\Sample\AppData\Roaming";

    private static void AddWindows(Dictionary<string, Func<RenderTargetBitmap>> draws, Dictionary<string, Func<RenderTargetBitmap>> states)
    {
        draws["companion-tray-notice"] = () =>
        {
            // The window itself, shown where it is built. The static Show starts the timer that closes it, and the move to the
            // corner of the screen, which a picture has no use for.
            var notice = new TrayNoticeWindow(TrayNoticeWindow.MinimisedLine);
            notice.Show();
            return Drawing.OfWindow(notice);
        };

        draws["companion-tray-menu"] = () => TrayMenu("Modbot: reporting presence for your groups");
        states.Add("companion-tray-menu/tooltip/test", () => TrayMenu("Modbot (Test copy): reporting presence for your groups"));

        var problem = new InvalidOperationException("A made-up error");
        var logFolder = Path.Combine(SampleAppData, "Modbot", "logs");

        // CrashGuard.Report's own words for an error in something the app was doing, and for one it could not recover from.
        draws["companion-message-box"] = () =>
        {
            var (text, caption) = CrashGuard.BoxWords(problem, "opening bugs and feedback", fatal: false, logFolder);
            return MessageBox(caption, text, Icon.Warning);
        };

        states.Add("companion-message-box/box/fatal", () =>
        {
            var (text, caption) = CrashGuard.BoxWords(problem, "in the background", fatal: true, logFolder);
            return MessageBox(caption, text, Icon.Error);
        });

        // RefusedStart.Tell's box: the caption is "Modbot" and the words are DataFolder.Choose's, here for a test copy that was
        // pointed at the real folder.
        states.Add("companion-message-box/box/refused", () =>
        {
            var real = Path.Combine(SampleAppData, "Modbot");
            var refused = DataFolder.Choose(name => name == DataFolder.Variable ? real : null, SampleAppData).Refusal
                ?? throw new InvalidOperationException("A test copy pointed at the real folder was not refused.");
            return MessageBox("Modbot", refused, Icon.Error);
        });
    }

    private enum Icon
    {
        Warning,
        Error,
    }

    /// <summary>The menu the tray icon opens, under its tooltip, in a stand-in card. The words are the ones <c>InstallTray</c> gives it.</summary>
    private static RenderTargetBitmap TrayMenu(string tooltip)
    {
        var menu = new StackPanel
        {
            Children =
            {
                MenuRow("Open Modbot"),
                MenuRow(Issues.Label),
                MenuRow("Quit — stops reporting"),
            },
        };

        var tip = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x5A, 0x5A, 0x5A)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = Words(tooltip, Colors.White),
        };

        var menuCard = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x5A, 0x5A, 0x5A)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(0, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = menu,
        };

        return StandIn(new StackPanel { Spacing = 10, Children = { tip, menuCard } });
    }

    private static Control MenuRow(string text)
        => new Border { Padding = new Thickness(16, 7, 40, 7), Child = Words(text, Colors.White) };

    /// <summary>A box Windows opens with a title bar, the words, an icon and an OK button, in a stand-in card.</summary>
    private static RenderTargetBitmap MessageBox(string caption, string text, Icon icon)
    {
        var mark = icon == Icon.Error
            ? ("×", Color.FromRgb(0xC4, 0x2B, 0x1C))
            : ("!", Color.FromRgb(0xE8, 0xA2, 0x00));

        var body = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Margin = new Thickness(18, 18, 18, 14),
            Children =
            {
                new Border
                {
                    Width = 32,
                    Height = 32,
                    CornerRadius = new CornerRadius(16),
                    Background = new SolidColorBrush(mark.Item2),
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 0, 14, 0),
                    Child = new TextBlock
                    {
                        Text = mark.Item1,
                        Foreground = Brushes.White,
                        FontSize = 20,
                        FontWeight = FontWeight.Bold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
                new TextBlock
                {
                    [Grid.ColumnProperty] = 1,
                    Text = text,
                    Foreground = Brushes.Black,
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 440,
                },
            },
        };

        var ok = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xE1, 0xE1, 0xE1)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x0A, 0x64, 0xAD)),
            BorderThickness = new Thickness(1),
            MinWidth = 76,
            Padding = new Thickness(12, 4),
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 14, 0),
            Child = new TextBlock { Text = "OK", Foreground = Brushes.Black, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center },
        };

        var box = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x77, 0x77, 0x77)),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Children =
                {
                    new Border { Background = Brushes.White, Padding = new Thickness(10, 6), Child = Words(caption, Colors.Black) },
                    new Border { Background = Brushes.White, Child = body },
                    new Border { Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0)), Padding = new Thickness(0, 12), Child = ok },
                },
            },
        };

        return StandIn(box);
    }

    private static TextBlock Words(string text, Color colour)
        => new() { Text = text, Foreground = new SolidColorBrush(colour), FontSize = 13 };

    /// <summary>Puts <paramref name="card"/> under the stand-in strip and draws the pair as a window.</summary>
    private static RenderTargetBitmap StandIn(Control card)
    {
        var window = new Window
        {
            SystemDecorations = SystemDecorations.None,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A)),
            Content = new StackPanel
            {
                Spacing = 8,
                Margin = new Thickness(10),
                Children =
                {
                    new TextBlock { Text = StandInLabel, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD0, 0x60)), FontSize = 12 },
                    card,
                },
            },
        };

        window.Show();
        return Drawing.OfWindow(window);
    }
}
