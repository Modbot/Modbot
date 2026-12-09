using Modbot.Companion.Presentation;

namespace Modbot.Companion.Tests.Presentation;

/// <summary>
/// The one setting the client has: where "Pair with a server" sends the browser. A bad settings
/// file must never stop the client, and must never point the button at an insecure page.
/// </summary>
public class CompanionSettingsTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "modbot-settings-tests", Guid.NewGuid().ToString("n"));

    private string Path_ => Path.Combine(_directory, "settings.json");

    /// <summary>So a Modbot Cloud variable set on the machine running the tests changes nothing here.</summary>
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
        File.WriteAllText(Path_, json);
    }

    [Fact]
    public void TheDefaultIsTheProjectsPairingPage()
    {
        Assert.Equal(new Uri("https://my.modbot.co/go?redir=/pair"), CompanionSettings.Load(Path_, NoEnvironment).PairingPage);
        Assert.Equal(CompanionSettings.Default, CompanionSettings.Load(Path_, NoEnvironment));
    }

    [Fact]
    public void SendingHealthIsOnUntilTheModeratorTurnsItOff()
    {
        Assert.True(CompanionSettings.Load(Path_, NoEnvironment).SendHealth);

        Write("""{ "sendHealth": false }""");
        Assert.False(CompanionSettings.Load(Path_, NoEnvironment).SendHealth);

        Write("""{ "somethingElse": 1 }""");
        Assert.True(CompanionSettings.Load(Path_, NoEnvironment).SendHealth);
    }

    [Fact]
    public void TheHealthSwitchIsSavedWithoutLosingTheRestOfTheFile()
    {
        Write("""{ "pairingPage": "https://modbot.example/pair" }""");

        Assert.True(CompanionSettings.SaveSwitch(Path_, CompanionSettings.SendHealthField, false));

        var read = CompanionSettings.Load(Path_, NoEnvironment);
        Assert.False(read.SendHealth);
        Assert.Equal(new Uri("https://modbot.example/pair"), read.PairingPage);
    }

    [Fact]
    public void AGroupCanPointTheButtonAtItsOwnServer()
    {
        Write("""{ "pairingPage": "https://modbot.example/pair" }""");

        Assert.Equal(new Uri("https://modbot.example/pair"), CompanionSettings.Load(Path_, NoEnvironment).PairingPage);
    }

    [Fact]
    public void ATesterCanPointItAtThisMachine()
    {
        Write("""{ "pairingPage": "http://localhost:5173/pair" }""");

        Assert.Equal(new Uri("http://localhost:5173/pair"), CompanionSettings.Load(Path_, NoEnvironment).PairingPage);
    }

    [Theory]
    [InlineData("""{ "pairingPage": "http://modbot.example/pair" }""")]
    [InlineData("""{ "pairingPage": "not an address" }""")]
    [InlineData("""{ "pairingPage": "" }""")]
    [InlineData("""{ "somethingElse": 1 }""")]
    public void AnythingElseFallsBackToTheDefaultRatherThanFailing(string json)
    {
        // An insecure page would hand the moderator's sign-in to whoever is on the network, so it
        // is treated the same as a typo: ignored, and the default used.
        Write(json);

        // Every field takes its default except two. A file that exists and does not mention the
        // notification overlay on a monitor belongs to somebody who was running Modbot before it
        // existed, and a window over their screen is not something to switch on for them. One
        // that does not say which colours is from before Modbot's were the default, and gets
        // VRChat's.
        var expected = CompanionSettings.Default with
        {
            DesktopNotifyOverlay = SharedOverlaySettings.Default.Feed(DesktopNotifySettings.NotAskedFor),
            VRChatColours = true,
        };

        Assert.Equal(expected, CompanionSettings.Load(Path_, NoEnvironment));
    }

    /// <summary>
    /// A file nothing can be read out of is the same as no file in everything but the colours: it
    /// is there, so it gets VRChat's.
    /// </summary>
    /// <remarks>
    /// The notification overlay's rule above asks whether somebody has settings already, and a
    /// file that will not parse cannot answer that. It is also not a lasting state -- the client
    /// refuses to overwrite a file it could not read, so a person fixes it or deletes it.
    /// </remarks>
    [Theory]
    [InlineData("""{ this is not json""")]
    [InlineData("")]
    public void AFileThatCannotBeReadIsTheSameAsNoFileButForTheColours(string json)
    {
        Write(json);

        var expected = CompanionSettings.Default with { VRChatColours = true };

        Assert.Equal(expected, CompanionSettings.Load(Path_, NoEnvironment));
    }

    [Fact]
    public void TheLogFolderIsUnsetUntilSomebodyNamesOne()
    {
        Assert.Null(CompanionSettings.Load(Path_, NoEnvironment).VRChatLogFolder);

        Write("""{ "vrchatLogFolder": "  /games/vrchat/logs  " }""");
        Assert.Equal("/games/vrchat/logs", CompanionSettings.Load(Path_, NoEnvironment).VRChatLogFolder);

        Write("""{ "vrchatLogFolder": "   " }""");
        Assert.Null(CompanionSettings.Load(Path_, NoEnvironment).VRChatLogFolder);
    }

    /// <summary>Saving the folder keeps every other field, and clearing it removes the field rather than writing "".</summary>
    [Fact]
    public void SavingTheLogFolderKeepsTheRestOfTheFileAndClearingRemovesIt()
    {
        Write("""{ "pairingPage": "https://cats.example/pair", "checkForUpdates": false }""");

        Assert.True(CompanionSettings.SaveText(Path_, CompanionSettings.VRChatLogFolderField, "/games/vrchat/logs"));

        var saved = CompanionSettings.Load(Path_, NoEnvironment);
        Assert.Equal("/games/vrchat/logs", saved.VRChatLogFolder);
        Assert.Equal(new Uri("https://cats.example/pair"), saved.PairingPage);
        Assert.False(saved.CheckForUpdates);

        Assert.True(CompanionSettings.SaveText(Path_, CompanionSettings.VRChatLogFolderField, " "));
        Assert.Null(CompanionSettings.Load(Path_, NoEnvironment).VRChatLogFolder);
        Assert.DoesNotContain("vrchatLogFolder", File.ReadAllText(Path_));
    }

    [Fact]
    public void UpdateChecksAreOnUnlessTheFileSaysOtherwise()
    {
        // M3 9.2: a tool that is genuinely self-hostable must let a group pin a version and never
        // have the client call out on its own. Off is a deliberate word in the file, never a
        // default and never the result of a typo.
        Assert.True(CompanionSettings.Load(Path_, NoEnvironment).CheckForUpdates);

        Write("""{ "checkForUpdates": false }""");
        Assert.False(CompanionSettings.Load(Path_, NoEnvironment).CheckForUpdates);

        Write("""{ "checkForUpdates": "no" }""");
        Assert.True(CompanionSettings.Load(Path_, NoEnvironment).CheckForUpdates);
    }

    [Fact]
    public void TurningUpdatesOffDoesNotDisturbThePairingPage()
    {
        Write("""{ "pairingPage": "https://modbot.example/pair", "checkForUpdates": false }""");

        var settings = CompanionSettings.Load(Path_, NoEnvironment);

        Assert.Equal(new Uri("https://modbot.example/pair"), settings.PairingPage);
        Assert.False(settings.CheckForUpdates);
    }

    [Fact]
    public void ThePanelIsWhereItWasLeftAndNeverOutOfBounds()
    {
        Write("""{ "pairingPage": "https://modbot.example/pair", "overlay": { "anchor": "world", "offset": { "x": 1, "y": 2, "z": -3 }, "width": 9, "opacity": "0.5" } }""");

        var placement = CompanionSettings.Load(Path_, NoEnvironment).Overlay;

        Assert.Equal(Modbot.Companion.Overlay.OverlayAnchor.World, placement.Anchor);
        Assert.Equal(new Modbot.Companion.Overlay.OverlayPose(1, 2, -3), placement.Offset);
        Assert.Equal(Modbot.Companion.Overlay.OverlayPlacement.MaxWidth, placement.Width);
        Assert.Equal(0.5f, placement.Opacity);
        Assert.Equal(0f, placement.Curve);
    }

    [Fact]
    public void AMissingOrBrokenOverlayObjectIsTheMainPanelsDefaultPlacement()
    {
        Write("""{ "overlay": "sideways" }""");

        var untouched = SharedOverlaySettings.Default.Feed(Modbot.Companion.Overlay.OverlayPlacement.MainPanelDefault);
        Assert.Equal(untouched, CompanionSettings.Load(Path_, NoEnvironment).Overlay);
        Assert.Equal(untouched, CompanionSettings.Default.Overlay);

        // The main panel starts in the desktop window's portrait shape; the everyday default stays square.
        Assert.Equal(Modbot.Companion.Overlay.OverlayPlacement.MainPanelTall, Modbot.Companion.Overlay.OverlayPlacement.MainPanelDefault.Tall);
        Assert.Equal(1f, Modbot.Companion.Overlay.OverlayPlacement.Default.Tall);
    }

    [Fact]
    public void SavingThePlacementKeepsEveryOtherField()
    {
        Write("""{ "pairingPage": "https://modbot.example/pair", "checkForUpdates": false }""");
        var placement = new Modbot.Companion.Overlay.OverlayPlacement(
            Modbot.Companion.Overlay.OverlayAnchor.LeftHand, new Modbot.Companion.Overlay.OverlayPose(0.1f, 0.2f, -0.3f, 0, 0.7071068f, 0, 0.7071068f), 0.6f, 0.8f, 0.2f);

        Assert.True(CompanionSettings.SaveOverlay(Path_, placement));

        var loaded = CompanionSettings.Load(Path_, NoEnvironment);
        Assert.Equal(new Uri("https://modbot.example/pair"), loaded.PairingPage);
        Assert.False(loaded.CheckForUpdates);
        // The opacity is shared and not saved with the panel.
        Assert.Equal(SharedOverlaySettings.Default.Feed(placement), loaded.Overlay);
    }

    [Fact]
    public void TheOverlayIsOnUnlessTheFileSaysOtherwise()
    {
        // It shipped on before there was a switch, and it stays on: turning it off is the new
        // choice, not the new default. Off has to be a deliberate word in the file.
        Assert.True(CompanionSettings.Load(Path_, NoEnvironment).OverlayOn);
        Assert.True(CompanionSettings.Default.OverlayOn);

        Write("""{ "overlayOn": false }""");
        Assert.False(CompanionSettings.Load(Path_, NoEnvironment).OverlayOn);

        Write("""{ "overlayOn": "no" }""");
        Assert.True(CompanionSettings.Load(Path_, NoEnvironment).OverlayOn);
    }

    [Fact]
    public void TurningTheOverlayOffIsRememberedAndKeepsEveryOtherField()
    {
        // The point of saving it: a moderator who does not want a panel should not be handed one
        // again at the next start, or by the next update -- the file is in their own profile and
        // an update replaces only the program.
        Write("""{ "pairingPage": "https://modbot.example/pair", "checkForUpdates": false }""");

        Assert.True(CompanionSettings.SaveSwitch(Path_, CompanionSettings.OverlayOnField, false));

        var loaded = CompanionSettings.Load(Path_, NoEnvironment);
        Assert.False(loaded.OverlayOn);
        Assert.Equal(new Uri("https://modbot.example/pair"), loaded.PairingPage);
        Assert.False(loaded.CheckForUpdates);

        Assert.True(CompanionSettings.SaveSwitch(Path_, CompanionSettings.OverlayOnField, true));
        Assert.True(CompanionSettings.Load(Path_, NoEnvironment).OverlayOn);
    }

    [Fact]
    public void ANewInstallGetsModbotsColoursAndKeepsThem()
    {
        var pairings = Path.Combine(_directory, "pairings.json");

        var first = CompanionSettings.LoadAtStart(Path_, pairings, NoEnvironment);
        Assert.False(first.VRChatColours);
        Assert.True(first.DesktopNotifyOverlay.On);

        // Pairing and saving another setting later change neither.
        File.WriteAllText(pairings, "{}");
        Assert.True(CompanionSettings.SaveSwitch(Path_, CompanionSettings.OverlayOnField, false));

        var next = CompanionSettings.LoadAtStart(Path_, pairings, NoEnvironment);
        Assert.False(next.VRChatColours);
        Assert.True(next.DesktopNotifyOverlay.On);
    }

    [Fact]
    public void APairedInstallWithNoSettingsFileKeepsVRChatsColours()
    {
        var pairings = Path.Combine(_directory, "pairings.json");
        Directory.CreateDirectory(_directory);
        File.WriteAllText(pairings, "{}");

        Assert.True(CompanionSettings.LoadAtStart(Path_, pairings, NoEnvironment).VRChatColours);

        var next = CompanionSettings.LoadAtStart(Path_, pairings, NoEnvironment);
        Assert.True(next.VRChatColours);
        Assert.True(next.DesktopNotifyOverlay.On);
    }

    [Theory]
    [InlineData("""{ "checkForUpdates": false }""", true)]
    [InlineData("""{ "checkForUpdates": false, "overlayVRChatLook": true }""", true)]
    [InlineData("""{ "checkForUpdates": false, "overlayVRChatLook": false }""", false)]
    [InlineData("""{ "checkForUpdates": false, "overlayVRChatLook": true, "vrchatColours": false }""", false)]
    public void ASettingsFileFromBeforeKeepsItsColoursUnderTheNewName(string file, bool vrchat)
    {
        var pairings = Path.Combine(_directory, "pairings.json");
        Write(file);

        Assert.Equal(vrchat, CompanionSettings.LoadAtStart(Path_, pairings, NoEnvironment).VRChatColours);

        var next = CompanionSettings.Load(Path_, NoEnvironment);
        Assert.Equal(vrchat, next.VRChatColours);
        Assert.False(next.CheckForUpdates);
        Assert.Contains("\"vrchatColours\"", File.ReadAllText(Path_), StringComparison.Ordinal);
    }

    [Fact]
    public void ASettingsFileThatCannotBeReadIsLeftAlone()
    {
        Write("{ not json");

        Assert.True(CompanionSettings.LoadAtStart(Path_, Path.Combine(_directory, "pairings.json"), NoEnvironment).VRChatColours);
        Assert.Equal("{ not json", File.ReadAllText(Path_));
    }

    [Fact]
    public void ASettingsFileWithAKeyWrittenTwiceDoesNotStopTheStartAndIsLeftAlone()
    {
        const string file = """{ "checkForUpdates": true, "checkForUpdates": false }""";
        Write(file);

        var settings = CompanionSettings.LoadAtStart(Path_, Path.Combine(_directory, "pairings.json"), NoEnvironment);

        Assert.True(settings.VRChatColours);
        Assert.False(CompanionSettings.SaveSwitch(Path_, CompanionSettings.VRChatColoursField, false));
        Assert.Equal(file, File.ReadAllText(Path_));
    }

    [Fact]
    public void TheColoursChoiceIsSaved()
    {
        Write("""{ "vrchatColours": false }""");

        Assert.True(CompanionSettings.SaveSwitch(Path_, CompanionSettings.VRChatColoursField, true));
        Assert.True(CompanionSettings.Load(Path_, NoEnvironment).VRChatColours);

        Assert.True(CompanionSettings.SaveSwitch(Path_, CompanionSettings.VRChatColoursField, false));
        Assert.False(CompanionSettings.Load(Path_, NoEnvironment).VRChatColours);
    }

    [Fact]
    public void MovingThePanelDoesNotTurnTheSwitchBackOn()
    {
        // Why the switch is its own field rather than a member of the overlay object: that object
        // is rewritten whole every time a controller moves the panel, and a switch inside it would
        // be lost in one of those writes.
        Assert.True(CompanionSettings.SaveSwitch(Path_, CompanionSettings.OverlayOnField, false));
        Assert.True(CompanionSettings.SaveOverlay(Path_, Modbot.Companion.Overlay.OverlayPlacement.Default));

        Assert.False(CompanionSettings.Load(Path_, NoEnvironment).OverlayOn);
    }

    [Fact]
    public void TheEventsFiltersAreReadFromTheFile()
    {
        Write("""{ "eventsFilters": ["kind:is:joined,left", "not a chip", "text:contains:rin"] }""");

        var loaded = CompanionSettings.Load(Path_, NoEnvironment);

        Assert.Equal(["kind:is:joined,left", "text:contains:rin"], loaded.EventsFilters.Encode());
    }

    [Theory]
    [InlineData("""{ "eventsFilters": "kind:is:joined" }""")]
    [InlineData("""{ "eventsFilters": 3 }""")]
    [InlineData("""{ }""")]
    public void MissingOrBrokenEventsFiltersMeanNone(string json)
    {
        Write(json);

        Assert.Equal(EventFilterSet.Empty, CompanionSettings.Load(Path_, NoEnvironment).EventsFilters);
    }

    [Fact]
    public void SavingTheEventsFiltersKeepsEveryOtherFieldAndNoneRemovesTheField()
    {
        Write("""{ "pairingPage": "https://modbot.example/pair", "checkForUpdates": false }""");
        var filters = EventFilterSet.Parse(["kind:is:joined", "group:is:Cat%20Caf%C3%A9"]);

        Assert.True(CompanionSettings.SaveEventsFilters(Path_, filters));

        var loaded = CompanionSettings.Load(Path_, NoEnvironment);
        Assert.Equal(new Uri("https://modbot.example/pair"), loaded.PairingPage);
        Assert.False(loaded.CheckForUpdates);
        Assert.Equal(filters, loaded.EventsFilters);
        Assert.Contains("\"eventsFilters\"", File.ReadAllText(Path_), StringComparison.Ordinal);

        Assert.True(CompanionSettings.SaveEventsFilters(Path_, EventFilterSet.Empty));
        Assert.DoesNotContain("eventsFilters", File.ReadAllText(Path_), StringComparison.Ordinal);
        Assert.False(CompanionSettings.Load(Path_, NoEnvironment).CheckForUpdates);
    }

    [Theory]
    [InlineData("""{ "pairingPage": "https://modbot.example/pair" }""")]
    [InlineData("{}")]
    public void AFileWithoutCloseToTrayReadsAsOn(string json)
    {
        Write(json);

        Assert.True(CompanionSettings.Load(Path_, NoEnvironment).CloseToTray);
    }

    [Fact]
    public void AMissingFileReadsCloseToTrayAsOn()
        => Assert.True(CompanionSettings.Load(Path_, NoEnvironment).CloseToTray);

    [Fact]
    public void CloseToTrayIsSavedAndReadBackWithEveryOtherFieldKept()
    {
        Write("""{ "pairingPage": "https://modbot.example/pair", "checkForUpdates": false }""");

        Assert.True(CompanionSettings.SaveSwitch(Path_, CompanionSettings.CloseToTrayField, false));

        var off = CompanionSettings.Load(Path_, NoEnvironment);
        Assert.False(off.CloseToTray);
        Assert.False(off.CheckForUpdates);
        Assert.Equal(new Uri("https://modbot.example/pair"), off.PairingPage);

        Assert.True(CompanionSettings.SaveSwitch(Path_, CompanionSettings.CloseToTrayField, true));
        Assert.True(CompanionSettings.Load(Path_, NoEnvironment).CloseToTray);
    }

    [Theory]
    [InlineData("""{ "pairingPage": "https://modbot.example/pair" }""")]
    [InlineData("{}")]
    public void AFileWithoutDebugPageReadsAsOff(string json)
    {
        Write(json);

        Assert.False(CompanionSettings.Load(Path_, NoEnvironment).DebugPage);
    }

    [Fact]
    public void AMissingFileReadsDebugPageAsOff()
        => Assert.False(CompanionSettings.Load(Path_, NoEnvironment).DebugPage);

    [Fact]
    public void DebugPageIsSavedAndReadBackWithEveryOtherFieldKept()
    {
        Write("""{ "pairingPage": "https://modbot.example/pair", "checkForUpdates": false }""");

        Assert.True(CompanionSettings.SaveSwitch(Path_, CompanionSettings.DebugPageField, true));

        var on = CompanionSettings.Load(Path_, NoEnvironment);
        Assert.True(on.DebugPage);
        Assert.False(on.CheckForUpdates);
        Assert.Equal(new Uri("https://modbot.example/pair"), on.PairingPage);

        Assert.True(CompanionSettings.SaveSwitch(Path_, CompanionSettings.DebugPageField, false));
        Assert.False(CompanionSettings.Load(Path_, NoEnvironment).DebugPage);
    }

    [Theory]
    [InlineData("""{ "pairingPage": "https://modbot.example/pair" }""")]
    [InlineData("{}")]
    [InlineData("""{ "rejoinAutomatically": null }""")]
    [InlineData("""{ "rejoinAutomatically": "yes please" }""")]
    public void AFileWithoutRejoinAutomaticallyReadsAsOff(string json)
    {
        Write(json);

        Assert.False(CompanionSettings.Load(Path_, NoEnvironment).RejoinAutomatically);
    }

    [Fact]
    public void AMissingFileReadsRejoinAutomaticallyAsOff()
        => Assert.False(CompanionSettings.Load(Path_, NoEnvironment).RejoinAutomatically);

    [Fact]
    public void RejoinAutomaticallyIsSavedAndReadBackWithEveryOtherFieldKept()
    {
        Write("""{ "pairingPage": "https://modbot.example/pair", "checkForUpdates": false }""");

        Assert.True(CompanionSettings.SaveSwitch(Path_, CompanionSettings.RejoinAutomaticallyField, true));

        var on = CompanionSettings.Load(Path_, NoEnvironment);
        Assert.True(on.RejoinAutomatically);
        Assert.False(on.CheckForUpdates);
        Assert.Equal(new Uri("https://modbot.example/pair"), on.PairingPage);

        Assert.True(CompanionSettings.SaveSwitch(Path_, CompanionSettings.RejoinAutomaticallyField, false));
        Assert.False(CompanionSettings.Load(Path_, NoEnvironment).RejoinAutomatically);
    }

    [Fact]
    public void ThePassOfTheTestClip_IsSavedAndReadBack_WithEveryOtherFieldKept()
    {
        Write("""{ "pairingPage": "https://modbot.example/pair", "checkForUpdates": false }""");
        var passedAt = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

        Assert.Null(CompanionSettings.LoadClipTestPassed(Path_));
        Assert.True(CompanionSettings.SaveClipTestPassed(Path_, passedAt));

        Assert.Equal(passedAt, CompanionSettings.LoadClipTestPassed(Path_));
        var settings = CompanionSettings.Load(Path_, NoEnvironment);
        Assert.False(settings.CheckForUpdates);
        Assert.Equal(new Uri("https://modbot.example/pair"), settings.PairingPage);

        Assert.True(CompanionSettings.SaveClipTestPassed(Path_, null));
        Assert.Null(CompanionSettings.LoadClipTestPassed(Path_));
    }

    [Fact]
    public void TheTakesAlreadyShown_AreSavedAndReadBack_KeepingTheNewest()
    {
        Assert.Empty(CompanionSettings.LoadSeenTakes(Path_));

        var ids = Enumerable.Range(0, CompanionSettings.KeepSeenTakes + 5).Select(i => $"take-{i}").ToList();
        Assert.True(CompanionSettings.SaveSeenTakes(Path_, ids));

        var back = CompanionSettings.LoadSeenTakes(Path_);
        Assert.Equal(CompanionSettings.KeepSeenTakes, back.Count);
        Assert.Equal("take-5", back[0]);
        Assert.Equal($"take-{CompanionSettings.KeepSeenTakes + 4}", back[^1]);
    }

    [Fact]
    public void AFileThatCannotBeRead_GivesNoPassAndNoTakes()
    {
        Write("not json");

        Assert.Null(CompanionSettings.LoadClipTestPassed(Path_));
        Assert.Empty(CompanionSettings.LoadSeenTakes(Path_));
    }
}
