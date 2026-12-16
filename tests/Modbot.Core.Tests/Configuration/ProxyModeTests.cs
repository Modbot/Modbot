using Modbot.Core.Configuration;
using Modbot.Core.Net;

namespace Modbot.Core.Tests.Configuration;

/// <summary>
/// MODBOT_PROXY: what sits in front of Modbot. Unset or a typo means none, the safe side.
/// </summary>
public class ProxyModeTests
{
    private static ProxyMode Read(string? value)
        => ModbotEnvironment.Read(new Dictionary<string, string?> { [ModbotEnvironment.ProxyVariable] = value }).Proxy;

    [Fact]
    public void UnsetIsNone()
        => Assert.Equal(ProxyMode.None, ModbotEnvironment.Read(new Dictionary<string, string?>()).Proxy);

    [Theory]
    [InlineData("none", ProxyMode.None)]
    [InlineData("railway", ProxyMode.Railway)]
    [InlineData("cloudflare", ProxyMode.Cloudflare)]
    [InlineData("one-proxy", ProxyMode.OneProxy)]
    [InlineData("  Railway ", ProxyMode.Railway)]
    [InlineData("CLOUDFLARE", ProxyMode.Cloudflare)]
    public void EachNameIsRead(string value, ProxyMode expected)
        => Assert.Equal(expected, Read(value));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("nginx")]
    [InlineData("one proxy")]
    public void ATypoIsNone(string value)
        => Assert.Equal(ProxyMode.None, Read(value));
}
