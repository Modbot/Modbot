using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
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

    [Fact]
    public void EveryGroupHasAtLeastOneLimitThatIsCountedForEveryRequest()
    {
        // A wrong-tries limit is counted where a try is known to be wrong, so a group with only that
        // could be flooded with requests that are never counted.
        foreach (var group in OutsideAccessList.Groups)
        {
            Assert.True(
                group.Limits.Any(limit => limit.Kind != OutsideLimitKind.WrongTries),
                $"{group.Key} has no limit that counts every request.");
        }
    }

    [Fact]
    public void EveryAnonymousRouteResolvesToItsGroup_ThroughTheMiddlewaresOwnLookup()
    {
        var wrong = new List<string>();

        var anonymous = ApiTestHost.MappedRoutes(companion: true)
            .Where(route => route.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .ToList();

        Assert.True(anonymous.Count > 50, $"Only {anonymous.Count} anonymous routes were found, so the walk is not seeing the API.");

        foreach (var route in anonymous)
        {
            foreach (var key in Keys(route))
            {
                var method = key[..key.IndexOf(' ')];
                var group = OutsideLimits.GroupOf(ContextFor(route, method, "/sample"));
                var expected = OutsideAccessList.Groups.SingleOrDefault(g => g.Routes.Any(r => r.Key == key));

                if (group is null || expected is null || group.Key != expected.Key)
                    wrong.Add($"{key}: resolves to {group?.Key ?? "nothing"}, listed under {expected?.Key ?? "nothing"}");
            }
        }

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    [Fact]
    public void EveryRouteTheHostServes_ResolvesToItsGroup()
    {
        var wrong = new List<string>();

        foreach (var group in OutsideAccessList.Groups)
        {
            foreach (var route in group.Routes.Where(route => route.Owner == OutsideRouteOwner.Host))
            {
                var context = new DefaultHttpContext();
                context.Request.Method = route.Method;

                // The static files have no endpoint of their own: a request that matched none is the app.
                if (route.Pattern == "wwwroot files")
                {
                    context.Request.Path = "/assets/app.js";
                }
                else
                {
                    context.Request.Path = route.Pattern.Contains('{') ? "/sample" : route.Pattern;
                    context.SetEndpoint(new RouteEndpoint(
                        _ => Task.CompletedTask, RoutePatternFactory.Parse(route.Pattern), 0, EndpointMetadataCollection.Empty, "test"));
                }

                var found = OutsideLimits.GroupOf(context);

                if (found?.Key != group.Key)
                    wrong.Add($"{route.Key}: resolves to {found?.Key ?? "nothing"}, listed under {group.Key}");
            }
        }

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    [Fact]
    public void ARequestThatMatchedNoEndpoint_IsCountedAsTheApp_AndANonListedEndpointIsNotCounted()
    {
        var none = new DefaultHttpContext();
        none.Request.Method = "GET";
        none.Request.Path = "/favicon.ico";

        Assert.Equal("the-app", OutsideLimits.GroupOf(none)?.Key);

        var unlisted = new DefaultHttpContext();
        unlisted.Request.Method = "GET";
        unlisted.Request.Path = "/api/not-listed";
        unlisted.SetEndpoint(new RouteEndpoint(
            _ => Task.CompletedTask, RoutePatternFactory.Parse("/api/not-listed"), 0, EndpointMetadataCollection.Empty, "test"));

        Assert.Null(OutsideLimits.GroupOf(unlisted));
    }

    private static DefaultHttpContext ContextFor(RouteEndpoint route, string method, string path)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.SetEndpoint(route);
        return context;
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
