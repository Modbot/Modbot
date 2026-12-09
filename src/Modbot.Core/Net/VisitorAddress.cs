using System.Net;
using Microsoft.AspNetCore.Http;
using Modbot.Core.Configuration;

namespace Modbot.Core.Net;

/// <summary>What sits in front of Modbot, which decides whose word about a visitor's address is believed.</summary>
public enum ProxyMode
{
    /// <summary>Nothing. The connection address is the visitor; forwarded headers are ignored.</summary>
    None,

    /// <summary>Railway's edge: the right-most <c>X-Forwarded-For</c> entry is the visitor.</summary>
    Railway,

    /// <summary>Cloudflare in front of Railway: the same rule as Modbot Cloud's own site.</summary>
    Cloudflare,

    /// <summary>One proxy the operator runs: the right-most <c>X-Forwarded-For</c> entry is the visitor.</summary>
    OneProxy,
}

/// <summary>
/// The address of the person or server that made a request, read the way <c>MODBOT_PROXY</c> says.
/// </summary>
/// <remarks>
/// <para>
/// Copied from the <c>ClientAddress</c> that Modbot Cloud and my.modbot.co use, with the choice of
/// who to believe made by the operator instead of fixed. Everything to the left of the right-most
/// <c>X-Forwarded-For</c> entry was sent by the client and can say anything, so under
/// <see cref="ProxyMode.None"/> the headers are not read at all: a stranger cannot pick their own
/// address.
/// </para>
/// <list type="bullet">
/// <item><see cref="ProxyMode.None"/>: the connection address.</item>
/// <item><see cref="ProxyMode.Railway"/> and <see cref="ProxyMode.OneProxy"/>: the right-most
/// <c>X-Forwarded-For</c> entry, or the connection address when there is none.</item>
/// <item><see cref="ProxyMode.Cloudflare"/>: when the right-most entry is a Cloudflare address, the
/// request came through Cloudflare, which sets <c>CF-Connecting-IP</c> to the visitor. Use that.
/// Otherwise the right-most entry, as for Railway. A <c>CF-Connecting-IP</c> sent by somebody calling
/// the Railway address directly is ignored.</item>
/// </list>
/// </remarks>
public static class VisitorAddress
{
    public const string ForwardedForHeader = "X-Forwarded-For";
    public const string CloudflareHeader = "CF-Connecting-IP";

    /// <summary>
    /// Cloudflare's published ranges, from https://www.cloudflare.com/ips-v4 and /ips-v6, read
    /// 2026-09-14. A Cloudflare edge missing from here makes its visitors look like that edge, which
    /// is wrong but never lets a spoofed header through.
    /// </summary>
    internal static readonly IPNetwork[] CloudflareRanges =
    [
        .. new[]
        {
            "173.245.48.0/20", "103.21.244.0/22", "103.22.200.0/22", "103.31.4.0/22", "141.101.64.0/18",
            "108.162.192.0/18", "190.93.240.0/20", "188.114.96.0/20", "197.234.240.0/22", "198.41.128.0/17",
            "162.158.0.0/15", "104.16.0.0/13", "104.24.0.0/14", "172.64.0.0/13", "131.0.72.0/22",
            "2400:cb00::/32", "2606:4700::/32", "2803:f800::/32", "2405:b500::/32", "2405:8100::/32",
            "2a06:98c0::/29", "2c0f:f248::/32",
        }.Select(range => IPNetwork.Parse(range)),
    ];

    /// <summary>The visitor's address, read the way the <c>MODBOT_PROXY</c> on this server says.</summary>
    public static IPAddress? From(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);

        var environment = http.RequestServices?.GetService(typeof(ModbotEnvironment)) as ModbotEnvironment;
        return From(http, environment?.Proxy ?? ProxyMode.None);
    }

    public static IPAddress? From(HttpContext http, ProxyMode mode)
    {
        ArgumentNullException.ThrowIfNull(http);

        return Resolve(
            mode,
            http.Request.Headers[ForwardedForHeader],
            http.Request.Headers[CloudflareHeader],
            http.Connection.RemoteIpAddress);
    }

    /// <summary>The visitor's address, or null when not even the connection has one.</summary>
    /// <param name="mode">What sits in front of Modbot.</param>
    /// <param name="forwardedFor">Every <c>X-Forwarded-For</c> header value on the request.</param>
    /// <param name="cloudflare">Every <c>CF-Connecting-IP</c> header value on the request.</param>
    /// <param name="connection">The address the connection came from.</param>
    public static IPAddress? Resolve(
        ProxyMode mode,
        IReadOnlyList<string?> forwardedFor,
        IReadOnlyList<string?> cloudflare,
        IPAddress? connection)
    {
        ArgumentNullException.ThrowIfNull(forwardedFor);
        ArgumentNullException.ThrowIfNull(cloudflare);

        if (mode != ProxyMode.None && RightMost(forwardedFor) is { } edge)
        {
            // Cloudflare replaces CF-Connecting-IP with exactly one address, so two values or a
            // malformed one did not come from Cloudflare.
            if (mode == ProxyMode.Cloudflare
                && IsCloudflare(edge)
                && cloudflare.Count == 1
                && TryParse(cloudflare[0], out var visitor))
                return visitor;

            return edge;
        }

        return connection is null ? null : Normalise(connection);
    }

    public static bool IsCloudflare(IPAddress address) => CloudflareRanges.Any(range => range.Contains(address));

    /// <summary>The last entry across every <c>X-Forwarded-For</c> header, or null when it is not an address.</summary>
    private static IPAddress? RightMost(IReadOnlyList<string?> forwardedFor)
    {
        for (var i = forwardedFor.Count - 1; i >= 0; i--)
        {
            var entries = forwardedFor[i]?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (entries is { Length: > 0 })
                return TryParse(entries[^1], out var address) ? address : null;
        }

        return null;
    }

    private static bool TryParse(string? value, out IPAddress address)
    {
        address = IPAddress.None;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var text = value.Trim();

        // "203.0.113.9:4711" carries a port some proxies add. IPAddress.TryParse already accepts
        // the bracketed IPv6 form with a port.
        if (!IPAddress.TryParse(text, out var parsed))
        {
            var colon = text.LastIndexOf(':');
            if (colon <= 0 || text.IndexOf(':') != colon || !IPAddress.TryParse(text[..colon], out parsed))
                return false;
        }

        address = Normalise(parsed);
        return true;
    }

    /// <summary>An IPv4 address written as IPv6 (<c>::ffff:1.2.3.4</c>) is kept as the IPv4 address.</summary>
    private static IPAddress Normalise(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
