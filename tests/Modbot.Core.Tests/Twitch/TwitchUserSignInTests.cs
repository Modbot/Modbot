using Modbot.Core.Twitch;

namespace Modbot.Core.Tests.Twitch;

/// <summary>
/// The address Twitch sends the browser back to (Twitch schedule design, 4.2): https on a host name,
/// or localhost over http, with nothing after the host and port.
/// </summary>
public class TwitchUserSignInTests
{
    [Theory]
    [InlineData("https://modbot.example.com", "https://modbot.example.com/api/twitch/callback")]
    [InlineData("https://modbot.example.com/", "https://modbot.example.com/api/twitch/callback")]
    [InlineData("https://modbot.example.com:8443", "https://modbot.example.com:8443/api/twitch/callback")]
    [InlineData("http://localhost:8080", "http://localhost:8080/api/twitch/callback")]
    [InlineData("https://localhost:8443", "https://localhost:8443/api/twitch/callback")]
    [InlineData("HTTPS://Modbot.Example.com", "https://modbot.example.com/api/twitch/callback")]
    public void AnAddressTwitchCanUse_GivesTheCallbackAddress(string publicAddress, string expected)
    {
        Assert.Equal(expected, TwitchUserSignIn.RedirectFor(publicAddress));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not an address")]
    [InlineData("http://modbot.example.com")]
    [InlineData("https://user:pass@modbot.example.com")]
    [InlineData("https://modbot.example.com/some/path")]
    [InlineData("https://modbot.example.com/?x=1")]
    [InlineData("https://modbot.example.com/#top")]
    [InlineData("https://10.0.0.5")]
    [InlineData("http://127.0.0.1:8080")]
    [InlineData("https://[::1]")]
    [InlineData("ftp://modbot.example.com")]
    public void AnythingElse_GivesNoCallbackAddress(string? publicAddress)
    {
        Assert.Null(TwitchUserSignIn.RedirectFor(publicAddress));
    }
}
