using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Api.Features.Companion.HealthReports;
using Modbot.Api.Features.Health;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.Companion;

/// <summary>
/// A companion's health report: who may send one, how often, how big, and what is kept of it.
/// Written, not run (Docker needed).
/// </summary>
[Collection(nameof(PostgresCollection))]
public class CompanionHealthReportTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Path = "/api/v1/companion/health";

    private async Task<(CompanionApiTestHost Host, string Token, Guid DeviceId)> StartPairedAsync()
    {
        await CompanionApiTestHost.ResetAsync(db, Ct);

        var host = await CompanionApiTestHost.StartAsync(db);
        var owner = await host.CreateOwnerAsync(ModbotPermissions.PairCompanion, Ct);
        var (token, deviceId) = await host.PairDeviceToAsync(owner.Id, Ct);

        return (host, token, deviceId);
    }

    /// <summary>A plain report, with any of its fields changed.</summary>
    private static Dictionary<string, object?> Body(params (string Key, object? Value)[] change)
    {
        var body = new Dictionary<string, object?>
        {
            ["paused"] = false,
            ["turnedOff"] = false,
            ["closing"] = false,
            ["logReading"] = "healthy",
            ["clips"] = "recording",
            ["microphone"] = "listening",
            ["microphoneMissing"] = false,
            ["overlay"] = "on",
            ["liveLink"] = "live",
            ["waiting"] = 3,
            ["errors"] = Array.Empty<object>(),
        };

        foreach (var (key, value) in change)
            body[key] = value;

        return body;
    }

    private static object Line(DateTimeOffset at, string level, string what) => new
    {
        at,
        level,
        area = "clips",
        what,
        kind = "IOException",
        times = 1,
    };

    private static async Task<HttpResponseMessage> PostAsync(CompanionApiTestHost host, string? token, object body)
    {
        using var request = host.WithToken(HttpMethod.Post, Path, token);
        request.Content = JsonContent.Create(body);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<List<CompanionErrorRecord>> LinesAsync(CompanionApiTestHost host, Guid deviceId)
    {
        await using var context = host.Database;
        return await context.CompanionErrors.AsNoTracking()
            .Where(e => e.DeviceId == deviceId)
            .OrderByDescending(e => e.At)
            .ToListAsync(Ct);
    }

    private static async Task<CompanionHealthRecord> RowAsync(CompanionApiTestHost host, Guid deviceId)
    {
        await using var context = host.Database;
        return await context.CompanionHealth.AsNoTracking().SingleAsync(h => h.DeviceId == deviceId, Ct);
    }

    [Fact]
    public async Task WithoutAToken_ItIsRefused()
    {
        var (host, _, _) = await StartPairedAsync();
        await using var _ = host;

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(host, null, Body())).StatusCode);
    }

    [Fact]
    public async Task ARevokedDevice_IsRefused_AndNothingIsKept()
    {
        var (host, token, deviceId) = await StartPairedAsync();
        await using var _ = host;

        await using (var context = host.Database)
        {
            var now = host.Clock.UtcNow;
            await context.CompanionDevices.Where(d => d.Id == deviceId)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.RevokedAt, now), Ct);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(host, token, Body())).StatusCode);

        await using var check = host.Database;
        Assert.False(await check.CompanionHealth.AnyAsync(h => h.DeviceId == deviceId, Ct));
    }

    [Fact]
    public async Task AReport_IsTaken_AndTheReadShowsIt()
    {
        var (host, token, deviceId) = await StartPairedAsync();
        await using var _ = host;

        var at = host.Clock.UtcNow.AddMinutes(-2);
        var response = await PostAsync(host, token, Body(("errors", new[] { Line(at, "warning", "Could not read the folder") })));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        await using var context = host.Database;
        var list = await CompanionHealthEndpoints.ReadAsync(
            host.Services.GetRequiredService<CompanionHealthMemory>(), context, host.Clock.UtcNow, Ct);

        var item = Assert.Single(list.Companions, c => c.DeviceId == deviceId);
        Assert.Equal(host.Clock.UtcNow, item.LastHeard);
        Assert.Equal("healthy", item.LogReading);
        Assert.Equal("recording", item.Clips);
        Assert.Equal("listening", item.Microphone);
        Assert.Equal("on", item.Overlay);
        Assert.Equal("live", item.LiveLink);
        Assert.Equal(3, item.Waiting);

        var line = Assert.Single(item.Errors);
        Assert.Equal("warning", line.Level);
        Assert.Equal("Could not read the folder", line.What);
    }

    [Fact]
    public async Task ABodyOverEightKilobytes_IsRefusedWith413_AndNothingIsKept()
    {
        var (host, token, deviceId) = await StartPairedAsync();
        await using var _ = host;

        var response = await PostAsync(host, token, Body(("clips", new string('x', 9000))));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);

        await using var context = host.Database;
        Assert.False(await context.CompanionHealth.AnyAsync(h => h.DeviceId == deviceId, Ct));
    }

    [Fact]
    public async Task ASecondReportWithinTenSeconds_IsRefusedWith429_AndTakenAgainAfterTheGap()
    {
        var (host, token, _) = await StartPairedAsync();
        await using var _ = host;

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(host, token, Body())).StatusCode);

        host.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostAsync(host, token, Body())).StatusCode);

        host.Clock.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(host, token, Body())).StatusCode);
    }

    [Theory]
    [InlineData("paused")]
    [InlineData("turnedOff")]
    [InlineData("closing")]
    public async Task AFinalReport_IsTakenWithinTenSeconds_AndItsFlagIsStored(string flag)
    {
        var (host, token, deviceId) = await StartPairedAsync();
        await using var _ = host;

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(host, token, Body())).StatusCode);

        host.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(host, token, Body((flag, true)))).StatusCode);

        var row = await RowAsync(host, deviceId);
        Assert.Equal(flag == "paused", row.Paused);
        Assert.Equal(flag == "turnedOff", row.TurnedOff);
        Assert.Equal(flag == "closing", row.Closing);
        Assert.Equal(host.Clock.UtcNow, row.ReportedAt);
    }

    [Fact]
    public async Task EveryTextFieldIsTrimmedToItsLimit()
    {
        var (host, token, deviceId) = await StartPairedAsync();
        await using var _ = host;

        var at = host.Clock.UtcNow.AddMinutes(-1);
        var oversize = new
        {
            at,
            level = "error",
            area = "  " + new string('a', 40) + "  ",
            what = "  " + new string('w', 200) + "  ",
            kind = "  " + new string('k', 100) + "  ",
            times = 2,
        };

        var response = await PostAsync(
            host,
            token,
            Body(("logReading", "  healthy  "), ("clips", new string('c', 50)), ("errors", new[] { oversize })));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        var row = await RowAsync(host, deviceId);
        Assert.Equal("healthy", row.LogReading);
        Assert.Equal(32, row.Clips.Length);

        var line = Assert.Single(await LinesAsync(host, deviceId));
        Assert.Equal(new string('a', 32), line.Area);
        Assert.Equal(new string('w', 120), line.What);
        Assert.Equal(new string('k', 64), line.Kind);
    }

    [Fact]
    public async Task ALineWithAnUnknownLevel_IsDropped()
    {
        var (host, token, deviceId) = await StartPairedAsync();
        await using var _ = host;

        var at = host.Clock.UtcNow.AddMinutes(-1);
        var lines = new object[]
        {
            Line(at, "warning", "kept one"),
            Line(at.AddSeconds(-1), "info", "dropped info"),
            Line(at.AddSeconds(-2), "ERROR", "kept two"),
            Line(at.AddSeconds(-3), "fatal", "dropped fatal"),
            Line(at.AddSeconds(-4), "", "dropped empty"),
        };

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(host, token, Body(("errors", lines)))).StatusCode);

        var kept = await LinesAsync(host, deviceId);
        Assert.Equal(["kept one", "kept two"], kept.Select(l => l.What).ToArray());
        Assert.Equal(["warning", "error"], kept.Select(l => l.Level).ToArray());
    }

    [Fact]
    public async Task OnlyTwentyLinesAreReadFromOneReport()
    {
        var (host, token, deviceId) = await StartPairedAsync();
        await using var _ = host;

        var at = host.Clock.UtcNow;
        var lines = Enumerable.Range(0, 25)
            .Select(i => Line(at.AddMinutes(-i), "warning", $"line {i}"))
            .ToArray();

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(host, token, Body(("errors", lines)))).StatusCode);

        Assert.Equal(20, (await LinesAsync(host, deviceId)).Count);
    }

    [Fact]
    public async Task AtMostFiftyLinesAreKept_TheNewestOnes()
    {
        var (host, token, deviceId) = await StartPairedAsync();
        await using var _ = host;

        var at = host.Clock.UtcNow;

        // Three reports of twenty: sixty lines, each older than the one before it.
        for (var report = 0; report < 3; report++)
        {
            var lines = Enumerable.Range(report * 20, 20)
                .Select(i => Line(at.AddMinutes(-i), "warning", $"line {i}"))
                .ToArray();

            Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(host, token, Body(("errors", lines)))).StatusCode);
            host.Clock.Advance(TimeSpan.FromSeconds(11));
        }

        var kept = await LinesAsync(host, deviceId);

        Assert.Equal(CompanionHealthEndpoint.KeepErrors, kept.Count);
        Assert.Equal("line 0", kept[0].What);
        Assert.Equal("line 49", kept[^1].What);
    }
}
