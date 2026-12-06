using System.Net;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Settings;

/// <summary>Settings → Discord → Message log: off until a channel is saved, and changing it needs Change settings.</summary>
[Collection(nameof(PostgresCollection))]
public class DiscordMessageLogSettingsTests
{
    private const string Path = "/api/settings/discord-message-log";

    private readonly PostgresFixture _db;

    public DiscordMessageLogSettingsTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WithoutChangeSettings_ItIsRefused()
    {
        await using var host = await ApiTestHost.StartAsync(_db);
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ViewProfile, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendJsonAsync(HttpMethod.Get, Path, null, cookie, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.SendJsonAsync(HttpMethod.Put, Path, new { channelId = "777" }, cookie, Ct)).StatusCode);
    }

    [Fact]
    public async Task ItIsOffByDefault_ASavedChannelIsKept_AndAnEmptyOneTurnsItOff()
    {
        await ApiTestHost.ResetDeploymentAsync(_db, Ct);
        await using var host = await ApiTestHost.StartAsync(_db);
        var (_, cookie) = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);

        var body = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, Path, null, cookie, Ct), Ct);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, body.GetProperty("channelId").ValueKind);

        var saved = await host.SendJsonAsync(HttpMethod.Put, Path, new { channelId = " 777 " }, cookie, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        body = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, Path, null, cookie, Ct), Ct);
        Assert.Equal("777", body.GetProperty("channelId").GetString());

        await host.SendJsonAsync(HttpMethod.Put, Path, new { channelId = "" }, cookie, Ct);

        body = await ApiTestHost.BodyOf(await host.SendJsonAsync(HttpMethod.Get, Path, null, cookie, Ct), Ct);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, body.GetProperty("channelId").ValueKind);
    }
}
