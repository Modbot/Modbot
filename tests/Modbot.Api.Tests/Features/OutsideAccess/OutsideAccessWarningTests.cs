using System.Net;
using Modbot.Api.Features.OutsideAccess;
using Modbot.Api.Tests.Features.Onboarding;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;
using SettingsRow = Modbot.Core.Data.Entities.Settings;

namespace Modbot.Api.Tests.Features.OutsideAccess;

/// <summary>
/// The outside access warning (outside exposure plan, Part 2): a warned feature is refused until an
/// Administrator accepts, taking it back turns them all off, the first pairing code and the setup
/// wizard's public address ask for the same acceptance.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class OutsideAccessWarningTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Risk = "/api/settings/outside-risk";

    private async Task<ApiTestHost> FreshHostAsync()
    {
        await ApiTestHost.ResetDeploymentAsync(db, Ct);
        return await ApiTestHost.StartAsync(db, companion: true);
    }

    private static async Task<SettingsRow> ReadSettingsAsync(PostgresFixture fixture)
    {
        await using var context = fixture.NewContext();
        return await context.GetSettingsAsync(Ct);
    }

    [Fact]
    public async Task TurningOnTheMcpServer_IsRefusedUntilAccepted_ThenWorks()
    {
        await using var host = await FreshHostAsync();
        var (_, admin) = await host.SignedInAsync(ModbotPermissions.Administrator, Ct);

        var refused = await host.SendJsonAsync(HttpMethod.Put, "/api/mcp/settings", new { enabled = true }, admin, Ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(OutsideAccessWarning.NotAccepted, (await ApiTestHost.BodyOf(refused, Ct)).GetProperty("error").GetString());
        Assert.False((await ReadSettingsAsync(db)).McpServerEnabled);

        Assert.Equal(HttpStatusCode.OK, (await host.SendJsonAsync(HttpMethod.Put, Risk, new { accepted = true }, admin, Ct)).StatusCode);

        var allowed = await host.SendJsonAsync(HttpMethod.Put, "/api/mcp/settings", new { enabled = true }, admin, Ct);
        Assert.True(allowed.IsSuccessStatusCode, allowed.StatusCode.ToString());
        Assert.True((await ReadSettingsAsync(db)).McpServerEnabled);

        var accepted = Assert.Single(await host.FactsAsync(FactType.OutsideAccessAccepted, OutsideAccessWarning.FactSubject, Ct));
        Assert.Equal(OutsideAccessWarning.Version, ApiTestHost.DataOf(accepted).GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task AFeatureAlreadyOn_ShowsAsNotAccepted_AndSavingItAgainIsNotRefused()
    {
        await using var host = await FreshHostAsync();
        var (_, admin) = await host.SignedInAsync(ModbotPermissions.Administrator, Ct);

        // On from before the warning existed: the upgrade case.
        await using (var context = db.NewContext())
        {
            var settings = await context.GetSettingsAsync(Ct);
            settings.McpServerEnabled = true;
            await context.SaveChangesAsync(Ct);
        }

        var read = await host.SendJsonAsync(HttpMethod.Get, Risk, null, admin, Ct);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var risk = await ApiTestHost.BodyOf(read, Ct);
        Assert.False(risk.GetProperty("accepted").GetBoolean());
        Assert.Contains("MCP server", risk.GetProperty("on").EnumerateArray().Select(n => n.GetString()));

        var saved = await host.SendJsonAsync(HttpMethod.Put, "/api/mcp/settings", new { enabled = true }, admin, Ct);
        Assert.True(saved.IsSuccessStatusCode, saved.StatusCode.ToString());
        Assert.True((await ReadSettingsAsync(db)).McpServerEnabled);
    }

    [Fact]
    public async Task OnlyAnAdministrator_MayAcceptOrTakeBack()
    {
        await using var host = await FreshHostAsync();
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendJsonAsync(HttpMethod.Put, Risk, new { accepted = true }, manager, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendJsonAsync(HttpMethod.Put, Risk, new { accepted = false }, manager, Ct)).StatusCode);
        Assert.Null((await ReadSettingsAsync(db)).OutsideAccessAcceptedAt);
    }

    [Fact]
    public async Task TakingBack_TurnsEveryWarnedFeatureOff_AndRecordsIt()
    {
        await using var host = await FreshHostAsync();
        var (_, admin) = await host.SignedInAsync(ModbotPermissions.Administrator, Ct);

        Assert.Equal(HttpStatusCode.OK, (await host.SendJsonAsync(HttpMethod.Put, Risk, new { accepted = true }, admin, Ct)).StatusCode);

        await using (var context = db.NewContext())
        {
            var settings = await context.GetSettingsAsync(Ct);
            settings.McpServerEnabled = true;
            settings.VRChatProxyEnabled = true;
            settings.CalendarPublicFeed = true;
            settings.KofiOn = true;
            settings.PatreonOn = true;
            settings.PublicAddress = "https://modbot.example.com";
            await context.SaveChangesAsync(Ct);
        }

        Assert.Equal(HttpStatusCode.OK, (await host.SendJsonAsync(HttpMethod.Put, Risk, new { accepted = false }, admin, Ct)).StatusCode);

        var after = await ReadSettingsAsync(db);
        Assert.Null(after.OutsideAccessAcceptedAt);
        Assert.Null(after.OutsideAccessWarningVersion);
        Assert.False(after.McpServerEnabled);
        Assert.False(after.VRChatProxyEnabled);
        Assert.False(after.CalendarPublicFeed);
        Assert.False(after.KofiOn);
        Assert.False(after.PatreonOn);
        Assert.Null(after.PublicAddress);

        var withdrawn = Assert.Single(await host.FactsAsync(FactType.OutsideAccessWithdrawn, OutsideAccessWarning.FactSubject, Ct));
        var turnedOff = ApiTestHost.DataOf(withdrawn).GetProperty("turnedOff").EnumerateArray().Select(n => n.GetString()).ToList();
        Assert.Contains("MCP server", turnedOff);
        Assert.Contains("VRChat proxy", turnedOff);
        Assert.Contains("Public calendar feed", turnedOff);
        Assert.Contains("Ko-fi", turnedOff);
        Assert.Contains("Patreon", turnedOff);
        Assert.Contains("Public address", turnedOff);

        // And each switch is refused again until it is accepted again.
        Assert.Equal(HttpStatusCode.Conflict, (await host.SendJsonAsync(HttpMethod.Put, "/api/mcp/settings", new { enabled = true }, admin, Ct)).StatusCode);
    }

    [Fact]
    public async Task TheFirstPairingCode_NeedsTheAcceptance_ButLaterCodesDoNot()
    {
        await using var host = await FreshHostAsync();
        var (pairerUser, pairer) = await host.SignedInAsync(ModbotPermissions.PairCompanion, Ct);

        // No companion was ever paired here (each test class has a database of its own).
        Assert.Equal(HttpStatusCode.Conflict, (await host.SendJsonAsync(
            HttpMethod.Post, "/api/companion-devices/pairing-code", null, pairer, Ct)).StatusCode);

        // Once a companion is paired, more codes are not guarded.
        await using (var context = db.NewContext())
        {
            context.CompanionDevices.Add(new CompanionDeviceRecord
            {
                Id = Guid.NewGuid(),
                TokenHash = Guid.NewGuid().ToString("N"),
                CompanionVersion = "2026.12.0",
                Platform = "windows",
                IssuedToUserId = pairerUser.Id,
                IssuedAt = host.Clock.UtcNow,
            });
            await context.SaveChangesAsync(Ct);
        }

        Assert.Equal(HttpStatusCode.OK, (await host.SendJsonAsync(
            HttpMethod.Post, "/api/companion-devices/pairing-code", null, pairer, Ct)).StatusCode);

        // Taking the acceptance back refuses new codes again, paired companions or not.
        var (_, admin) = await host.SignedInAsync(ModbotPermissions.Administrator, Ct);
        Assert.Equal(HttpStatusCode.OK, (await host.SendJsonAsync(HttpMethod.Put, Risk, new { accepted = true }, admin, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.SendJsonAsync(HttpMethod.Put, Risk, new { accepted = false }, admin, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await host.SendJsonAsync(
            HttpMethod.Post, "/api/companion-devices/pairing-code", null, pairer, Ct)).StatusCode);
    }

    [Fact]
    public async Task TheSetupWizard_AsksForTheAcceptance_WithAPublicAddress()
    {
        await using var host = await OnboardingTestContext.FreshAsync(db, null, Ct);

        // A private address needs nothing.
        Assert.Equal(HttpStatusCode.OK, (await host.PostAsync(
            "/api/onboarding/integrations", new { publicAddress = "http://localhost:8080" }, cookie: null, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await host.PostAsync(
            "/api/onboarding/integrations", new { publicAddress = "https://modbot.example.com" }, cookie: null, Ct)).StatusCode);
        Assert.Equal("http://localhost:8080", (await ReadSettingsAsync(db)).PublicAddress);

        Assert.Equal(HttpStatusCode.OK, (await host.PostAsync(
            "/api/onboarding/integrations",
            new { publicAddress = "https://modbot.example.com", acceptOutsideAccess = true },
            cookie: null,
            Ct)).StatusCode);

        var after = await ReadSettingsAsync(db);
        Assert.Equal("https://modbot.example.com", after.PublicAddress);
        Assert.True(OutsideAccessWarning.IsAccepted(after));
        Assert.Null(after.OutsideAccessAcceptedByUserId);
        Assert.Single(await host.FactsAsync(FactType.OutsideAccessAccepted, OutsideAccessWarning.FactSubject, Ct));
    }

    [Fact]
    public async Task AfterSetup_OnlyAnAdministrator_MayAcceptThroughTheWizardStep()
    {
        var (host, _) = await OnboardingTestContext.SetUpAsync(db, null, Ct);
        await using var running = host;
        var (_, manager) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);

        Assert.Equal(HttpStatusCode.Conflict, (await host.PostAsync(
            "/api/onboarding/integrations",
            new { publicAddress = "https://modbot.example.com", acceptOutsideAccess = true },
            manager,
            Ct)).StatusCode);

        Assert.False(OutsideAccessWarning.IsAccepted(await ReadSettingsAsync(db)));
    }
}
