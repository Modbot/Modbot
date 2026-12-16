using System.Collections.Frozen;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using Modbot.Api.Auth;
using Modbot.Api.Conventions;
using Modbot.Api.Features.Companion;
using Modbot.Core.Net;

namespace Modbot.Api.Features.OutsideAccess;

/// <summary>
/// Keeps one visitor from flooding what answers without a sign-in: each group of
/// <see cref="OutsideAccessList"/> is refused with a 429 once a visitor asks more often than the
/// group's limit.
/// </summary>
/// <remarks>
/// <para>
/// The limits are read from the list and nowhere else, like the size caps, so a group cannot be
/// added without one. The counting is <see cref="RequestLimit"/>.
/// </para>
/// <para>
/// <strong>Middleware, not an endpoint filter</strong>, for the reason the size caps are: a minimal
/// endpoint's filters run after its parameters are read, so a flood of JSON bodies would already
/// have been taken in before the first was refused. It also reaches what has no endpoint to hang a
/// filter on: the health checks, the API reference and the static files of the app.
/// </para>
/// <para>
/// <see cref="OutsideLimitKind.WrongTries"/> is not counted here: it is counted by the code that
/// knows a try was wrong (<see cref="WrongTries"/>), and a good Ko-fi or Patreon message is never
/// refused for a visitor's earlier failures.
/// </para>
/// </remarks>
public static class OutsideLimits
{
    private const string TheAppKey = "the-app";

    private const string ApiReferenceKey = "api-reference";

    /// <summary>Whoever has no address at all (the connection has none) shares one counter.</summary>
    public const string UnknownVisitor = "unknown";

    private static readonly FrozenDictionary<string, OutsideGroup> ByRoute = OutsideAccessList.Groups
        .SelectMany(group => group.Routes.Select(route => (route.Key, group)))
        .ToFrozenDictionary(entry => entry.Key, entry => entry.group);

    // The same addresses without the method, for a request the list gives no row for (a HEAD, a preflight).
    private static readonly FrozenDictionary<string, OutsideGroup> ByPattern = OutsideAccessList.Groups
        .SelectMany(group => group.Routes.Select(route => (Pattern: OutsideRoute.Normal(route.Pattern), group)))
        .GroupBy(entry => entry.Pattern)
        .ToFrozenDictionary(entries => entries.Key, entries => entries.First().group);

    private static OutsideGroup Group(string key) => OutsideAccessList.Groups.Single(group => group.Key == key);

    /// <summary>
    /// The group a request belongs to, or null when it is not one of the addresses that answer
    /// without a sign-in. A request that matched no endpoint is a file of the app or a 404, and is
    /// counted as the app.
    /// </summary>
    public static OutsideGroup? GroupOf(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.GetEndpoint() is not { } endpoint)
            return Group(TheAppKey);

        // The reference page serves more than the one address the list names (its script and the like).
        if (context.Request.Path.StartsWithSegments("/api/reference"))
            return Group(ApiReferenceKey);

        if (endpoint is not RouteEndpoint route)
            return null;

        var pattern = OutsideRoute.Normal(route.RoutePattern.RawText);

        if (ByRoute.TryGetValue($"{context.Request.Method} {pattern}", out var group)
            || ByPattern.TryGetValue(pattern, out group))
            return group;

