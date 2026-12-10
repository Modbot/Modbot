using Modbot.Api.Features.Health;
using Modbot.Api.Tests.Fakes;
using Modbot.Core.Configuration;

namespace Modbot.Api.Tests.Features.Health;

/// <summary>
/// What the health answer says about pretend VRChat: it says so while it is on, and it says why
/// while a pretend database is kept off VRChat.
/// </summary>
public class PretendHealthTests
{
    private static PretendVRChatMode Decided(string? requested, bool databaseIsMarkedPretend)
    {
        var pretend = new PretendVRChatMode { Requested = requested };
        pretend.Decide(hostIsLocal: true, databaseHasRealVRChatSignIn: false, databaseIsMarkedPretend);
        return pretend;
    }

    [Fact]
    public async Task WithoutPretendVRChatTheAnswerIsNotMarkedPretend()
    {
        var (gate, _) = await GateHealthReader.ReadAsync(
            new FakeVRChatGate().SignedInAs(), TestContext.Current.CancellationToken,
            Decided(null, databaseIsMarkedPretend: false));

        Assert.False(gate.Pretend);
    }

    [Fact]
    public async Task WhilePretendVRChatIsOnTheAnswerSaysSo()
    {
        var (gate, _) = await GateHealthReader.ReadAsync(
            new FakeVRChatGate().SignedInAs(),
            TestContext.Current.CancellationToken,
            Decided("http://localhost:8090", databaseIsMarkedPretend: false));

        Assert.True(gate.Pretend);
    }

    [Fact]
    public async Task AMarkedDatabaseWithoutTheVariableNeedsTheOperatorAndSaysWhy()
    {
        // Even a gate that reads as signed in cannot turn this into a green answer.
        var (gate, _) = await GateHealthReader.ReadAsync(
            new FakeVRChatGate().SignedInAs(), TestContext.Current.CancellationToken,
            Decided(null, databaseIsMarkedPretend: true));

        Assert.Equal(GateStatus.NeedsOperator, gate.Status);
        Assert.Equal(PretendVRChatMode.LockedMessage, gate.Headline);
        Assert.False(gate.Pretend);
    }
}
