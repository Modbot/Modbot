using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Core.Configuration;
using Modbot.Core.Net;

namespace Modbot.Core.Tests.Net;

/// <summary>
/// MODBOT_PROXY decides whose word about a visitor's address is believed. Under <c>none</c> nobody's:
/// a stranger cannot pick their own address by sending a header.
/// </summary>
public class VisitorAddressTests
{
    private static readonly IPAddress Connection = IPAddress.Parse("198.51.100.7");
    private static readonly string[] None = [];

    private static IPAddress? Resolve(ProxyMode mode, string[] forwardedFor, string[]? cloudflare = null, IPAddress? connection = null)
        => VisitorAddress.Resolve(mode, forwardedFor, cloudflare ?? None, connection ?? Connection);

    [Theory]
    [InlineData(ProxyMode.None)]
    [InlineData(ProxyMode.Railway)]
    [InlineData(ProxyMode.Cloudflare)]
    [InlineData(ProxyMode.OneProxy)]
    public void WithNoHeaders_TheConnectionIsTheVisitor(ProxyMode mode)
        => Assert.Equal(Connection, Resolve(mode, None));

    [Fact]
    public void UnderNone_ASpoofedHeaderIsIgnored()
    {
        var spoofed = Resolve(ProxyMode.None, ["203.0.113.9"], ["203.0.113.10"]);

        Assert.Equal(Connection, spoofed);
    }

    [Fact]
    public void UnderNone_ACloudflareLookingHeaderIsIgnored()
    {
        var address = Resolve(ProxyMode.None, ["104.16.0.1"], ["203.0.113.10"]);

        Assert.Equal(Connection, address);
    }

    [Fact]
    public void UnderRailway_TheRightMostEntryIsTheVisitor()
    {
        // The client wrote the first two. Railway's edge added the last.
        var address = Resolve(ProxyMode.Railway, ["1.1.1.1, 2.2.2.2, 203.0.113.9"]);

        Assert.Equal(IPAddress.Parse("203.0.113.9"), address);
    }

    [Fact]
    public void UnderRailway_TheRightMostEntryOfTheLastHeaderWins()
    {
        var address = Resolve(ProxyMode.Railway, ["1.1.1.1", "2.2.2.2, 203.0.113.9"]);

        Assert.Equal(IPAddress.Parse("203.0.113.9"), address);
    }

    [Fact]
    public void UnderRailway_ACloudflareHeaderIsIgnored()
    {
        var address = Resolve(ProxyMode.Railway, ["104.16.0.1"], ["203.0.113.10"]);

        Assert.Equal(IPAddress.Parse("104.16.0.1"), address);
    }

    [Fact]
    public void UnderOneProxy_TheRightMostEntryIsTheVisitor()
    {
        var address = Resolve(ProxyMode.OneProxy, ["10.0.0.1, 192.0.2.44"]);

        Assert.Equal(IPAddress.Parse("192.0.2.44"), address);
    }

    [Theory]
    [InlineData(ProxyMode.Railway)]
    [InlineData(ProxyMode.Cloudflare)]
    [InlineData(ProxyMode.OneProxy)]
    public void ANonAddressOnTheRight_FallsBackToTheConnection(ProxyMode mode)
        => Assert.Equal(Connection, Resolve(mode, ["203.0.113.9, not-an-address"]));

    [Fact]
    public void UnderCloudflare_AVisitorBehindACloudflareEdgeIsTheConnectingAddress()
    {
        var address = Resolve(ProxyMode.Cloudflare, ["8.8.8.8, 104.16.0.1"], ["203.0.113.10"]);

        Assert.Equal(IPAddress.Parse("203.0.113.10"), address);
    }

    [Fact]
    public void UnderCloudflare_AHeaderSentBySomebodyNotBehindCloudflareIsIgnored()
    {
        // Calling the Railway address directly: the right-most entry is not a Cloudflare address,
        // so a CF-Connecting-IP they wrote themselves means nothing.
        var address = Resolve(ProxyMode.Cloudflare, ["203.0.113.9"], ["10.9.9.9"]);

        Assert.Equal(IPAddress.Parse("203.0.113.9"), address);
    }

