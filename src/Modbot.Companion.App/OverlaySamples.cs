using Modbot.Companion.Overlay;
using Modbot.Overlay.Views;
using Modbot.Core.Users;

namespace Modbot.Companion.App;

/// <summary>The screens the debug page can pin into the overlay.</summary>
public enum OverlaySample
{
    Idle,
    Roster,
    FlaggedJoin,
    Problem,
}

/// <summary>
/// Made-up screens for looking at the overlay without a group instance, a server or a headset.
/// </summary>
/// <remarks>
/// Nothing here comes from a server or a log, and nothing here is sent anywhere: a sample is built
/// from the constants below and drawn by the same code that draws the live screen, which is the
/// point of it.
/// </remarks>
internal static class OverlaySamples
{
    private const string Group = "Sample group";
    private const string Instance = "wrld_sample:12345~group(grp_sample)~groupAccessType(members)";

    // Marked as made up (TestPeople): a sample is pinned while the real loop runs, and tapping one
    // of its people must never ask a paired server about them.
    private const string Rin = TestPeople.Prefix + "sample-rin";
    private const string Kai = TestPeople.Prefix + "sample-kai";
    private const string Mira = TestPeople.Prefix + "sample-mira";
    private const string Jo = TestPeople.Prefix + "sample-jo";

    public static string Name(OverlaySample sample) => sample switch
    {
        OverlaySample.Idle => "idle",
        OverlaySample.Roster => "roster",
        OverlaySample.FlaggedJoin => "flagged join",
        OverlaySample.Problem => "problem",
        _ => sample.ToString(),
    };

    public static OverlayScreen Build(OverlaySample sample) => sample switch
    {
        OverlaySample.Roster => new OverlayScreen(
            Group,
            new Cached<InstanceContext>(Roster(), Freshness.Fresh, TimeSpan.Zero),
            Freshness.Fresh),

        OverlaySample.FlaggedJoin => new OverlayScreen(
            Group,
            new Cached<InstanceContext>(Roster(), Freshness.Fresh, TimeSpan.Zero),
            Freshness.Fresh,
            Alert: new FlaggedJoinAlert(
                "sample-alert", Rin, "Rin Sample", Instance, "2 kicks or bans · 5 warns", 2, DateTimeOffset.UnixEpoch,
                TrustRank.NewUser)),

        OverlaySample.Problem => new OverlayScreen(
            Group,
            new Cached<InstanceContext>(Roster(), Freshness.Stale, TimeSpan.FromMinutes(3)),
            Freshness.Stale,
            Health: $"Cannot reach {Group}. Showing what was last known."),

        // The live idle screen draws nothing; the sample shows the card, so the panel's place can be seen.
        _ => OverlayScreen.Idle with { ShowIdleCard = true },
    };

    private static InstanceContext Roster() => new(
        Instance,
        [
            new RosterMember(Rin, "Rin Sample", RosterStanding.Flagged, 2, ["2 kicks or bans", "5 warns"], TrustRank.NewUser),
            new RosterMember(Kai, "Kai Sample", RosterStanding.Staff, 0, [], TrustRank.TrustedUser),
            new RosterMember(Mira, "Mira Sample", RosterStanding.Member, 0, [], TrustRank.KnownUser),
            new RosterMember(Jo, "Jo Sample", RosterStanding.Ordinary, 0, []),
        ]);
}
