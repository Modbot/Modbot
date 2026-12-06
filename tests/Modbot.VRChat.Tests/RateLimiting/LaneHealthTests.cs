using System.Net;
using Modbot.VRChat.RateLimiting;
using Modbot.VRChat.Tests.Fakes;

namespace Modbot.VRChat.Tests.RateLimiting;

/// <summary>
/// What the Health page shows for each lane: how many requests wait in it, and whether it has
/// stopped after a 429.
/// </summary>
public class LaneHealthTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly VRChatEndpoint Moderate = new(VRChatEndpointClass.GroupsModerate, "grp_test");
    private static readonly VRChatEndpoint Edit = new(VRChatEndpointClass.GroupsEdit, "grp_test");

    private static async Task<RateLimitLaneHealth> LaneAsync(LimiterHarness harness, string lane) =>
        (await harness.Limiter.DescribeLanesAsync(Ct)).Single(l => l.Name == lane);

    [Fact]
    public async Task EveryLaneTheBudgetsNameIsListed_WithNothingWaitingAndNothingStopped()
    {
        var harness = new LimiterHarness();

        var lanes = await harness.Limiter.DescribeLanesAsync(Ct);

        var expected = VRChatRateLimits.Defaults.Values.Select(c => c.Lane).Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(expected, lanes.Select(l => l.Name));
        Assert.All(lanes, l => Assert.Equal(0, l.Waiting));
        Assert.All(lanes, l => Assert.False(l.IsColdStopped));
    }

    [Fact]
    public async Task ARequestQueuedBehindAnotherIsCountedInItsOwnLaneOnly_AndLeavesTheCountWhenItIsAnswered()
    {
        var harness = new LimiterHarness(LimiterHarness.Unpaced());

        // The first request holds the lane's turn until it is disposed.
        var first = await harness.Limiter.AcquireAsync(Moderate, VRChatCallPriority.Interactive, Ct);
        Assert.True(first.IsAcquired);
        Assert.Equal(0, (await LaneAsync(harness, VRChatRateLimits.GroupsModerateLane)).Waiting);

        var second = harness.Limiter.AcquireAsync(Moderate, VRChatCallPriority.Interactive, Ct);

        var waiting = 0;
        for (var i = 0; i < 200 && waiting == 0; i++)
        {
            waiting = (await LaneAsync(harness, VRChatRateLimits.GroupsModerateLane)).Waiting;
            if (waiting == 0)
                await Task.Delay(10, Ct);
        }

        Assert.Equal(1, waiting);
        Assert.Equal(0, (await LaneAsync(harness, VRChatRateLimits.GroupsEditLane)).Waiting);

        await first.DisposeAsync();
        await using var answered = await second;

        Assert.True(answered.IsAcquired);
        Assert.Equal(0, (await LaneAsync(harness, VRChatRateLimits.GroupsModerateLane)).Waiting);
    }

    [Fact]
    public async Task A429StopsItsOwnLaneAndNoOther()
    {
        var harness = new LimiterHarness();

        await harness.CallAsync(Moderate, (int)HttpStatusCode.TooManyRequests, VRChatCallPriority.Interactive, Ct);

        Assert.True((await LaneAsync(harness, VRChatRateLimits.GroupsModerateLane)).IsColdStopped);
        Assert.False((await LaneAsync(harness, VRChatRateLimits.GroupsEditLane)).IsColdStopped);
    }

    [Fact]
    public async Task ARefusedRequestDoesNotLeaveAWaitingCountBehind()
    {
        var harness = new LimiterHarness();

        await harness.CallAsync(Edit, (int)HttpStatusCode.TooManyRequests, ct: Ct);
        var refused = await harness.Limiter.AcquireAsync(Edit, VRChatCallPriority.Background, Ct);

        Assert.False(refused.IsAcquired);

        var lane = await LaneAsync(harness, VRChatRateLimits.GroupsEditLane);
        Assert.Equal(0, lane.Waiting);
        Assert.True(lane.IsColdStopped);
    }
}
