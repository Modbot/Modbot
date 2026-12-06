using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;
using Modbot.Overlay.Views;

namespace Modbot.UiBoard;

/// <summary>The two colour sets every surface is drawn in: Modbot colours, and VRChat colours from a made-up palette.</summary>
internal static class Looks
{
    /// <summary>The user's Thy Kingdom palette, as VRChat stores it.</summary>
    private static readonly VRChatPalette SamplePalette = new(
        Highlights: Hex("#C53B48"),
        Icons: Hex("#F66229"),
        Buttons: Hex("#934226"),
        Backgrounds: Hex("#67171E"),
        Text: Hex("#FFE07B"),
        Subtext: Hex("#D86049"));

    public static OverlayLook Headset => OverlayLook.Headset;

    /// <summary>VRChat's colours as the desktop windows take them.</summary>
    public static OverlayColours VRChatColours { get; } =
        OverlayColours.From(SamplePalette) ?? throw new InvalidOperationException("The sample palette was refused as unreadable.");

    /// <summary>VRChat colours, the way the screens drawn here take them, on the desktop and in the headset.</summary>
    public static OverlayLook VRChat { get; } = OverlayLook.FromColours(VRChatColours);

    private static PaletteColour Hex(string text)
        => PaletteColour.TryParse(text, out var colour) ? colour : throw new FormatException(text);
}

