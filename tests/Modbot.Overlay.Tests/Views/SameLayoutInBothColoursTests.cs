using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;
using Modbot.Core.Users;
using Modbot.Overlay.Views;

namespace Modbot.Overlay.Tests.Views;

/// <summary>
/// There is one layout. Modbot's colours and a VRChat palette draw the same screen as the same tree
/// of controls, at the same sizes and with the same words; only the brushes may differ.
/// </summary>
public class SameLayoutInBothColoursTests
{
    private const double PanelWidth = 520;
    private const double PanelHeight = 720;

    private static readonly DateTimeOffset Now = new(2026, 10, 5, 21, 0, 0, TimeSpan.Zero);

    private static RosterMember Person(string name, RosterStanding standing)
        => new("usr_" + name, name, standing, 0, [], PictureUrl: "https://cats.example/api/v1/companion/picture/usr_" + name);

    /// <summary>A roster with pictures, a rank, the chips and marks, a heads-up, the moderator's own row and somebody who just left.</summary>
    private static OverlayScreen Screen()
    {
        var kai = Person("Kai", RosterStanding.Staff) with { TrustRank = TrustRank.User, EighteenPlus = true, CompanionRunning = true };
        var jo = Person("Jo", RosterStanding.Member) with { TrustRank = TrustRank.NewUser, IsMember = true };
        var rin = Person("Rin", RosterStanding.Flagged) with { EighteenPlus = true, IsMember = false, Invitation = Invitation.Invited };
        var ash = Person("Ash", RosterStanding.Ordinary);

        return new OverlayScreen(
            "Cat Lounge",
            new Cached<InstanceContext>(
                new InstanceContext(
                    "39911",
                    [kai, jo, rin],
                    HeadsUps: [new HeadsUp("h1", "keep_an_eye", jo.SubjectId, null, null, null, "Kai", Now)]),
                Freshness.Fresh,
                TimeSpan.Zero),
            Freshness.Fresh,
            Arrivals: new Dictionary<string, DateTimeOffset?>
            {
                [kai.SubjectId] = null,
                [jo.SubjectId] = Now.AddMinutes(-1),
                [rin.SubjectId] = Now.AddMinutes(-30),
            },
            Left: [new RecentLeaver(ash, Now.AddSeconds(-10))],
            Now: Now,
            CanPlaceHeadsUps: true,
            ModeratorId: kai.SubjectId);
    }

    private static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>One line for one control: what it is, where it is and what it says. Nothing about colour.</summary>
    private static string Describe(Visual visual, int depth)
    {
        var parts = new List<string>
        {
            new string(' ', depth) + visual.GetType().Name,
            "bounds " + visual.Bounds.ToString(),
        };

        if (visual is Control control)
        {
            parts.Add("size " + Number(control.Width) + " x " + Number(control.Height));
            parts.Add("margin " + control.Margin);
            parts.Add("shown " + control.IsVisible);
        }

        if (visual is Decorator decorator)
            parts.Add("padding " + decorator.Padding);

        if (visual is TemplatedControl templated)
            parts.Add("padding " + templated.Padding);

        if (visual is Border border)
            parts.Add($"edge {border.BorderThickness} corners {border.CornerRadius}");

        if (visual is TextBlock text)
            parts.Add($"padding {text.Padding} text '{text.Text}' at {Number(text.FontSize)} {text.FontWeight}");

        return string.Join("; ", parts);
    }

    private static void Walk(Visual visual, int depth, List<string> lines)
    {
        lines.Add(Describe(visual, depth));

        foreach (var child in visual.GetVisualChildren())
            Walk(child, depth + 1, lines);
    }

    private static List<string> Layout(OverlayLook look, IImage picture, List<string?> asked)
        => AvaloniaTestHost.Run(() =>
        {
            IImage? Cache(string? address)
            {
                asked.Add(address);
                return picture;
            }

            var root = OverlayView.BuildFramed(Screen(), Cache, look);
            root.Measure(new Size(PanelWidth, PanelHeight));
            root.Arrange(new Rect(0, 0, PanelWidth, PanelHeight));

            var lines = new List<string>();
            Walk(root, 0, lines);
            return lines;
        });

    [Fact]
    public void BothSetsOfColoursDrawTheSameLayout()
    {
        var picture = AvaloniaTestHost.Run(() => new RenderTargetBitmap(new PixelSize(8, 8)));

        var asked = new List<string?>();
        var modbot = Layout(OverlayLook.Headset, picture, asked);
        var vrchat = Layout(AuditLogRowsTests.VRChatLook(), picture, []);

        // The callback answers every address, the group's icon included, so an Image alone would not show
        // that the rows ask: Modbot's colours ask for every person's picture, the one who just left too.
        Assert.NotEmpty(Screen().PictureAddresses());
        Assert.All(Screen().PictureAddresses(), address => Assert.Contains(address, asked));

        // Guards against two trees that match because there is nothing in them.
        Assert.Contains(modbot, line => line.TrimStart().StartsWith("Image;", StringComparison.Ordinal));
        Assert.Contains(modbot, line => line.Contains("text 'Rin'", StringComparison.Ordinal));
        Assert.Contains(modbot, line => line.Contains("text '18+'", StringComparison.Ordinal));

        Assert.Equal(modbot, vrchat);
    }
}
