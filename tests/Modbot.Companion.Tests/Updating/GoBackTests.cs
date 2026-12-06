using Modbot.Companion.Updating;

namespace Modbot.Companion.Tests.Updating;

/// <summary>Which file Go back installs out of what a release feed lists.</summary>
public class GoBackTests
{
    [Fact]
    public void ChoosesTheWholeFileAndTellsTheInstallerItIsOlder()
    {
        var files = new[]
        {
            new ReleaseFile("2026.9.3", IsFull: true),
            new ReleaseFile("2026.9.2", IsFull: false),
            new ReleaseFile("2026.9.2", IsFull: true),
            new ReleaseFile("2026.9.1", IsFull: true),
        };

        var choice = GoBack.Choose(files, "2026.9.2", "2026.9.3");

        Assert.NotNull(choice);
        Assert.True(choice.File.IsFull);
        Assert.Equal("2026.9.2", choice.File.Version);
        Assert.True(choice.IsDowngrade);
    }

    [Fact]
    public void ChoosesNothingWhenOnlyAPatchIsListed()
    {
        var files = new[]
        {
            new ReleaseFile("2026.9.3", IsFull: true),
            new ReleaseFile("2026.9.2", IsFull: false),
        };

        Assert.Null(GoBack.Choose(files, "2026.9.2", "2026.9.3"));
    }

    [Fact]
    public void ChoosesNothingWhenTheVersionIsNotListed()
    {
        Assert.Null(GoBack.Choose([new ReleaseFile("2026.9.3", IsFull: true)], "2026.9.1", "2026.9.3"));
    }

    [Fact]
    public void AVersionThatIsNotOlderIsNotCalledADowngrade()
    {
        var choice = GoBack.Choose([new ReleaseFile("2026.9.4", IsFull: true)], "2026.9.4", "2026.9.3");

        Assert.NotNull(choice);
        Assert.False(choice.IsDowngrade);
    }

    [Fact]
    public void APreviewIsOlderThanTheReleaseItLeadsUpTo()
    {
        var choice = GoBack.Choose([new ReleaseFile("2026.9.3-preview.2", IsFull: true)], "2026.9.3-preview.2", "2026.9.3");

        Assert.NotNull(choice);
        Assert.True(choice.IsDowngrade);
    }
}
