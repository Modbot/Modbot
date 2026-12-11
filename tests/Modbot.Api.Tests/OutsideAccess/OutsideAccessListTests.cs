using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Modbot.Api.Features.OutsideAccess;

namespace Modbot.Api.Tests.OutsideAccess;

/// <summary>
/// An address that answers without a sign-in must be in <see cref="OutsideAccessList"/>.
/// </summary>
/// <remarks>
/// <para>
/// The list drives the limits, the size caps, the risk warning and the owner's page, so a route
/// left off it would answer anybody with none of them. The routes are read from the framework's
/// own table after mapping, the same way <c>EveryRouteHasAnAccessRuleTests</c> does, so the check
/// covers what is shipped. No database and no Docker.
/// </para>
/// <para>
/// The host maps a few more addresses itself (health, the API reference, the app). They are
/// listed by hand with the owner <c>Host</c>, and this test leaves them out of the comparison.
/// </para>
/// </remarks>
public class OutsideAccessListTests
{
    [Fact]
    public void EveryAnonymousRouteIsListedAndEveryListedRouteExists()
    {
        var routes = ApiTestHost.MappedRoutes(companion: true);

        var anonymous = routes
            .Where(route => route.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .SelectMany(Keys)
            .ToList();

        // A walk that found nothing would pass for the wrong reason.
        Assert.True(anonymous.Count > 50, $"Only {anonymous.Count} anonymous routes were found, so the walk is not seeing the API.");

        var listed = OutsideAccessList.Routes
            .Where(route => route.Owner == OutsideRouteOwner.Api)
            .Select(route => route.Key)
            .ToList();

        var unlisted = anonymous.Except(listed).Order(StringComparer.Ordinal).ToList();
        var gone = listed.Except(anonymous).Order(StringComparer.Ordinal).ToList();

        Assert.True(
            unlisted.Count == 0,
            "These routes answer without a sign-in and are not in OutsideAccessList. Add each to a group with its "
            + "switch, limit and size cap:" + Environment.NewLine + string.Join(Environment.NewLine, unlisted));

        Assert.True(
            gone.Count == 0,
            "These routes are in OutsideAccessList but the app does not map them as anonymous routes:"
            + Environment.NewLine + string.Join(Environment.NewLine, gone));
    }

    [Fact]
    public void NoRouteIsListedTwice()
    {
        var twice = OutsideAccessList.Routes
            .GroupBy(route => route.Key)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToList();

        Assert.True(twice.Count == 0, "Listed more than once: " + string.Join(", ", twice));
    }

    [Fact]
    public void EveryGroupIsComplete()
    {
        var groups = OutsideAccessList.Groups;

        Assert.Equal(groups.Count, groups.Select(group => group.Key).Distinct().Count());

        foreach (var group in groups)
        {
            Assert.False(string.IsNullOrWhiteSpace(group.Key), "A group has no key.");
            Assert.False(string.IsNullOrWhiteSpace(group.Name), $"{group.Key} has no name.");
            Assert.NotEmpty(group.Routes);
            Assert.NotEmpty(group.Limits);
            Assert.All(group.Limits, limit =>
            {
                Assert.True(limit.Requests > 0, $"{group.Key} has a limit of no requests.");
                Assert.True(limit.Minutes > 0, $"{group.Key} has a limit over no minutes.");
            });
            Assert.All(group.Routes, route => Assert.True(
                route.BodyCap is null or > 0,
                $"{group.Key} {route.Key} has a size cap of {route.BodyCap}."));
        }
    }

    [Fact]
    public void ARouteWithABodyCapTakesABody()
    {
        var capped = OutsideAccessList.Routes.Where(route => route.BodyCap is not null);

        Assert.All(capped, route => Assert.NotEqual("GET", route.Method));
    }

    private static IEnumerable<string> Keys(RouteEndpoint route)
    {
        var methods = route.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [];
        var pattern = route.RoutePattern.RawText;

        return methods.Count == 0
            ? [$"ANY {OutsideRoute.Normal(pattern)}"]
            : methods.Select(method => $"{method} {OutsideRoute.Normal(pattern)}");
    }
}
