using System.Text.Json;
using Modbot.Overlay.OpenVr;
using Modbot.Overlay.Rendering;
using Modbot.Overlay.Tests.OpenVr.StandIn;

namespace Modbot.Overlay.Tests.OpenVr;

/// <summary>Putting Modbot in SteamVR's app list before the dashboard tab, against the stand-in.</summary>
[Collection(OpenVrCollection.Name)]
public class ApplicationListStandInTests
{
    private const string Program = @"C:\Modbot\Modbot.exe";

    private const string Key = "moe.bin.modbot";

    private const string Tab = "CreateDashboardOverlay " + OpenVrDashboardRuntime.DashboardKey;

    private const string TabAnswer = "CreateDashboardOverlay answered 0 (VROverlayError_None)";

    /// <summary>The calls that are about the app list and the tab, in the order they were made.</summary>
    private static string[] ListAndTab(StandInSteamVr steam)
        =>
        [
            .. steam.Calls.Where(call => call.Contains("Application", StringComparison.Ordinal)
                && !call.StartsWith("GetGenericInterface", StringComparison.Ordinal)
                || call == Tab),
        ];

    /// <summary>One tab that registers, against a stand-in SteamVR, with a data folder of its own.</summary>
    private static void WithTab(
        Action<StandInSteamVr> arrange,
        Action<StandInSteamVr, OpenVrSession, OpenVrDashboardRuntime, string> check,
        Func<string, string>? manifestFile = null)
    {
        var folder = Directory.CreateTempSubdirectory("modbot-app-").FullName;
        try
        {
            AvaloniaTestHost.Run(() =>
            {
                using var steam = new StandInSteamVr();
                steam.Attach();
                arrange(steam);

                var session = new OpenVrSession(steam);
                var manifest = manifestFile?.Invoke(folder) ?? Path.Combine(folder, "data", DashboardHost.AppManifestFile);
                using var runtime = new OpenVrDashboardRuntime(
                    1600, 1240, session, pictureFile: null, manifestFile: manifest, programFile: Program);

                check(steam, session, runtime, manifest);
                Assert.Equal(0, steam.UnexpectedCalls);
                Assert.Empty(steam.Problems);
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ModbotIsInTheListAndIdentifiedBeforeTheTabIsMade()
        => WithTab(
            _ => { },
            (steam, _, runtime, manifest) =>
            {
                Assert.Equal(OverlayRuntimeState.Running, runtime.Start().State);

                Assert.Equal(
                    [
                        $"IsApplicationInstalled {Key}",
                        $"AddApplicationManifest {manifest} temporary 0",
                        $"IdentifyApplication 0 {Key}",
                        Tab,
                    ],
                    ListAndTab(steam));
                Assert.Equal(
                    [
                        $"IsApplicationInstalled {Key} answered no",
                        "AddApplicationManifest answered 0 (VRApplicationError_None)",
                        "IdentifyApplication answered 0 (VRApplicationError_None)",
                        TabAnswer,
                    ],
                    runtime.TakeReport().Take(4));
                Assert.True(File.Exists(manifest));
            });

    [Fact]
    public void AnAppSteamVrAlreadyHasIsNotAddedAgainButItsFileIsWrittenAgain()
        => WithTab(
            steam => steam.ApplicationInstalled = true,
            (steam, _, runtime, manifest) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
                File.WriteAllText(manifest, "old");

                runtime.Start();

                Assert.Equal([$"IsApplicationInstalled {Key}", $"IdentifyApplication 0 {Key}", Tab], ListAndTab(steam));
                Assert.Contains(Key, File.ReadAllText(manifest), StringComparison.Ordinal);
            });

    [Fact]
    public void ARefusedRegistrationIsNamedAndTheTabAndPanelsStillCome()
        => WithTab(
            steam =>
            {
                steam.AddManifestError = 107;
                steam.IdentifyError = 104;
            },
            (steam, session, runtime, _) =>
            {
                Assert.Equal(OverlayRuntimeState.Running, runtime.Start().State);

                var report = runtime.TakeReport();
                Assert.Contains("AddApplicationManifest answered 107 (VRApplicationError_InvalidManifest)", report);
                Assert.Contains("IdentifyApplication answered 104 (VRApplicationError_UnknownApplication)", report);
                Assert.Contains(TabAnswer, report);

                using var panel = new OpenVrOverlayRuntime(OverlayKind.Main, session: session);
                Assert.Equal(OverlayRuntimeState.Running, panel.Start().State);
                Assert.DoesNotContain("Shutdown", steam.Calls.SkipWhile(call => call != Tab));
            });

    [Fact]
    public void ASteamVrWithoutThatAppListStillMakesTheTab()
        => WithTab(
            steam => steam.HasApplicationList = false,
            (steam, _, runtime, manifest) =>
            {
                Assert.Equal(OverlayRuntimeState.Running, runtime.Start().State);

                Assert.Equal([Tab], ListAndTab(steam));
                // 105 is Init_InterfaceNotFound, which the enum has no name for here.
                Assert.Contains("SteamVR app list: no FnTable:IVRApplications_008 (105), Modbot was not added", runtime.TakeReport());
                Assert.False(File.Exists(manifest));
            });

    [Fact]
    public void AnAppFileThatCannotBeWrittenIsReportedAndModbotIsStillIdentified()
        => WithTab(
            steam => steam.ApplicationInstalled = true,
            (steam, _, runtime, _) =>
            {
                Assert.Equal(OverlayRuntimeState.Running, runtime.Start().State);

                Assert.Equal([$"IsApplicationInstalled {Key}", $"IdentifyApplication 0 {Key}", Tab], ListAndTab(steam));
                Assert.Contains(
                    runtime.TakeReport(),
                    line => line.StartsWith("SteamVR app list: the app file could not be written (", StringComparison.Ordinal));
            },

            // A folder is already where the file would go.
            manifestFile: folder => folder);

    [Fact]
    public void TheAppsPictureIsThereBeforeSteamVrIsToldOfTheAppFile()
    {
        var folder = Directory.CreateTempSubdirectory("modbot-app-").FullName;
        try
        {
            AvaloniaTestHost.Run(() =>
            {
                using var steam = new StandInSteamVr();
                steam.Attach();
                var picture = Path.Combine(folder, DashboardHost.ButtonPictureFile);
                var thereWhenAdded = false;
                steam.AddingManifest = () => thereWhenAdded = File.Exists(picture);

                using var host = new DashboardHost(
                    new OpenVrDashboardRuntime(
                        1600,
                        1240,
                        new OpenVrSession(steam),
                        pictureFile: picture,
                        manifestFile: Path.Combine(folder, DashboardHost.AppManifestFile),
                        programFile: Program),
                    new MemoryOverlaySurface(1600, 1240),
                    new AvaloniaFrameRenderer(1600, 1240));

                Assert.Equal(OverlayRuntimeState.Running, host.Start().State);

                Assert.True(thereWhenAdded);
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void WithoutAnAppFileSteamVrsListIsLeftAlone()
        => AvaloniaTestHost.Run(() =>
        {
            using var steam = new StandInSteamVr();
            steam.Attach();
            using var runtime = new OpenVrDashboardRuntime(1600, 1240, new OpenVrSession(steam));

            Assert.Equal(OverlayRuntimeState.Running, runtime.Start().State);

            Assert.Equal([Tab], ListAndTab(steam));
        });

    [Fact]
    public void TheAppFileSaysWhatModbotIs()
    {
        using var file = JsonDocument.Parse(AppManifest.Text(Program, @"C:\Modbot\dashboard-button.png"));

        Assert.Equal("builtin", file.RootElement.GetProperty("source").GetString());
        var app = Assert.Single(file.RootElement.GetProperty("applications").EnumerateArray());
        Assert.Equal(Key, app.GetProperty("app_key").GetString());
        Assert.Equal("binary", app.GetProperty("launch_type").GetString());
        Assert.Equal(Program, app.GetProperty("binary_path_windows").GetString());
        Assert.True(app.GetProperty("is_dashboard_overlay").GetBoolean());
        Assert.Equal(@"C:\Modbot\dashboard-button.png", app.GetProperty("image_path").GetString());
        Assert.Equal("Modbot", app.GetProperty("strings").GetProperty("en_us").GetProperty("name").GetString());
    }
}
