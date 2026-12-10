using Modbot.Core.Configuration;

namespace Modbot.Core.Tests.Configuration;

/// <summary>
/// The gate: when <c>MODBOT_PRETEND_VRCHAT</c> is honoured, when it is ignored, and when a database
/// that was set up with pretend VRChat keeps VRChat off.
/// </summary>
/// <remarks>
/// Every test here guards one of two accidents: a live deployment that ends up talking to a pretend
/// VRChat, or a pretend database that ends up talking to the real one. The conditions are pinned
/// rather than left to be read off the implementation.
/// </remarks>
public class PretendVRChatModeTests
{
    private const string Localhost = "http://localhost:8090";

    private static PretendVRChatMode Requested(string? value = Localhost) => new() { Requested = value };

    private static bool IsSelfHosted(params string[] variables) =>
        HostPlatform.Detect(key => variables.Contains(key) ? "1" : null) == HostPlatform.SelfHosted;

    [Fact]
    public void WithoutTheVariableItIsOff()
    {
        var pretend = new PretendVRChatMode();

        Assert.Equal(PretendVRChatOutcome.Off, pretend.Decide(hostIsLocal: true, false, false));
        Assert.False(pretend.IsOn);
        Assert.False(pretend.IsLocked);
        Assert.Null(pretend.Address);
    }

    [Fact]
    public void AnAcceptedAddressOnAnEmptyDatabaseIsOn()
    {
        var pretend = Requested();

        Assert.Equal(PretendVRChatOutcome.On, pretend.Decide(hostIsLocal: true, false, false));
        Assert.True(pretend.IsOn);
        Assert.Equal(new Uri(Localhost), pretend.Address);
    }

    [Fact]
    public void ARailwayHostIgnoresTheVariable()
    {
        var pretend = Requested();

        var outcome = pretend.Decide(
            hostIsLocal: IsSelfHosted("RAILWAY_ENVIRONMENT"),
            databaseHasRealVRChatSignIn: false,
            databaseIsMarkedPretend: false);

        Assert.Equal(PretendVRChatOutcome.IgnoredHostingPlatform, outcome);
        Assert.False(pretend.IsOn);
        Assert.True(pretend.WasTurnedAway);
    }

    [Fact]
    public void ARealSignInInTheDatabaseIgnoresTheVariable()
    {
        var pretend = Requested();

        var outcome = pretend.Decide(hostIsLocal: true, databaseHasRealVRChatSignIn: true, databaseIsMarkedPretend: false);

        Assert.Equal(PretendVRChatOutcome.IgnoredRealSignIn, outcome);
        Assert.False(pretend.IsOn);
    }

    [Fact]
    public void AMarkedDatabaseWithSignInTracesIsStillOn()
    {
        // A pretend sign-in leaves the same traces as a real one.
        var pretend = Requested();

        var outcome = pretend.Decide(hostIsLocal: true, databaseHasRealVRChatSignIn: true, databaseIsMarkedPretend: true);

        Assert.Equal(PretendVRChatOutcome.On, outcome);
        Assert.True(pretend.IsOn);
    }

    [Theory]
    [InlineData("https://api.vrchat.cloud")]
    [InlineData("https://api.vrchat.cloud/api/1")]
    [InlineData("https://vrchat.com")]
    [InlineData("http://127.0.0.1.evil.com")]
    [InlineData("http://localhost.evil.com")]
    [InlineData("http://user:secret@localhost:8090")]
    [InlineData("http://user@127.0.0.1:8090")]
    [InlineData("ftp://localhost")]
    [InlineData("localhost:8090")]
    [InlineData("not an address")]
    public void AnAddressThatIsNotThisComputerIsIgnored(string address)
    {
        Assert.False(PretendVRChatMode.TryReadAddress(address, out _));

        var pretend = Requested(address);

        Assert.Equal(PretendVRChatOutcome.IgnoredAddress, pretend.Decide(hostIsLocal: true, false, false));
        Assert.False(pretend.IsOn);
    }

    [Theory]
    [InlineData("http://localhost")]
    [InlineData("http://localhost:8090")]
    [InlineData("http://127.0.0.1:8090")]
    [InlineData("http://[::1]:8090")]
    [InlineData("http://pretend-vrchat:8090")]
    [InlineData("https://LOCALHOST:8090/api/1")]
    public void AnAddressThatIsThisComputerOrThePretendServerIsAccepted(string address)
    {
        Assert.True(PretendVRChatMode.TryReadAddress(address, out var read));
        Assert.Equal(address.StartsWith("https", StringComparison.Ordinal) ? "https" : "http", read.Scheme);
        Assert.Equal(PretendVRChatOutcome.On, Requested(address).Decide(hostIsLocal: true, false, false));
    }

