using Avalonia.Controls;
using Avalonia.Media;

namespace Modbot.Overlay.Rendering;

/// <summary>
/// Draws the overlay when, and only when, what it shows has changed.
/// </summary>
/// <remarks>
/// <para><strong>Nothing here runs at headset frame rate, and that is the whole performance
/// argument.</strong> An OpenVR overlay texture is submitted once and re-projected by the
/// compositor every frame thereafter, at the headset's own rate, without the application being
/// involved. So the cost that matters is per <em>change</em>, not per frame: a roster row
/// appearing, an alert card arriving, a freshness label ticking over. Those happen a few times a
/// minute, not ninety times a second.</para>
/// <para><strong>This is what makes the offscreen readback affordable.</strong> M3 6.0.1 rejected
/// WPF partly because its only offscreen route is a CPU round trip "GPU to CPU to GPU every frame,
/// at 90 Hz". That premise does not hold for an overlay, and measurement puts a full
/// 1024×1024 frame at roughly 1.3 ms end to end. Avalonia is still the right choice for the
/// reasons that survive — one UI stack across the desktop window and the headset, a small resident
/// footprint beside a game using 8–12 GB, and no runtime to troubleshoot on a volunteer's machine
/// — but not because of a frame budget that was never spent.</para>
/// <para><strong>It shares a machine with VRChat.</strong> Redrawing on a timer regardless of
/// change would take cores and cache from a game that wants every one of both, in exchange for
/// nothing visible.</para>
/// </remarks>
public sealed class OverlayCompositor : IDisposable
{
    private readonly IFrameRenderer _renderer;
    private readonly IOverlaySurface _surface;

    private bool _dirty = true;

    // Where a frame is turned to straight alpha, when it is asked for: the renderer's own is premultiplied.
    private readonly bool _straightAlpha;
    private byte[]? _straight;

    /// <param name="straightAlpha">
    /// Whether the surface is given straight alpha, as a panel with a see-through ground is: its colour is
    /// then the same in SteamVR and in OpenXR. Otherwise the frame goes as drawn, premultiplied.
    /// </param>
    public OverlayCompositor(IFrameRenderer renderer, IOverlaySurface surface, bool straightAlpha = false)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(surface);

        if (renderer.Width != surface.Width || renderer.Height != surface.Height)
        {
            throw new ArgumentException(
                $"The renderer is {renderer.Width}×{renderer.Height} and the surface is "
                + $"{surface.Width}×{surface.Height}; a mismatch would upload a torn frame.",
                nameof(surface));
        }

        _renderer = renderer;
        _surface = surface;
        _straightAlpha = straightAlpha;
    }

    /// <summary>The texture the frames land in, for the runtime to be handed.</summary>
    public IOverlaySurface Surface => _surface;

    /// <summary>How many frames have actually been drawn. Zero is the healthy idle case.</summary>
    public int FramesDrawn { get; private set; }

    /// <summary>Whether the next <see cref="DrawIfChanged"/> will do any work.</summary>
    public bool IsDirty => _dirty;

    /// <summary>
    /// Marks the content as changed. Called by whatever produced the change — a new alert, a
    /// refreshed roster, a freshness label that has ticked — rather than discovered by polling.
    /// </summary>
    public void Invalidate() => _dirty = true;

    /// <summary>
    /// Renders and uploads if anything changed since the last call. Returns whether it did.
    /// </summary>
    public bool DrawIfChanged(Control root)
    {
        if (!_dirty)
            return false;

        // Words on a see-through ground are smoothed in grey. Smoothing by a screen's red, green and
        // blue stripes leaves solid black and coloured blocks around them there.
        if (_straightAlpha)
            RenderOptions.SetTextRenderingMode(root, TextRenderingMode.Antialias);

        var frame = _renderer.Render(root);
        _surface.Upload(_straightAlpha ? Straight(frame) : frame);
        _dirty = false;
        FramesDrawn++;
        return true;
    }

    // Every colour at every alpha, worked out once (64 KB), so a frame costs no division and alpha 0
    // is never divided by. The index is the alpha times 256 plus the premultiplied colour.
    private static readonly byte[] Unpremultiplied = UnpremultipliedTable();

    private static byte[] UnpremultipliedTable()
    {
        var table = new byte[256 * 256];

        // Alpha 0 stays all zeroes: there is no colour to get back.
        for (var alpha = 1; alpha < 256; alpha++)
        {
            for (var colour = 0; colour < 256; colour++)
                table[(alpha << 8) | colour] = (byte)Math.Min(255, ((colour * 255) + (alpha / 2)) / alpha);
        }

        return table;
    }

    /// <summary>The premultiplied BGRA frame in straight alpha. Only a frame that is about to be uploaded comes here.</summary>
    private ReadOnlySpan<byte> Straight(ReadOnlySpan<byte> premultiplied)
    {
        if (_straight is null || _straight.Length != premultiplied.Length)
            _straight = new byte[premultiplied.Length];

        premultiplied.CopyTo(_straight);
        var table = Unpremultiplied;

        for (var at = 0; at + 3 < _straight.Length; at += 4)
        {
            var alpha = _straight[at + 3];

            // A solid pixel is already both.
            if (alpha == 255)
                continue;

            var row = alpha << 8;
            _straight[at] = table[row | _straight[at]];
            _straight[at + 1] = table[row | _straight[at + 1]];
            _straight[at + 2] = table[row | _straight[at + 2]];
        }

        return _straight;
    }

    public void Dispose()
    {
        _surface.Dispose();
        _renderer.Dispose();
    }
}
