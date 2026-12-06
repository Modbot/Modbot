using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Companion;

/// <summary>
/// What the panel's Rules tab reads: the group's rules in the order and numbering the web page shows,
/// for a paired device and nobody else.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class CompanionRulesTests
{
    private readonly PostgresFixture _db;

    public CompanionRulesTests(PostgresFixture db) => _db = db;

    private static readonly DateTimeOffset Noon = new(2026, 9, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task TheRulesComeInOrderEachWithItsNumber()
    {
        var ct = TestContext.Current.CancellationToken;
        await CompanionApiTestHost.ResetAsync(_db, ct);
        await using var host = await CompanionApiTestHost.StartAsync(_db);
        await host.ConfigureGroupAsync(_db, "grp_cats", ct);
        var token = await host.PairDeviceAsync(ct);

        using (var scope = host.Services.CreateScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<ModbotContext>();
            database.ServerRules.AddRange(
                new ServerRule { Id = Guid.NewGuid(), Position = 20, Title = "No spamming", Text = "Once is enough.", CreatedAt = Noon, UpdatedAt = Noon },
                new ServerRule { Id = Guid.NewGuid(), Position = 10, Title = "Be kind", Text = "Treat people well.", CreatedAt = Noon, UpdatedAt = Noon });
            await database.SaveChangesAsync(ct);
        }

        var response = await host.Client.SendAsync(host.WithToken(HttpMethod.Get, "/api/v1/companion/rules", token), ct);
        response.EnsureSuccessStatusCode();
        var rules = (await response.Content.ReadFromJsonAsync<JsonArray>(ct))!;

        Assert.Equal(2, rules.Count);
        Assert.Equal(1, rules[0]!["number"]!.GetValue<int>());
        Assert.Equal("Be kind", rules[0]!["title"]!.GetValue<string>());
        Assert.Equal("Treat people well.", rules[0]!["text"]!.GetValue<string>());
        Assert.Equal(2, rules[1]!["number"]!.GetValue<int>());
        Assert.Equal("No spamming", rules[1]!["title"]!.GetValue<string>());
    }

    [Fact]
    public async Task ARequestWithNoDeviceTokenIsTurnedAway()
    {
        var ct = TestContext.Current.CancellationToken;
        await CompanionApiTestHost.ResetAsync(_db, ct);
        await using var host = await CompanionApiTestHost.StartAsync(_db);

        var response = await host.Client.GetAsync("/api/v1/companion/rules", ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
