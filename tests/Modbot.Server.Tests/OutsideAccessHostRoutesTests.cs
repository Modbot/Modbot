using Modbot.Api.Features.OutsideAccess;
using Modbot.Server.Health;

namespace Modbot.Server.Tests;

/// <summary>
/// The addresses the host maps itself are in <see cref="OutsideAccessList"/> under the right names.
/// </summary>
/// <remarks>
/// The API's own anonymous routes are checked by walking the app (Modbot.Api.Tests). Program.cs
/// has no test entry point, so the host's health addresses are compared with the constants that
/// map them.
/// </remarks>
public sealed class OutsideAccessHostRoutesTests
{
    [Fact]
    public void TheHealthChecksAreListedAtTheAddressesTheHostMapsThemAt()
    {
        var health = OutsideAccessList.Groups.Single(group => group.Key == "health");

        Assert.Equal(
            [$"GET {HealthEndpoints.Live}", $"GET {HealthEndpoints.Ready}"],
            health.Routes.Select(route => route.Key).Order(StringComparer.Ordinal));
    }
}
