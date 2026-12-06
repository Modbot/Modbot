using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Api.Features.Companion.Alerts;
using Modbot.Api.Features.Companion.HeadsUps;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Companion;

/// <summary>
/// Who is told at once about a heads-up: an Ask for help skips a device whose moderators have all
/// been away for five minutes, and everything else still reaches it.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class HeadsUpAwayTests
{
    private readonly PostgresFixture _db;

    public HeadsUpAwayTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // On a fresh database the settings row is made here, before the app starts, so the app's own
    // start-up and ConfigureGroupAsync do not both try to make it.
    private async Task MakeSettingsAsync()
    {
        await using var context = _db.NewContext();
        await context.GetSettingsAsync(Ct);
    }

    private const string Group = "grp_cats";
    private const string World = "wrld_4b34";

    private async Task<(Guid Asker, Guid Away, Guid Present, HeadsUpSignal Signal, Func<string, string, Task<HttpStatusCode>> Place)>
        StandingAsync(CompanionApiTestHost host, string instance)
    {
        await host.ConfigureGroupAsync(_db, Group, Ct);

        var (askerToken, asker) = await PairAsync(host);
        var (_, away) = await PairAsync(host);
        var (_, present) = await PairAsync(host);

        var locations = host.Services.GetRequiredService<DeviceLocations>();
        var now = host.Clock.UtcNow;

        locations.Record(asker, instance, now, World);
        locations.Record(present, instance, now, World);

        // One account on the away device, away for six minutes by the time of the request.
        locations.RecordReport(away, instance, now, World, "usr_away");
        locations.RecordAway(away, instance, now, World, "usr_away", away: true, since: now.AddMinutes(-6));

        async Task<HttpStatusCode> Place(string kind, string extra)
        {
            using var request = host.WithToken(HttpMethod.Post, "/api/v1/companion/heads-ups", askerToken);
            request.Content = JsonContent.Create(new PlaceHeadsUpRequest(
                instance, World, kind, null, null, kind == "ask_for_help" ? null : extra, kind == "ask_for_help" ? extra : null));

            using var response = await host.Client.SendAsync(request, Ct);
            return response.StatusCode;
        }

        return (asker, away, present, host.Services.GetRequiredService<HeadsUpSignal>(), Place);
    }

    private static async Task<(string Token, Guid DeviceId)> PairAsync(CompanionApiTestHost host)
    {
        var owner = await host.CreateOwnerAsync(ModbotPermissions.PairCompanion, Ct);
        return await host.PairDeviceToAsync(owner.Id, Ct);
    }

    [Fact]
    public async Task AskForHelp_IsNotSentAtOnceToADeviceAwayForFiveMinutes()
    {
        await CompanionApiTestHost.ResetAsync(_db, Ct);
        await MakeSettingsAsync();
        await using var host = await CompanionApiTestHost.StartAsync(_db);
        var (_, away, present, signal, place) = await StandingAsync(host, "50101");

        Assert.Equal(HttpStatusCode.OK, await place("ask_for_help", "Entrance"));

        Assert.Equal(1, signal.VersionOf(present));
        Assert.Equal(0, signal.VersionOf(away));
    }

    [Fact]
    public async Task AnyOtherHeadsUp_StillReachesTheAwayDevice()
    {
        await CompanionApiTestHost.ResetAsync(_db, Ct);
        await MakeSettingsAsync();
        await using var host = await CompanionApiTestHost.StartAsync(_db);
        var (_, away, present, signal, place) = await StandingAsync(host, "50102");

        Assert.Equal(HttpStatusCode.OK, await place("pin", "Mind the door"));

        Assert.Equal(1, signal.VersionOf(present));
        Assert.Equal(1, signal.VersionOf(away));
    }
}
