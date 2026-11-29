using System.Text.Json.Nodes;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.Tests.Presentation;

/// <summary>
/// What the headset and the desktop share, in <c>settings.json</c>: old files that saved each value
/// once for each surface load into one value, the headset's winning, and the fields the desktop
/// windows will need are read back as written.
/// </summary>
public class SharedOverlaySettingsTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "modbot-shared-overlay-tests", Guid.NewGuid().ToString("n"));

    private string SettingsPath => Path.Combine(_directory, "settings.json");

    private string PairingsPath => Path.Combine(_directory, "pairings.json");

    private static string? NoEnvironment(string name) => null;

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);

        GC.SuppressFinalize(this);
    }

    private void Write(string json)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(SettingsPath, json);
    }

    private (CompanionSettings Settings, List<string> Log) Start()
    {
        var log = new List<string>();
        var settings = CompanionSettings.LoadAtStart(SettingsPath, PairingsPath, NoEnvironment, log.Add);
        return (settings, log);
    }

    [Fact]
    public void WhereTheOldValuesDisagreeTheHeadsetsWinsAndTheLogSaysSo()
    {
        Write("""
            {
              "overlayButtonOn": false,
              "overlay": { "anchor": "head", "opacity": 0.5 },
              "notifyOverlay": { "on": true, "spot": "topleft", "seconds": 12, "opacity": 0.8 },
              "desktopOverlay": { "on": true, "shortcut": "mod+alt+m", "opacity": 70, "showButton": true },
              "desktopNotifyOverlay": { "on": true, "spot": "bottomright", "seconds": 4 },
              "checkForUpdates": false
            }
            """);

        var expected = new SharedOverlaySettings(false, 12f, 50, ScreenSpot.TopLeft);

        var (settings, log) = Start();

        Assert.Equal(expected, settings.SharedOverlay);
        Assert.Equal(4, log.Count);
        Assert.Contains(log, line => line.StartsWith("Show Modbot button", StringComparison.Ordinal) && line.Contains("kept the headset's off", StringComparison.Ordinal));
        Assert.Contains(log, line => line.StartsWith("Pop-up stays", StringComparison.Ordinal) && line.Contains("kept the headset's 12 s", StringComparison.Ordinal));
        Assert.Contains(log, line => line.StartsWith("Opacity", StringComparison.Ordinal) && line.Contains("kept the headset main panel's 50%", StringComparison.Ordinal));
        Assert.Contains(log, line => line.StartsWith("Where pop-ups appear", StringComparison.Ordinal) && line.Contains("kept the headset's ", StringComparison.Ordinal));

        // Both surfaces now have the shared values.
        Assert.False(settings.DesktopOverlay.ShowButton);
        Assert.Equal(50, settings.DesktopOverlay.Opacity);
        Assert.Equal(0.5f, settings.Overlay.Opacity);
        Assert.Equal(0.5f, settings.NotifyOverlay.Opacity);
        Assert.Equal(ScreenSpot.TopLeft, settings.DesktopNotifyOverlay.Spot);
        Assert.Equal(12f, settings.DesktopNotifyOverlay.Seconds);

        // The file is rewritten with one value each, the old places taken out and the rest kept.
        var root = JsonNode.Parse(File.ReadAllText(SettingsPath))!.AsObject();
        Assert.False(root.ContainsKey("overlayButtonOn"));
        Assert.False(root["overlay"]!.AsObject().ContainsKey("opacity"));
        Assert.False(root["desktopOverlay"]!.AsObject().ContainsKey("opacity"));
        Assert.False(root["desktopOverlay"]!.AsObject().ContainsKey("showButton"));

        foreach (var name in new[] { "spot", "seconds", "opacity" })
            Assert.False(root["notifyOverlay"]!.AsObject().ContainsKey(name));

        Assert.False(root["desktopNotifyOverlay"]!.AsObject().ContainsKey("spot"));
        Assert.False(root["desktopNotifyOverlay"]!.AsObject().ContainsKey("seconds"));
        Assert.False(settings.CheckForUpdates);

        var (next, again) = Start();
        Assert.Equal(expected, next.SharedOverlay);
        Assert.False(next.CheckForUpdates);
        Assert.Empty(again);
    }

    [Fact]
    public void TheHeadsetPopUpsOpacityIsUsedWhenTheMainPanelHasNone()
    {
        Write("""{ "notifyOverlay": { "opacity": 0.6 }, "desktopOverlay": { "opacity": 30 } }""");

        var (settings, log) = Start();

        Assert.Equal(60, settings.SharedOverlay.Opacity);
        var line = Assert.Single(log);
        Assert.Contains("kept the headset pop-ups' 60%", line, StringComparison.Ordinal);
    }

    [Fact]
    public void AValueSavedInOnlyOnePlaceIsUsed()
    {
        Write("""
            {
              "desktopOverlay": { "opacity": 40, "showButton": false },
              "desktopNotifyOverlay": { "on": true, "spot": "bottomleft", "seconds": 8 }
            }
            """);

        var (settings, log) = Start();

        Assert.Equal(new SharedOverlaySettings(false, 8f, 40, ScreenSpot.BottomLeft), settings.SharedOverlay);
        Assert.Empty(log);
        Assert.Equal(settings.SharedOverlay, CompanionSettings.Load(SettingsPath, NoEnvironment).SharedOverlay);
    }

    [Fact]
    public void AnUnreadableFileIsLeftAloneAndNothingIsLogged()
    {
        const string file = """{ "overlayButtonOn": false, """;
        Write(file);

        var (settings, log) = Start();

        Assert.Equal(SharedOverlaySettings.Default, settings.SharedOverlay);
        Assert.Empty(log);
        Assert.Equal(file, File.ReadAllText(SettingsPath));
        Assert.False(CompanionSettings.SaveSharedOverlay(SettingsPath, SharedOverlaySettings.Default));
        Assert.Equal(file, File.ReadAllText(SettingsPath));
    }

    [Fact]
    public void TheSharedValuesAreReadBackAsSaved()
    {
        var saved = new SharedOverlaySettings(false, 9f, 35, ScreenSpot.BottomMiddle);

        Assert.True(CompanionSettings.SaveSharedOverlay(SettingsPath, saved));

        Assert.Equal(saved, CompanionSettings.Load(SettingsPath, NoEnvironment).SharedOverlay);
    }

    [Fact]
    public void ChoosingASpotClearsAHandPlacedSpotOnBothSurfaces()
    {
        var placed = CompanionSettings.Default with
        {
            NotifyOverlay = CompanionSettings.Default.NotifyOverlay with { Placed = new OverlayPose(0.1f, 0.1f, -1f) },
            DesktopNotifyOverlay = CompanionSettings.Default.DesktopNotifyOverlay with { Placed = new DesktopPoint(10, 20) },
        };

        var moved = placed.WithPopUpSpot(placed.SharedOverlay.PopUpSpot);

        Assert.Null(moved.NotifyOverlay.Placed);
        Assert.Null(moved.DesktopNotifyOverlay.Placed);
        Assert.Equal(placed.SharedOverlay.PopUpSpot, moved.SharedOverlay.PopUpSpot);
    }

    [Fact]
    public void TheButtonPairsPlaceAndSwitchesAreReadBackAsSaved()
    {
        Assert.Equal(DesktopBubbleSettings.Default, CompanionSettings.Load(SettingsPath, NoEnvironment).DesktopBubble);

        var saved = new DesktopBubbleSettings(new DesktopPoint(-200, 900), Locked: true, ClickThrough: true);
        Assert.True(CompanionSettings.SaveDesktopBubble(SettingsPath, saved));

        Assert.Equal(saved, CompanionSettings.Load(SettingsPath, NoEnvironment).DesktopBubble);
    }

    [Fact]
    public void EachChatWindowsSwitchesAreReadBackAndOneWithNoneStartsFromTheMainWindows()
    {
        Assert.True(CompanionSettings.SaveDesktopOverlay(
            SettingsPath, DesktopOverlaySettings.Default with { Locked = true, ClickThrough = false }));

        var switches = ChatSpots<ChatSwitches>.None
            .With(1, new ChatSwitches(Locked: false, ClickThrough: true))
            .With(3, new ChatSwitches(Locked: false, ClickThrough: false));
        Assert.True(CompanionSettings.SaveDesktopChatSwitches(SettingsPath, switches));

        var loaded = CompanionSettings.Load(SettingsPath, NoEnvironment);

        Assert.Equal(new ChatSwitches(false, true), loaded.DesktopChatSwitchesFor(1));
        Assert.Equal(new ChatSwitches(false, false), loaded.DesktopChatSwitchesFor(3));
        Assert.Equal(new ChatSwitches(true, false), loaded.DesktopChatSwitchesFor(2));

        var changed = loaded.WithDesktopChatSwitches(2, new ChatSwitches(false, true));
        Assert.Equal(new ChatSwitches(false, true), changed.DesktopChatSwitchesFor(2));
    }
}