    [Fact]
    public void AMarkedDatabaseWithoutTheVariableIsLocked()
    {
        var pretend = new PretendVRChatMode();

        Assert.Equal(PretendVRChatOutcome.Locked, pretend.Decide(hostIsLocal: true, false, databaseIsMarkedPretend: true));
        Assert.True(pretend.IsLocked);
        Assert.False(pretend.IsOn);
        Assert.False(pretend.WasTurnedAway);
    }

    [Theory]
    [InlineData("https://api.vrchat.cloud")]
    [InlineData("http://127.0.0.1.evil.com")]
    public void AMarkedDatabaseWithARejectedAddressIsLocked(string address)
    {
        var pretend = Requested(address);

        Assert.Equal(PretendVRChatOutcome.Locked, pretend.Decide(hostIsLocal: true, false, databaseIsMarkedPretend: true));
        Assert.True(pretend.IsLocked);
        Assert.True(pretend.WasTurnedAway);
    }

    [Fact]
    public void AMarkedDatabaseOnAHostingPlatformIsLocked()
    {
        var pretend = Requested();

        Assert.Equal(PretendVRChatOutcome.Locked, pretend.Decide(hostIsLocal: false, false, databaseIsMarkedPretend: true));
        Assert.False(pretend.IsOn);
    }

    [Fact]
    public void ReadingTheAnswerBeforeStartupDecidedThrows()
    {
        var pretend = Requested();

        Assert.Throws<InvalidOperationException>(() => pretend.IsOn);
        Assert.Throws<InvalidOperationException>(() => pretend.IsLocked);
        Assert.False(pretend.Decided);
    }

    [Fact]
    public void FindingTheMarkerAfterTheMigrationsLocksAnOffMode()
    {
        // The variable was unset and the first read of the database failed, so startup said Off.
        var pretend = new PretendVRChatMode();
        pretend.Decide(hostIsLocal: true, false, databaseIsMarkedPretend: false);

        pretend.LockBecauseMarked();

        Assert.True(pretend.IsLocked);
        Assert.False(pretend.IsOn);
    }

    [Fact]
    public void FindingTheMarkerAfterTheMigrationsLocksARejectedAddress()
    {
        var pretend = Requested("https://api.vrchat.cloud");
        pretend.Decide(hostIsLocal: true, false, databaseIsMarkedPretend: false);

        pretend.LockBecauseMarked();

        Assert.True(pretend.IsLocked);
    }

    [Fact]
    public void FindingTheMarkerLeavesAnOnModeOn()
    {
        var pretend = Requested();
        pretend.Decide(hostIsLocal: true, false, databaseIsMarkedPretend: false);

        pretend.LockBecauseMarked();

        Assert.True(pretend.IsOn);
    }

    [Fact]
    public void LockingBeforeStartupDecidedThrows()
    {
        Assert.Throws<InvalidOperationException>(() => new PretendVRChatMode().LockBecauseMarked());
    }

    [Fact]
    public async Task WithTheVariableUnsetAnUnreachableDatabaseIsTriedOnceAndReadsAsNotMarked()
    {
        // Nothing listens on port 1. Startup must not wait or throw: the migrator reports it.
        var pretend = new PretendVRChatMode();

        var explanation = await PretendVRChatStartup.DecideAsync(
            pretend,
            HostPlatform.SelfHosted,
            "Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x;Timeout=2",
            TestContext.Current.CancellationToken);

        Assert.Equal(PretendVRChatOutcome.Off, pretend.Outcome);
        Assert.Equal("Pretend VRChat is off.", explanation);
    }

    [Fact]
    public void TheEnvironmentCarriesTheVariable()
    {
        var environment = ModbotEnvironment.Read(new Dictionary<string, string?>
        {
            [PretendVRChatMode.Variable] = " " + Localhost + " ",
        });

        Assert.Equal(Localhost, environment.PretendVRChat);
        Assert.Equal(Localhost, PretendVRChatMode.From(environment).Requested);
    }

    [Fact]
    public void ABlankVariableIsNotSet()
    {
        var environment = ModbotEnvironment.Read(new Dictionary<string, string?>
        {
            [PretendVRChatMode.Variable] = "   ",
        });

        Assert.Null(environment.PretendVRChat);
    }
}
