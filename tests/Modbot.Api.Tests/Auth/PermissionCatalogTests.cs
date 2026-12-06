using Modbot.Api.Auth;
using Modbot.Core.Data.Entities;

namespace Modbot.Api.Tests.Auth;

public class PermissionCatalogTests
{
    /// <summary>
    /// A permission the catalogue does not describe is one no role can be given and no page can
    /// gate on: <c>NamesOf</c> never emits it and <c>Parse</c> refuses it. The enum is where new
    /// flags get added, so this is the test that notices when the catalogue was forgotten.
    /// </summary>
    [Fact]
    public void EveryPermissionFlagIsDescribed()
    {
        var described = PermissionCatalog.All.Select(p => (ModbotPermissions)p.Value).ToHashSet();

        var missing = Enum.GetValues<ModbotPermissions>()
            .Where(flag => flag != ModbotPermissions.None && flag != ModbotPermissions.Warn && !described.Contains(flag))
            .Select(flag => flag.ToString())
            .ToList();

        Assert.True(missing.Count == 0, $"Not in PermissionCatalog: {string.Join(", ", missing)}");
    }

    /// <summary>
    /// Nothing in Modbot checks this permission yet, so the Roles page must not promise what it
    /// does. When a feature starts using it, this test is the place to change.
    /// </summary>
    [Fact]
    public void APermissionNothingUsesYetSaysItDoesNothing()
    {
        var permission = PermissionCatalog.All.Single(p => p.Name == nameof(ModbotPermissions.BulkAction));

        Assert.Equal("Does nothing.", permission.Description);
    }

    [Fact]
    public void WarnIsNotOnTheRoleScreens()
    {
        Assert.DoesNotContain(PermissionCatalog.All, p => p.Name == nameof(ModbotPermissions.Warn));
    }

    [Fact]
    public void TheOldWarnNameIsAcceptedAndIgnored()
    {
        var parsed = PermissionCatalog.Parse(["Warn"], out var error);

        Assert.Null(error);
        Assert.Equal(ModbotPermissions.None, parsed);

        var withOthers = PermissionCatalog.Parse(["Warn", "Kick"], out var otherError);

        Assert.Null(otherError);
        Assert.Equal(ModbotPermissions.Kick, withOthers);
    }

    [Fact]
    public void AStoredWarnBitIsNotListed()
    {
        var names = PermissionCatalog.NamesOf(ModbotPermissions.Warn | ModbotPermissions.Kick);

        Assert.Equal([nameof(ModbotPermissions.Kick)], names);
    }

    [Fact]
    public void TheModeratorPresetHasNoWarnBit()
    {
        Assert.False(BuiltInRoles.ModeratorPermissions.HasFlag(ModbotPermissions.Warn));
    }

    [Fact]
    public void PairACompanionIsDescribedUnderModeration()
    {
        var pair = Assert.Single(PermissionCatalog.All, p => p.Name == nameof(ModbotPermissions.PairCompanion));

        Assert.Equal("Pair a companion", pair.Label);
        Assert.Equal("Moderation", pair.Group);
        Assert.Equal(ModbotPermissions.PairCompanion, PermissionCatalog.Parse(["PairCompanion"], out var error));
        Assert.Null(error);
    }

    [Fact]
    public void TheAvailabilityPermissionsAreDescribedUnderOneHeading_AndParse()
    {
        var enter = Assert.Single(PermissionCatalog.All, p => p.Name == nameof(ModbotPermissions.EnterAvailability));
        var view = Assert.Single(PermissionCatalog.All, p => p.Name == nameof(ModbotPermissions.ViewAvailability));

        Assert.Equal("Enter availability", enter.Label);
        Assert.Equal("See availability", view.Label);
        Assert.Equal("Availability", enter.Group);
        Assert.Equal("Availability", view.Group);

        var parsed = PermissionCatalog.Parse(["EnterAvailability", "ViewAvailability"], out var error);

        Assert.Null(error);
        Assert.Equal(ModbotPermissions.EnterAvailability | ModbotPermissions.ViewAvailability, parsed);
    }

    [Fact]
    public void TheReportPermissionsAreDescribedUnderModeration_AndParse()
    {
        var view = Assert.Single(PermissionCatalog.All, p => p.Name == nameof(ModbotPermissions.ViewReports));
        var handle = Assert.Single(PermissionCatalog.All, p => p.Name == nameof(ModbotPermissions.HandleReports));

        Assert.Equal("See reports", view.Label);
        Assert.Equal("Handle reports", handle.Label);
        Assert.Equal("Moderation", view.Group);
        Assert.Equal("Moderation", handle.Group);

        var parsed = PermissionCatalog.Parse(["ViewReports", "HandleReports"], out var error);

        Assert.Null(error);
        Assert.Equal(ModbotPermissions.ViewReports | ModbotPermissions.HandleReports, parsed);
    }

    [Fact]
    public void NamesRoundTripThroughParse()
    {
        var held = ModbotPermissions.Ban | ModbotPermissions.EditAgeVerification | ModbotPermissions.ViewProfile;

        var parsed = PermissionCatalog.Parse(PermissionCatalog.NamesOf(held), out var error);

        Assert.Null(error);
        Assert.Equal(held, parsed);
    }
}