        return null;
    }

    /// <summary>
    /// After routing, so the address the request matched is known, and before sign-in and the files
    /// of the app, so a refused request costs as little as can be.
    /// </summary>
    public static IApplicationBuilder UseOutsideLimits(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return app.Use(async (context, next) =>
        {
            if (GroupOf(context) is not { } group)
            {
                await next(context);
                return;
            }

            var limits = context.RequestServices.GetRequiredService<RequestLimit>();
            var visitor = VisitorAddress.From(context)?.ToString() ?? UnknownVisitor;
            var key = KeyOf(context);

            foreach (var limit in group.Limits)
            {
                foreach (var who in Counted(limit.Kind, context, visitor, key))
                {
                    var verdict = limits.Take(group.Key, who, limit.Requests, TimeSpan.FromMinutes(limit.Minutes));
                    if (verdict.Allowed)
                        continue;

                    if (verdict.LogIt)
                        LogRefusal(context, group, limit, visitor);

                    await RefuseAsync(context, verdict.RetryAfter);
                    return;
                }
            }

            await next(context);
        });
    }

    /// <summary>
    /// What a limit of this kind counts on this request: nothing, one thing, or two.
    /// </summary>
    private static IEnumerable<string> Counted(OutsideLimitKind kind, HttpContext context, string visitor, string? key)
    {
        switch (kind)
        {
            case OutsideLimitKind.EachVisitor:
                yield return $"visitor {visitor}";
                break;

            case OutsideLimitKind.EachVisitorWithoutKey:
                if (key is null)
                    yield return $"visitor without key {visitor}";
                break;

            case OutsideLimitKind.EachKey:
                if (key is not null)
                {
                    yield return $"key {key}";

                    // A made-up key is a new key each time. The visitor is counted too, at the same
                    // number, so inventing keys does not get past the limit of having none.
                    yield return $"visitor with key {visitor}";
                }

                break;

            case OutsideLimitKind.AllVisitors:
                yield return $"everyone {context.Request.Method} {OutsideRoute.Normal(context.Request.Path.Value)}";
                break;

            // Wrong tries are counted where a try is known to be wrong (WrongTries).
            case OutsideLimitKind.WrongTries:
                break;
        }
    }

    /// <summary>
    /// A fingerprint of the API key the request carries, in the header or in the <c>auth</c> cookie
    /// the proxy also reads, or null. Not the key: a hash, held in memory only.
    /// </summary>
    private static string? KeyOf(HttpContext context)
    {
        var token = ApiKeyAuthentication.BearerOf(context.Request);

        if (!ApiKeySecrets.LooksLikeKey(token))
            token = context.Request.Cookies["auth"];

        return ApiKeySecrets.LooksLikeKey(token) ? ApiKeySecrets.Hash(token!)[..16] : null;
    }

    internal static void LogRefusal(HttpContext context, OutsideGroup group, OutsideLimit limit, string visitor)
    {
        var log = context.RequestServices.GetRequiredService<ILogger<RequestLimit>>();

        if (group.LogsAddress)
        {
            log.LogWarning(
                "Refused a request to {Group}: more than {Requests} in {Minutes} minute(s) from {Address}",
                group.Key, limit.Requests, limit.Minutes, visitor);
        }
        else
        {
            log.LogWarning(
                "Refused a request to {Group}: more than {Requests} in {Minutes} minute(s) from one visitor",
                group.Key, limit.Requests, limit.Minutes);
        }
    }

    private static Task RefuseAsync(HttpContext context, TimeSpan retryAfter)
        => RefusalOf(context, retryAfter).ExecuteAsync(context);

    /// <summary>
    /// The 429 answer in the shape the route's own errors have, with <c>Retry-After</c> set. For a
    /// caller that decides a refusal itself (a wrong try over the limit).
    /// </summary>
    public static IResult RefusalOf(HttpContext context, TimeSpan retryAfter)
    {
        var seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        var sentence = $"Too many requests. Try again in {seconds} seconds.";

        context.Response.Headers[HeaderNames.RetryAfter] = seconds.ToString(CultureInfo.InvariantCulture);

        // The companion keeps its own error shape under /api/v1 (see Problems.Covers).
        if (context.Request.Path.StartsWithSegments("/api") && !Problems.Covers(context.Request.Path))
            return CompanionApiErrors.TooManyRequests(sentence);

        return new ProblemAnswer(sentence);
    }

    private sealed class ProblemAnswer(string sentence) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
            => Problems.WriteAsync(httpContext, StatusCodes.Status429TooManyRequests, sentence, Problems.TooManyRequests);
    }
}
