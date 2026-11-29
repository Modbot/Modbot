using System.Text.Json.Nodes;

namespace Modbot.Companion.Presentation;

/// <summary>Where a hand left a window on a monitor: its left and top edge, in screen pixels.</summary>
/// <param name="Left">The window's left edge.</param>
/// <param name="Top">The window's top edge.</param>
public sealed record DesktopPoint(int Left, int Top)
{
    /// <summary>The <c>placed</c> object as it is written to the file.</summary>
    public JsonObject ToJson() => new()
    {
        ["left"] = (double)Left,
        ["top"] = (double)Top,
    };

    /// <summary>Reads a <c>placed</c> object. Null when there is none or either edge is unreadable: the window then takes its usual spot.</summary>
    public static DesktopPoint? FromJson(JsonNode? node)
        => node is JsonObject json && Number(json, "left") is { } left && Number(json, "top") is { } top
            ? new DesktopPoint(Pixel(left), Pixel(top))
            : null;

    private static int Pixel(double value) => (int)Math.Clamp(value, int.MinValue, int.MaxValue);

    private static double? Number(JsonObject json, string field)
        => json[field] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number)
            ? number
            : null;
}

/// <summary>
/// Modbot's button and Dictate's on a monitor, which move as one: where a hand left them and their
/// two switches. Saved as the <c>desktopBubble</c> object in <c>settings.json</c>
/// (<see cref="CompanionSettings.SaveDesktopBubble"/>).
/// </summary>
/// <param name="Placed">Where a hand left the pair, or null for the usual spot.</param>
/// <param name="Locked">The pair cannot be dragged.</param>
/// <param name="ClickThrough">Clicks go through to the game.</param>
public sealed record DesktopBubbleSettings(DesktopPoint? Placed = null, bool Locked = false, bool ClickThrough = false)
{
    public static DesktopBubbleSettings Default { get; } = new();

    /// <summary>The <c>desktopBubble</c> object as it is written to the file.</summary>
    public JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["locked"] = Locked,
            ["clickThrough"] = ClickThrough,
        };

        if (Placed is not null)
            json["placed"] = Placed.ToJson();

        return json;
    }

    /// <summary>Reads the <c>desktopBubble</c> object. Anything missing or unreadable takes its default.</summary>
    public static DesktopBubbleSettings FromJson(JsonNode? node)
        => node is JsonObject json
            ? new DesktopBubbleSettings(
                DesktopPoint.FromJson(json["placed"]),
                ChatSwitches.Flag(json, "locked"),
                ChatSwitches.Flag(json, "clickThrough"))
            : Default;
}

/// <summary>
/// One pop-up chat window's own lock and hand on a monitor, saved by the chat's number in the
/// <c>desktopChatSwitches</c> object (<see cref="CompanionSettings.SaveDesktopChatSwitches"/>).
/// </summary>
/// <param name="Locked">The window cannot be dragged.</param>
/// <param name="ClickThrough">Clicks go through to the game.</param>
public sealed record ChatSwitches(bool Locked = false, bool ClickThrough = false)
{
    /// <summary>One chat's switches as they are written to the file.</summary>
    public JsonObject ToJson() => new()
    {
        ["locked"] = Locked,
        ["clickThrough"] = ClickThrough,
    };

    /// <summary>Reads one chat's switches, or null when that is not an object.</summary>
    public static ChatSwitches? FromJson(JsonNode? node)
        => node is JsonObject json ? new ChatSwitches(Flag(json, "locked"), Flag(json, "clickThrough")) : null;

    internal static bool Flag(JsonObject json, string field)
        => json[field] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
}
