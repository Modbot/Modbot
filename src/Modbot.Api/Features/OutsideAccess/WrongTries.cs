using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Core.Net;

namespace Modbot.Api.Features.OutsideAccess;

/// <summary>
/// Counts what a visitor got wrong (a bad secret, a bad device token) against the group's
/// <see cref="OutsideLimitKind.WrongTries"/> limit. Right tries are never counted.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="OutsideLimits"/> cannot do this one: a request is only known to be wrong once the
/// code that checks the secret has looked at it. So that code calls <see cref="Record"/> after a
/// wrong try, and <see cref="Refused"/> before it where it wants a visitor who already tried too
/// often turned away.
/// </para>
/// <para>
/// Ko-fi and Patreon only <see cref="Record"/>: a good message is answered whatever the visitor did
/// a minute ago, and only a wrong secret from a visitor over the limit is answered 429 instead of 401.
/// </para>
/// </remarks>
public static class WrongTries
{
    /// <summary>Whether this visitor has already got too many tries wrong in this group. Counts nothing.</summary>
    public static RequestLimitVerdict Refused(HttpContext context)
        => Judge(context, count: false);

    /// <summary>Counts one wrong try from this visitor, and says whether it was one too many.</summary>
    public static RequestLimitVerdict Record(HttpContext context)
        => Judge(context, count: true);

    private static RequestLimitVerdict Judge(HttpContext context, bool count)
    {
        ArgumentNullException.ThrowIfNull(context);

        var allowed = new RequestLimitVerdict(true, TimeSpan.Zero, false);

        if (OutsideLimits.GroupOf(context) is not { } group)
            return allowed;

        var wrong = group.Limits.Where(l => l.Kind == OutsideLimitKind.WrongTries).ToList();
        if (wrong.Count == 0)
            return allowed;

        var limits = context.RequestServices.GetRequiredService<RequestLimit>();
        var visitor = VisitorAddress.From(context)?.ToString() ?? OutsideLimits.UnknownVisitor;

        foreach (var limit in wrong)
        {
            var who = $"wrong tries {visitor}";
            var window = TimeSpan.FromMinutes(limit.Minutes);

            // Counting a try that is over the limit refuses it and stores nothing, so a visitor
            // that keeps guessing never waits longer than one window.
            var verdict = count
                ? limits.Take(group.Key, who, limit.Requests, window)
                : limits.Check(group.Key, who, limit.Requests, window);

            if (verdict.Allowed)
                continue;

            if (verdict.LogIt)
                OutsideLimits.LogRefusal(context, group, limit, visitor);

            return verdict;
        }

        return allowed;
    }
}
