using System.Collections.Frozen;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Modbot.Api.Conventions;
using Modbot.Api.Features.Companion;

namespace Modbot.Api.Features.OutsideAccess;

/// <summary>
/// Keeps what a stranger can send small: each address in <see cref="OutsideAccessList"/> that names
/// a size cap refuses a body over it.
/// </summary>
/// <remarks>
/// <para>
/// The caps are read from the list and nowhere else, so the list stays the one place a number is
/// written. An address with no cap there (a GET, or an upload that raises its own cap) is left
/// alone and gets the host's default, <see cref="HostDefault"/>.
/// </para>
/// <para>
/// This is middleware and not an endpoint filter because a minimal endpoint's filters run after
/// its parameters are read: by then a JSON body would already have been taken in whole.
/// </para>
/// <para>
/// A body that says it is too big is refused before a byte of it is read. One that does not say
/// (sent in pieces) is cut off by the server at the cap, and the refusal is answered here.
/// </para>
/// </remarks>
public static class OutsideBodyCaps
{
    /// <summary>
    /// The most body any request may have unless its endpoint raises the cap for itself: 1 MiB.
    /// The host sets it on the server; the endpoints that take uploads and imports raise their own.
    /// </summary>
    public const long HostDefault = 1024 * 1024;

    private static readonly FrozenDictionary<string, long> Caps = OutsideAccessList.Routes
        .Where(route => route.Owner == OutsideRouteOwner.Api && route.BodyCap is not null)
        .ToFrozenDictionary(route => route.Key, route => route.BodyCap!.Value);

    /// <summary>The cap the list gives a method and address, or null when it gives none.</summary>
    public static long? CapOf(string method, string? pattern)
        => Caps.TryGetValue($"{method} {OutsideRoute.Normal(pattern)}", out var cap) ? cap : null;

    /// <summary>
    /// After routing, so the address the request matched is known, and before sign-in, so a
    /// stranger's oversize body costs nothing.
    /// </summary>
    public static IApplicationBuilder UseOutsideBodyCaps(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return app.Use(async (context, next) =>
        {
            if (context.GetEndpoint() is not RouteEndpoint endpoint
                || CapOf(context.Request.Method, endpoint.RoutePattern.RawText) is not { } cap)
            {
                await next(context);
                return;
            }

            if (context.Request.ContentLength > cap)
            {
                await RefuseAsync(context, cap);
                return;
            }

            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = cap;

            try
            {
                await next(context);
            }
            catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge
                && !context.Response.HasStarted)
            {
                await RefuseAsync(context, cap);
            }
        });
    }

    private static Task RefuseAsync(HttpContext context, long cap)
    {
        var sentence = $"The body is larger than {cap} bytes.";

        // The companion keeps its own error shape under /api/v1 (see Problems.Covers).
        if (context.Request.Path.StartsWithSegments("/api") && !Problems.Covers(context.Request.Path))
            return CompanionApiErrors.TooLarge(sentence).ExecuteAsync(context);

        return Problems.WriteAsync(context, StatusCodes.Status413PayloadTooLarge, sentence, Problems.TooLarge);
    }
}
