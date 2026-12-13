using Modbot.Overlay.OpenVr;
using Modbot.Overlay.Rendering;
using Modbot.Overlay.Tests.OpenVr.StandIn;

namespace Modbot.Overlay.Tests.OpenVr;

/// <summary>Making the dashboard tab against the stand-in: the button's picture, and what is reported.</summary>
[Collection(OpenVrCollection.Name)]
public class DashboardTabStandInTests
{
    private const string Page = OpenVrDashboardRuntime.DashboardKey;

    private const string Button = Page + StandInSteamVr.ButtonKeySuffix;

    private sealed class TextureSurface : IOverlaySurface
    {
        public int Width => 4;

        public int Height => 4;

        public nint TextureHandle => 42;

        public ReadOnlyMemory<byte> Pixels => ReadOnlyMemory<byte>.Empty;

        public void Upload(ReadOnlySpan<byte> bgra)
        {
        }

        public void Dispose()
        {
        }
    }

    private static MemoryOverlaySurface Picture()
    {
        var surface = new MemoryOverlaySurface(4, 4);
        surface.Upload([.. Enumerable.Repeat((byte)0xFF, 4 * 4 * 4)]);
        return surface;
    }

    /// <summary>Runs one tab against a stand-in SteamVR, with a folder of its own for the picture.</summary>
    private static void WithTab(
        Action<StandInSteamVr> arrange,
        Func<string, string> pictureFile,
        Action<StandInSteamVr, OpenVrDashboardRuntime, string> check)
    {
        var folder = Directory.CreateTempSubdirectory("modbot-button-").FullName;
        try
        {
            AvaloniaTestHost.Run(() =>
            {
                using var steam = new StandInSteamVr();
                steam.Attach();
                arrange(steam);

                var file = pictureFile(folder);
                using var runtime = new OpenVrDashboardRuntime(1600, 1240, new OpenVrSession(steam), file);
                check(steam, runtime, file);
                Assert.Equal(0, steam.UnexpectedCalls);
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void TheButtonPictureGoesAsAFileAndEveryStepIsReported()
        => WithTab(
            _ => { },
            folder => Path.Combine(folder, "data", DashboardHost.ButtonPictureFile),
            (steam, runtime, file) =>
            {
                Assert.Equal(OverlayRuntimeState.Running, runtime.Start().State);
                using var picture = Picture();

                Assert.True(runtime.SubmitThumbnail(picture));
                Assert.True(runtime.Submit(new TextureSurface()));

                var button = steam.LiveOverlayOf(Button)!;
                Assert.Equal(file, button.PictureFile);
                Assert.Equal(0, button.PictureCount);
                Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], File.ReadAllBytes(file).Take(4));
                Assert.Equal(
                    [
                        "CreateDashboardOverlay answered 0 (VROverlayError_None)",
                        "SetOverlayWidthInMeters 2.5 answered 0 (VROverlayError_None)",
                        "SetOverlayInputMethod Mouse answered 0 (VROverlayError_None)",
                        "SetOverlayMouseScale 1600x1240 answered 0 (VROverlayError_None)",
                        "Button picture: from a file, SetOverlayFromFile answered 0 (VROverlayError_None)",
                        "First page picture: SetOverlayTexture answered 0 (VROverlayError_None)",
                    ],
                    runtime.TakeReport());

                // Once a tab: drawing again adds nothing.
                Assert.True(runtime.SubmitThumbnail(picture));
                Assert.True(runtime.Submit(new TextureSurface()));
                Assert.Empty(runtime.TakeReport());
            });

    [Fact]
    public void ARefusedFileFallsBackToBytesAndSaysWhy()
        => WithTab(
            steam => steam.FromFileError = 25,
            folder => Path.Combine(folder, DashboardHost.ButtonPictureFile),
            (steam, runtime, _) =>
            {
                runtime.Start();
                using var picture = Picture();

                Assert.True(runtime.SubmitThumbnail(picture));

                Assert.Equal(1, steam.LiveOverlayOf(Button)!.PictureCount);
                Assert.Contains(
                    "Button picture: as bytes, SetOverlayRaw answered 0 (VROverlayError_None); "
                    + "the file was not used: SetOverlayFromFile answered 25 (VROverlayError_UnableToLoadFile)",
                    runtime.TakeReport());
            });

    [Fact]
    public void AFileThatCannotBeWrittenFallsBackToBytes()
        => WithTab(
            _ => { },

            // A folder is already where the file would go.
            folder => folder,
            (steam, runtime, _) =>
            {
                runtime.Start();
                using var picture = Picture();

                Assert.True(runtime.SubmitThumbnail(picture));

                Assert.Equal(1, steam.LiveOverlayOf(Button)!.PictureCount);
                Assert.Null(steam.LiveOverlayOf(Button)!.PictureFile);
                Assert.Contains(
                    runtime.TakeReport(),
                    line => line.Contains("the file was not used: it could not be written", StringComparison.Ordinal));
            });

    [Fact]
    public void ARefusedTabNamesSteamVrsError()
        => WithTab(
            steam => steam.DashboardError = 17,
            folder => Path.Combine(folder, DashboardHost.ButtonPictureFile),
            (_, runtime, _) =>
            {
                var status = runtime.Start();

                Assert.Equal(OverlayRuntimeState.Refused, status.State);
                Assert.Contains("VROverlayError_KeyInUse", status.Detail, StringComparison.Ordinal);
                Assert.Equal(["CreateDashboardOverlay answered 17 (VROverlayError_KeyInUse)"], runtime.TakeReport());
            });
}
