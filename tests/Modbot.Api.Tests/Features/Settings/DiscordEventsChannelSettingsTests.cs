using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Api.Features.Settings;
using Modbot.Api.Tests.Features.Audit;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;
using SettingsRow = Modbot.Core.Data.Entities.Settings;

namespace Modbot.Api.Tests.Features.Settings;

/// <summary>
/// Settings → Discord → Events channel: none to start; a channel saves and clears; and only somebody who
/// can change settings may save it.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class DiscordEventsChannelSettingsTests
{
    private const string Channel = "900";
    private const string Url = "/api/settings/discord-events-channel";

    private readonly PostgresFixture _db;

    public DiscordEventsChannelSettingsTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<SettingsRow> StoredAsync(ReadSurfaceTestHost host)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ModbotContext>().GetSettingsAsync(Ct);
    }

    [Fact]
    public async Task NothingChosen_IsNoChannel()
    {
        await using var host = await ReadSurfaceTestHost.StartAsync(_db);
        await host.ResetAsync(Ct);
        var cookie = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);

        var view = await host.GetJsonAsync<DiscordEventsChannelSettingsResponse>(Url, cookie, Ct);

        Assert.Null(view.ChannelId);
    }

    [Fact]
    public async Task AChannel_SavesAndClears()
    {
        await using var host = await ReadSurfaceTestHost.StartAsync(_db);
        await host.ResetAsync(Ct);
        var cookie = await host.SignedInAsync(ModbotPermissions.ManageSettings, Ct);

        var saved = await host.PutJsonAsync(Url, new { channelId = Channel }, cookie, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(Channel, (await StoredAsync(host)).EventsChannelId);

        var cleared = await host.PutJsonAsync(Url, new { channelId = "" }, cookie, Ct);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null((await StoredAsync(host)).EventsChannelId);
    }

    [Fact]
    public async Task SomebodyWithoutTheSettingsPermission_IsTurnedAway()
    {
        await using var host = await ReadSurfaceTestHost.StartAsync(_db);
        await host.ResetAsync(Ct);
        var viewer = await host.SignedInAsync(ModbotPermissions.ViewAuditLog | ModbotPermissions.ViewMembers, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, (await host.GetAsync(Url, viewer, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.PutJsonAsync(Url, new { channelId = Channel }, viewer, Ct)).StatusCode);
    }
}
