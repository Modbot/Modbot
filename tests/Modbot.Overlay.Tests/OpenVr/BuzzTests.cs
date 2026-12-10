using System.Text.Json.Nodes;
using Modbot.Overlay.OpenVr;

namespace Modbot.Overlay.Tests.OpenVr;

/// <summary>
/// The buzz as SteamVR is asked for it, and the files that let SteamVR route it to a controller.
/// None of it needs SteamVR or a headset; whether a controller really buzzes is only known on one.
/// </summary>
public class BuzzTests
{
    private const string BuzzAction = "/actions/modbot/out/buzz";

    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "steamvr-input");

    private static JsonNode Read(string file) => JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, file)))!;

    [Theory]
    [InlineData(0, 0f)]
    [InlineData(25, 0.25f)]
    [InlineData(50, 0.5f)]
    [InlineData(100, 1f)]
    public void TheAmplitudeIsTheStrengthAsAFraction(int strength, float amplitude)
    {
        Assert.Equal(amplitude, BuzzPulse.For(strength).Amplitude, 4);
    }

    [Theory]
    [InlineData(-30, 0f)]
    [InlineData(400, 1f)]
    public void ANumberOutsideTheSliderIsHeldInsideIt(int strength, float amplitude)
    {
        Assert.Equal(amplitude, BuzzPulse.For(strength).Amplitude, 4);
    }

    [Fact]
    public void EveryBuzzIsTheSameShortLowTap()
    {
        var soft = BuzzPulse.For(10);
        var hard = BuzzPulse.For(90);

        Assert.Equal(BuzzPulse.Length, soft.Seconds);
        Assert.Equal(BuzzPulse.Length, hard.Seconds);
        Assert.Equal(BuzzPulse.Pitch, soft.Frequency);
        Assert.Equal(BuzzPulse.Pitch, hard.Frequency);
        Assert.True(BuzzPulse.Length <= 0.5f, "A buzz is a tap, not a ring.");
    }

    [Fact]
    public void TheManifestHasTheBuzzAsAVibrationAction()
    {
        var actions = Read("actions.json")["actions"]!.AsArray();

        var buzz = actions.Single(a => a!["name"]!.GetValue<string>() == BuzzAction)!;

        Assert.Equal("vibration", buzz["type"]!.GetValue<string>());
    }

    [Fact]
    public void TheBuzzHasAnEnglishNameInTheManifest()
    {
        var english = Read("actions.json")["localization"]!.AsArray()
            .Single(l => l!["language_tag"]!.GetValue<string>() == "en_US")!;

        Assert.False(string.IsNullOrWhiteSpace(english[BuzzAction]?.GetValue<string>()));
    }

    [Fact]
    public void EveryControllerTheManifestNamesHasABindingsFile()
    {
        var named = Read("actions.json")["default_bindings"]!.AsArray()
            .Select(b => b!["binding_url"]!.GetValue<string>())
            .ToList();

        Assert.Equal(5, named.Count);
        foreach (var file in named)
            Assert.True(File.Exists(Path.Combine(Folder, file)), $"{file} is named in actions.json but is not beside it.");
    }

    [Theory]
    [InlineData("bindings_generic.json")]
    [InlineData("bindings_holographic_controller.json")]
    [InlineData("bindings_knuckles.json")]
    [InlineData("bindings_oculus_touch.json")]
    [InlineData("bindings_vive_controller.json")]
    public void EveryBindingsFileSendsTheBuzzToBothHands(string file)
    {
        var haptics = Read(file)["bindings"]!["/actions/modbot"]!["haptics"]!.AsArray();

        var paths = haptics
            .Where(h => h!["output"]!.GetValue<string>() == BuzzAction)
            .Select(h => h!["path"]!.GetValue<string>())
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(["/user/hand/left/output/haptic", "/user/hand/right/output/haptic"], paths);
    }
}
