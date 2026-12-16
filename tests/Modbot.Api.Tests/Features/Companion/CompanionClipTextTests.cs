using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Features.Companion.Events;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Companion;

/// <summary>
/// The text of a saved clip, sent by the companion that saved it (clips design spec section 6): kept
/// only for a clip the device's owner reported, replaced by a second send, refused when too long.
/// Written, not run (Docker needed).
/// </summary>
[Collection(nameof(PostgresCollection))]
public class CompanionClipTextTests(PostgresFixture db)
{
    private const string Group = "grp_cats";

    private const string World = "wrld_4b34";

    private const string Instance = "39911";

    private const string Path = "/api/v1/companion/clip-texts";

    private const string ClipHash = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";

    private const string OtherHash = "60303ae22b998861bce3b28f33eec1be758a213c86c93c076dbe9f558c11c752";

    private static readonly DateTimeOffset Noon = new(2026, 9, 12, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(CompanionApiTestHost Host, string Token, string Moderator)> StartAsync()
    {
        await CompanionApiTestHost.ResetAsync(db, Ct);
        await using (var context = db.NewContext())
            await context.EvidenceClipTexts.ExecuteDeleteAsync(Ct);

        var host = await CompanionApiTestHost.StartAsync(db);
        await host.ConfigureGroupAsync(db, Group, Ct);
        var (token, _, moderator) = await host.PairModeratorAsync(Ct);

        return (host, token, moderator);
    }

    private static async Task ReportClipAsync(CompanionApiTestHost host, string token, string moderator, string hash)
    {
        var report = host.WithToken(HttpMethod.Post, "/api/v1/companion/events", token);
        report.Content = JsonContent.Create(new EventBatchDto(
            Guid.NewGuid().ToString("n"), "2026.9.0", 0, "good",
            [
                new CompanionEventDto(
                    Guid.NewGuid().ToString("n"), "ClipSaved", Noon, null, moderator, World, Instance, Group,
                    new Dictionary<string, string> { ["displayName"] = "Alex", ["clipHash"] = hash, ["clipBytes"] = "1000" }),
            ]));

        (await host.Client.SendAsync(report, Ct)).EnsureSuccessStatusCode();
    }

    private static async Task<HttpResponseMessage> SendTextAsync(
        CompanionApiTestHost host, string? token, string hash, string? text, string world = World, string instance = Instance)
    {
        using var request = host.WithToken(HttpMethod.Post, Path, token);
        request.Content = JsonContent.Create(new { hash, worldId = world, instanceId = instance, text });

        return await host.Client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task TheWordsOfAClipTheOwnerReportedAreKeptUnderItsFingerprint_AndASecondSendReplacesThem()
    {
        var (host, token, moderator) = await StartAsync();
        await using var _ = host;
        await ReportClipAsync(host, token, moderator, ClipHash);

        Assert.Equal(HttpStatusCode.NoContent, (await SendTextAsync(host, token, ClipHash, "[0:04] he said he would ban everyone")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendTextAsync(host, token, ClipHash, "[0:09] and then he left")).StatusCode);

        await using var context = db.NewContext();
        var row = await context.EvidenceClipTexts.SingleAsync(t => t.Hash == ClipHash, Ct);
        Assert.Equal("[0:09] and then he left", row.Text);
    }

    [Fact]
    public async Task AClipNobodyReportedKeepsNoWords()
    {
        var (host, token, moderator) = await StartAsync();
        await using var _ = host;
        await ReportClipAsync(host, token, moderator, ClipHash);

        var other = await SendTextAsync(host, token, OtherHash, "words for a clip never reported");
        var elsewhere = await SendTextAsync(host, token, ClipHash, "wrong instance", instance: "11111");

        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, elsewhere.StatusCode);

        await using var context = db.NewContext();
        Assert.False(await context.EvidenceClipTexts.AnyAsync(Ct));
    }

    [Fact]
    public async Task ADeviceCannotPutWordsUnderAClipItsOwnerDidNotReport()
    {
        var (host, token, moderator) = await StartAsync();
        await using var _ = host;
        await ReportClipAsync(host, token, moderator, ClipHash);

        var (otherToken, _, _) = await host.PairModeratorAsync(Ct);

        Assert.Equal(HttpStatusCode.NotFound, (await SendTextAsync(host, otherToken, ClipHash, "somebody else's clip")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendTextAsync(host, null, ClipHash, "no token")).StatusCode);

        await using var context = db.NewContext();
        Assert.False(await context.EvidenceClipTexts.AnyAsync(Ct));
    }

    [Fact]
    public async Task NothingIsKeptForNoWordsOrTooManyOfThem()
    {
        var (host, token, moderator) = await StartAsync();
        await using var _ = host;
        await ReportClipAsync(host, token, moderator, ClipHash);

        Assert.Equal(HttpStatusCode.BadRequest, (await SendTextAsync(host, token, ClipHash, "  ")).StatusCode);
        Assert.Equal(
            HttpStatusCode.RequestEntityTooLarge,
            (await SendTextAsync(host, token, ClipHash, new string('a', EvidenceClipText.MostCharacters + 1))).StatusCode);

        await using var context = db.NewContext();
        Assert.False(await context.EvidenceClipTexts.AnyAsync(Ct));
    }
}