/// <summary>Draws a laid-out control tree into a picture, the way the overlay's own tests do.</summary>
internal static class Drawing
{
    /// <summary>The colour behind every picture: a dark, flat stand-in for the world behind a panel.</summary>
    private static readonly IBrush Backdrop = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));

    /// <summary>Lays <paramref name="root"/> out at a fixed size over the backdrop and draws it.</summary>
    public static RenderTargetBitmap Draw(Control root, double width, double height)
    {
        var stage = new Border { Background = Backdrop, Child = root };
        var target = new RenderTargetBitmap(new PixelSize((int)width, (int)height), new Vector(96, 96));

        stage.Measure(new Size(width, height));
        stage.Arrange(new Rect(0, 0, width, height));
        target.Render(stage);
        return target;
    }

    /// <summary>
    /// Draws a window that is up as it is on screen, then closes it. Its ground is see-through, so it
    /// goes over the backdrop like the others.
    /// </summary>
    public static RenderTargetBitmap OfWindow(Window window)
        => OfWindowPart(window, _ => null);

    /// <summary>
    /// Draws a window that is up, then closes it, keeping only the rectangle <paramref name="part"/>
    /// names (found while the window is still up). A null rectangle keeps the whole window.
    /// </summary>
    public static RenderTargetBitmap OfWindowPart(Window window, Func<Window, Rect?> part)
    {
        try
        {
            Dispatcher.UIThread.RunJobs();
            var keep = part(window);
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The window drew no picture.");

            var left = keep is { } k ? (int)Math.Floor(k.X) : 0;
            var top = keep is { } t ? (int)Math.Floor(t.Y) : 0;
            var width = keep is { } w ? (int)Math.Ceiling(w.Width) : frame.PixelSize.Width;
            var height = keep is { } h ? (int)Math.Ceiling(h.Height) : frame.PixelSize.Height;
            return Cut(frame, left, top, width, height);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>How dark a page goes behind a window that holds it up.</summary>
    private static readonly IBrush Dim = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0));

    /// <summary>
    /// Draws a window the page opens over the page it opens from, then closes both: the page, a dim layer when the window is
    /// <paramref name="modal"/>, and the window's own picture where it opened. The offscreen platform places a window that
    /// centres on its owner as the screen would, so there is no offset of our own. No title bar is drawn.
    /// </summary>
    public static RenderTargetBitmap Over(Window page, Func<Window> open, bool modal)
    {
        Window? window = null;

        try
        {
            // Opened in here, so the page is closed even when the window cannot be built.
            window = open();
            window.Show(page);
            Dispatcher.UIThread.RunJobs();
            using var under = page.CaptureRenderedFrame() ?? throw new InvalidOperationException("The page drew no picture.");
            using var over = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The window over the page drew no picture.");

            var size = under.PixelSize;
            var at = window.Position - page.Position;
            var top = Whole(over);
            var canvas = new Canvas { Children = { Whole(under) } };

            if (modal)
                canvas.Children.Add(new Border { Width = size.Width, Height = size.Height, Background = Dim });

            Canvas.SetLeft(top, at.X);
            Canvas.SetTop(top, at.Y);
            canvas.Children.Add(top);

            return Draw(canvas, size.Width, size.Height);
        }
        finally
        {
            window?.Close();
            page.Close();
        }
    }

    /// <summary>A picture at its own size, for a canvas.</summary>
    private static Image Whole(Bitmap source)
        => new() { Source = source, Width = source.PixelSize.Width, Height = source.PixelSize.Height, Stretch = Stretch.None };

    /// <summary>The rectangle of <paramref name="source"/>, as a picture of its own.</summary>
    private static RenderTargetBitmap Cut(Bitmap source, int left, int top, int width, int height)
    {
        var picture = Whole(source);

        Canvas.SetLeft(picture, -left);
        Canvas.SetTop(picture, -top);

        // A canvas keeps the picture at its own size, and the crop cuts what is outside the rectangle off.
        return Draw(new Canvas { ClipToBounds = true, Children = { picture } }, width, height);
    }

    /// <summary>
    /// Where the card named <paramref name="name"/> is in a whole-page picture, kept inside the picture's edges,
    /// and a hash of the pixels there, which stays the same when the card only moves.
    /// </summary>
    public static CardSpot Spot(Bitmap picture, string name, Rect area)
    {
        var left = Math.Clamp((int)Math.Floor(area.X), 0, picture.PixelSize.Width);
        var top = Math.Clamp((int)Math.Floor(area.Y), 0, picture.PixelSize.Height);
        var width = Math.Clamp((int)Math.Ceiling(area.Right), left, picture.PixelSize.Width) - left;
        var height = Math.Clamp((int)Math.Ceiling(area.Bottom), top, picture.PixelSize.Height) - top;
        var hash = "";

        // A card wholly below the picture has no pixels to hash.
        if (width > 0 && height > 0)
        {
            using var cut = Cut(picture, left, top, width, height);
            using var bytes = new MemoryStream();
            cut.Save(bytes);
            hash = Convert.ToHexString(SHA256.HashData(bytes.ToArray()))[..12];
        }

        return new CardSpot(name, left, top, width, height, hash);
    }

    /// <summary>
    /// A hash of <paramref name="picture"/> with the rectangle <paramref name="area"/> painted over, so a change inside it
    /// leaves the hash as it was. The picture's own size still counts.
    /// </summary>
    public static string HashWithout(Bitmap picture, Rect area)
    {
        var cover = new Border { Width = Math.Ceiling(area.Width), Height = Math.Ceiling(area.Height), Background = Brushes.Magenta };

        Canvas.SetLeft(cover, Math.Floor(area.X));
        Canvas.SetTop(cover, Math.Floor(area.Y));

        using var covered = Draw(new Canvas { ClipToBounds = true, Children = { Whole(picture), cover } }, picture.PixelSize.Width, picture.PixelSize.Height);
        using var bytes = new MemoryStream();
        covered.Save(bytes);
        return Convert.ToHexString(SHA256.HashData(bytes.ToArray()))[..12];
    }

    /// <summary>Draws <paramref name="root"/> as wide as asked and as tall as it needs, like a window that sizes to its content.</summary>
    public static RenderTargetBitmap DrawToContent(Control root, double width)
    {
        root.Measure(new Size(width, double.PositiveInfinity));
        return Draw(root, width, Math.Ceiling(root.DesiredSize.Height));
    }
}
