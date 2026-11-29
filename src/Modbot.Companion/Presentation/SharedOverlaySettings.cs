using System.Globalization;
using System.Text.Json.Nodes;
using Modbot.Companion.Overlay;

namespace Modbot.Companion.Presentation;

/// <summary>
/// What the headset and the monitor share: whether Modbot's button is shown, how long a pop-up
/// stays, how solid the panels are and where pop-ups appear. One saved value each, as
/// <c>showModbotButton</c>, <c>popUpSeconds</c>, <c>overlayOpacity</c> and <c>popUpSpot</c> in
/// <c>settings.json</c> (<see cref="CompanionSettings.SaveSharedOverlay"/>).
/// </summary>
/// <remarks>
/// <para>The settings of each surface still carry these values, because that is what each surface
/// draws from. They are copies: the <c>Feed</c> methods put the shared value into them
/// (<see cref="CompanionSettings.WithSharedOverlay"/>), and none of them is saved with a
/// surface.</para>
/// <para>A surface that asks for another value changes the shared one: <c>ChangedBy</c> says what
/// it asked for.</para>
/// </remarks>
/// <param name="ShowButton">Modbot's button, in the headset and on the desktop. The shortcuts work either way.</param>
/// <param name="PopUpSeconds">How long one pop-up stays.</param>
/// <param name="Opacity">How solid the main panel, the pop-ups and the chats are, from 10 to 100.</param>
/// <param name="PopUpSpot">Which of the six spots pop-ups appear in.</param>
public sealed record SharedOverlaySettings(
    bool ShowButton = true,
    float PopUpSeconds = SharedOverlaySettings.DefaultPopUpSeconds,
    int Opacity = SharedOverlaySettings.DefaultOpacity,
    ScreenSpot PopUpSpot = ScreenSpot.TopRight)
{
    public const float DefaultPopUpSeconds = NotifyOverlaySettings.DefaultSeconds;

    public const int DefaultOpacity = 90;

    public const int MinimumOpacity = 10;

    public const int MaximumOpacity = 100;

    public static SharedOverlaySettings Default { get; } = new();

    public static int ClampOpacity(int opacity) => Math.Clamp(opacity, MinimumOpacity, MaximumOpacity);

    public static float ClampSeconds(float seconds) => float.IsFinite(seconds)
        ? Math.Clamp(seconds, NotifyOverlaySettings.MinSeconds, NotifyOverlaySettings.MaxSeconds)
        : DefaultPopUpSeconds;

    /// <summary>The same settings with every number inside its bounds.</summary>
    public SharedOverlaySettings Clamped() => this with
    {
        PopUpSeconds = ClampSeconds(PopUpSeconds),
        Opacity = ClampOpacity(Opacity),
    };

    /// <summary>The opacity as the headset takes it, where 1 is solid.</summary>
    public float OpacityFraction => ClampOpacity(Opacity) / 100f;

    /// <summary>How long one pop-up stays.</summary>
    public TimeSpan Dwell => TimeSpan.FromSeconds(ClampSeconds(PopUpSeconds));

    /// <summary>The desktop overlay with the shared values in it.</summary>
    public DesktopOverlaySettings Feed(DesktopOverlaySettings desktop)
    {
        ArgumentNullException.ThrowIfNull(desktop);
        return desktop with { Opacity = ClampOpacity(Opacity), ShowButton = ShowButton };
    }

    /// <summary>
    /// The headset's pop-ups with the shared values in them. Where a hand put the panel is left
    /// alone, except that a saved place that is only the spot itself is taken off
    /// (<see cref="NotifyOverlaySettings.OnItsSpot"/>). Asked here because the spot is not saved with
    /// the panel, so this is where a loaded file first has both.
    /// </summary>
    public NotifyOverlaySettings Feed(NotifyOverlaySettings headset)
    {
        ArgumentNullException.ThrowIfNull(headset);
        var fed = headset with { Spot = PopUpSpot, Seconds = ClampSeconds(PopUpSeconds), Opacity = OpacityFraction };
        return fed.OnItsSpot();
    }

    /// <summary>The pop-ups on a monitor with the shared values in them.</summary>
    public DesktopNotifySettings Feed(DesktopNotifySettings desktop)
    {
        ArgumentNullException.ThrowIfNull(desktop);
        return desktop with { Spot = PopUpSpot, Seconds = ClampSeconds(PopUpSeconds) };
    }

    /// <summary>A headset panel's placement, the main one or a chat, at the shared opacity.</summary>
    public OverlayPlacement Feed(OverlayPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        return placement with { Opacity = OpacityFraction };
    }

    /// <summary>The shared values after the desktop overlay's settings went from one to the other.</summary>
    public SharedOverlaySettings ChangedBy(DesktopOverlaySettings before, DesktopOverlaySettings after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        return (this with
        {
            ShowButton = after.ShowButton != before.ShowButton ? after.ShowButton : ShowButton,
            Opacity = after.Opacity != before.Opacity ? after.Opacity : Opacity,
        }).Clamped();
    }

    /// <summary>The shared values after the headset pop-ups' settings went from one to the other.</summary>
    public SharedOverlaySettings ChangedBy(NotifyOverlaySettings before, NotifyOverlaySettings after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        return (this with
        {
            PopUpSpot = after.Spot != before.Spot ? after.Spot : PopUpSpot,
            PopUpSeconds = after.Seconds != before.Seconds ? after.Seconds : PopUpSeconds,
            Opacity = after.Opacity != before.Opacity ? Percent(after.Opacity) : Opacity,
        }).Clamped();
    }

    /// <summary>The shared values after the settings of the pop-ups on a monitor went from one to the other.</summary>
    public SharedOverlaySettings ChangedBy(DesktopNotifySettings before, DesktopNotifySettings after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        return (this with
        {
            PopUpSpot = after.Spot != before.Spot ? after.Spot : PopUpSpot,
            PopUpSeconds = after.Seconds != before.Seconds ? after.Seconds : PopUpSeconds,
        }).Clamped();
    }

    private static int Percent(float fraction)
        => float.IsFinite(fraction) ? (int)Math.Round(Math.Clamp(fraction, 0f, 1f) * 100f) : DefaultOpacity;

    /// <summary>
    /// The shared values out of the settings file. A value saved under its own name is used. Where
    /// there is none, it comes from the places that used to hold one each for the headset and the
    /// desktop: the headset's wins (for the opacity, the headset's main panel, then its pop-ups),
    /// and one saved in only one place is used as it is.
    /// </summary>
    /// <param name="saved">The values under their own names; null for each the file does not have.</param>
    /// <param name="old">The values in their old places.</param>
    /// <param name="notes">Gets one line for each value that was saved twice and differed, saying which won.</param>
    internal static SharedOverlaySettings Read(SavedValues saved, OldValues old, ICollection<string>? notes = null)
    {
        var show = saved.ShowButton ?? Pick(
            "Show Modbot button",
            notes,
            on => on ? "on" : "off",
            ("headset", old.HeadsetShowButton),
            ("desktop", old.DesktopShowButton));

        var seconds = saved.PopUpSeconds is { } savedSeconds
            ? ClampSeconds(savedSeconds)
            : Pick(
                "Pop-up stays",
                notes,
                value => string.Create(CultureInfo.InvariantCulture, $"{value:0.##} s"),
                ("headset", Seconds(old.HeadsetPopUps)),
                ("desktop", Seconds(old.DesktopPopUps)));

        var opacity = saved.Opacity is { } savedOpacity
            ? ClampOpacity(savedOpacity)
            : Pick(
                "Opacity",
                notes,
                value => $"{value}%",
                ("headset main panel", Solidness(old.HeadsetMainPanel)),
                ("headset pop-ups", Solidness(old.HeadsetPopUps)),
                ("desktop", old.DesktopOpacity is { } desktop ? ClampOpacity(desktop) : null));

        var spot = Spot(saved.PopUpSpot) ?? Pick(
            "Where pop-ups appear",
            notes,
            NotifyOverlaySettings.Name,
            ("headset", Spot(Text(old.HeadsetPopUps, "spot"))),
            ("desktop", Spot(Text(old.DesktopPopUps, "spot"))));

        return new SharedOverlaySettings(
            show ?? Default.ShowButton,
            seconds ?? Default.PopUpSeconds,
            opacity ?? Default.Opacity,
            spot ?? Default.PopUpSpot);
    }

    internal sealed record SavedValues(bool? ShowButton, float? PopUpSeconds, int? Opacity, string? PopUpSpot);

    internal sealed record OldValues(
        bool? HeadsetShowButton,
        bool? DesktopShowButton,
        JsonObject? HeadsetMainPanel,
        JsonObject? HeadsetPopUps,
        JsonObject? DesktopPopUps,
        int? DesktopOpacity);

    /// <summary>The first of the values that is there, with a note when a later one differs from it.</summary>
    private static T? Pick<T>(string name, ICollection<string>? notes, Func<T, string> say, params (string Where, T? Value)[] places)
        where T : struct
    {
        var there = places.Where(place => place.Value is not null).ToList();
        if (there.Count == 0)
            return null;

        var won = there[0];
        var lost = there.Skip(1).Where(place => !place.Value.Equals(won.Value)).ToList();

        if (lost.Count > 0)
        {
            notes?.Add(
                $"{name} was saved more than once: kept the {Owner(won.Where)} {say(won.Value!.Value)}, not "
                + string.Join(" or ", lost.Select(place => $"the {Owner(place.Where)} {say(place.Value!.Value)}")));
        }

        return won.Value;
    }

    private static string Owner(string where) => where.EndsWith('s') ? $"{where}'" : $"{where}'s";

    private static float? Seconds(JsonObject? json)
        => Number(json, "seconds") is { } seconds ? ClampSeconds(seconds) : null;

    private static int? Solidness(JsonObject? json)
        => Number(json, "opacity") is { } fraction ? ClampOpacity(Percent(fraction)) : null;

    private static ScreenSpot? Spot(string? text)
        => Enum.TryParse<ScreenSpot>(text, ignoreCase: true, out var spot) && Enum.IsDefined(spot) ? spot : null;

    private static string? Text(JsonObject? json, string field)
        => json?[field] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static float? Number(JsonObject? json, string field)
    {
        if (json?[field] is not JsonValue value)
            return null;

        if (value.TryGetValue<float>(out var number) && float.IsFinite(number))
            return number;

        return value.TryGetValue<string>(out var text)
            && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
            && float.IsFinite(number)
                ? number
                : null;
    }
}