    [Fact]
    public void UnderCloudflare_TwoConnectingAddressesDidNotComeFromCloudflare()
    {
        var address = Resolve(ProxyMode.Cloudflare, ["104.16.0.1"], ["203.0.113.10", "10.9.9.9"]);

        Assert.Equal(IPAddress.Parse("104.16.0.1"), address);
    }

    [Fact]
    public void UnderCloudflare_AMalformedConnectingAddressDidNotComeFromCloudflare()
    {
        var address = Resolve(ProxyMode.Cloudflare, ["104.16.0.1"], ["nonsense"]);

        Assert.Equal(IPAddress.Parse("104.16.0.1"), address);
    }

    [Theory]
    [InlineData("104.16.0.1", true)]
    [InlineData("173.245.48.9", true)]
    [InlineData("2606:4700::1", true)]
    [InlineData("203.0.113.9", false)]
    [InlineData("2001:db8::1", false)]
    public void CloudflareRanges_CoverBothFamilies(string address, bool expected)
        => Assert.Equal(expected, VisitorAddress.IsCloudflare(IPAddress.Parse(address)));

    [Fact]
    public void AnIPv6Visitor_IsKeptWhole()
    {
        var address = Resolve(ProxyMode.Railway, ["2001:db8::1234"]);

        Assert.Equal(IPAddress.Parse("2001:db8::1234"), address);
    }

    [Fact]
    public void AnIPv6Visitor_BehindCloudflare_IsTheConnectingAddress()
    {
        var address = Resolve(ProxyMode.Cloudflare, ["2606:4700::1"], ["2001:db8::99"]);

        Assert.Equal(IPAddress.Parse("2001:db8::99"), address);
    }

    [Fact]
    public void ABracketedIPv6EntryWithAPort_IsReadWithoutThePort()
    {
        var address = Resolve(ProxyMode.OneProxy, ["[2001:db8::7]:4711"]);

        Assert.Equal(IPAddress.Parse("2001:db8::7"), address);
    }

    [Fact]
    public void AnIPv4EntryWithAPort_IsReadWithoutThePort()
    {
        var address = Resolve(ProxyMode.OneProxy, ["203.0.113.9:4711"]);

        Assert.Equal(IPAddress.Parse("203.0.113.9"), address);
    }

    [Fact]
    public void AnIPv4AddressWrittenAsIPv6_IsKeptAsIPv4()
    {
        var mapped = IPAddress.Parse("::ffff:203.0.113.9");

        Assert.Equal(IPAddress.Parse("203.0.113.9"), Resolve(ProxyMode.None, None, connection: mapped));
        Assert.Equal(IPAddress.Parse("203.0.113.9"), Resolve(ProxyMode.Railway, ["::ffff:203.0.113.9"]));
    }

    [Fact]
    public void AnIPv6Connection_IsKeptWhole()
    {
        var connection = IPAddress.Parse("2001:db8::5");

        Assert.Equal(connection, Resolve(ProxyMode.None, ["203.0.113.9"], connection: connection));
    }

    [Fact]
    public void NoConnectionAndNoHeader_IsNoAddress()
        => Assert.Null(VisitorAddress.Resolve(ProxyMode.None, None, None, null));

    [Fact]
    public void FromARequest_ReadsTheModeThisServerWasStartedWith()
    {
        var http = Request("203.0.113.9", ProxyMode.Railway);

        Assert.Equal(IPAddress.Parse("203.0.113.9"), VisitorAddress.From(http));
    }

    [Fact]
    public void FromARequest_WithNoSettingAtAll_ReadsNoneAndIgnoresTheHeader()
    {
        var http = Request("203.0.113.9", null);

        Assert.Equal(Connection, VisitorAddress.From(http));
    }

    private static DefaultHttpContext Request(string forwardedFor, ProxyMode? mode)
    {
        var services = new ServiceCollection();
        if (mode is { } value)
            services.AddSingleton(new ModbotEnvironment { Proxy = value });

        var http = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        http.Connection.RemoteIpAddress = Connection;
        http.Request.Headers[VisitorAddress.ForwardedForHeader] = forwardedFor;
        return http;
    }
}
