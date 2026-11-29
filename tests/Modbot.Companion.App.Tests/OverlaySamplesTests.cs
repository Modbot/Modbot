using Modbot.Companion.Overlay;

namespace Modbot.Companion.App.Tests;

/// <summary>
/// Everybody in the Debug page's sample screens is marked as made up: a sample can be pinned while
/// a paired server covers the instance, and nothing may ask it about them.
/// </summary>
public sealed class OverlaySamplesTests
{
    [Fact]
    public void EverybodyInASampleScreenIsATestPerson()
    {
        var screens = Enum.GetValues<OverlaySample>().Select(OverlaySamples.Build).ToList();

        var people = screens
            .SelectMany(s => s.Roster.Value?.Members ?? [])
            .Select(m => m.SubjectId)
            .Concat(screens.Select(s => s.Alert?.SubjectId).OfType<string>())
            .ToList();

        Assert.NotEmpty(people);
        Assert.All(people, id => Assert.True(TestPeople.IsTest(id), id));
    }
}
