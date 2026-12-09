using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modbot.Api.Features.Companion.Devices;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Time;
using Modbot.Shared.Companion;

namespace Modbot.Api.Features.Companion.HealthReports;

/// <summary>
/// Takes a companion's health report and keeps it.
/// </summary>
/// <remarks>
/// <para>
/// <strong>The one thing this route does with the device token</strong> is write that device's own
/// health report. It reads nothing, and it can name no other device: the device is the one the
/// token belongs to.
/// </para>
/// <para>
/// <strong>Limits.</strong> A body over 8 KB is refused with <c>413</c>. Every text field is trimmed
/// (state words 32 characters, an error line's area 32, wording 120, type name 64), a line with a
/// level other than warning or error is dropped, and at most 20 lines are read from one report.
/// A device is allowed one report per ten seconds; the next is answered <c>429</c>, which the
/// companion does not retry. At most 50 lines are kept per device, newest first.
/// </para>
/// <para>
/// <strong>Time is the server's.</strong> The companion's own clock is not stored for the report
/// and is never what "quiet" is measured from; an error line's time is kept as the companion gave
/// it, but never later than now.
/// </para>
/// </remarks>
public static class CompanionHealthEndpoint
{
    public const string TooManyReports = "health_report_too_frequent";

    /// <summary>The most error lines kept for one device.</summary>
    public const int KeepErrors = 50;

    public static async Task<IResult> ReportAsync(
        int apiVersion,
        HttpContext context,
        IOptions<JsonOptions> json,
        DeviceAuthenticator authenticator,
        CompanionHealthMemory memory,
        ModbotContext db,
        IModbotClock clock,
        CancellationToken ct)
    {
        if (!CompanionApiVersion.IsSupported(apiVersion))
            return CompanionApiErrors.VersionUnsupported(apiVersion);

        var authentication = await authenticator.AuthenticateAsync(context, ct);
        if (!authentication.Succeeded)
            return authentication.Failure!;

        var device = authentication.Device!;

        if (context.Request.ContentLength > CompanionHealthWords.MaxBodyBytes)
            return CompanionApiErrors.TooLarge("The health report is too big to read.");

        var body = await ReadCappedAsync(context.Request.Body, CompanionHealthWords.MaxBodyBytes, ct);
        if (body is null)
            return CompanionApiErrors.TooLarge("The health report is too big to read.");

        CompanionHealthReport? report;
        try
        {
            report = await JsonSerializer.DeserializeAsync<CompanionHealthReport>(body, json.Value.SerializerOptions, ct);
        }
        catch (JsonException)
        {
            return CompanionApiErrors.Malformed("The body is not a readable health report.");
        }

        if (report is null)
            return CompanionApiErrors.Malformed("The body is not a readable health report.");

        var now = clock.UtcNow;
        var isLast = report.Paused || report.TurnedOff || report.Closing;

        if (!memory.TryAccept(device.Id, now, isLast))
        {
            return Results.Json(
                new CompanionError(TooManyReports, "One health report every ten seconds is the most this server takes."),
                statusCode: StatusCodes.Status429TooManyRequests);
        }

        var next = new CompanionHealthRecord
        {
            DeviceId = device.Id,
            ReportedAt = now,
            Paused = report.Paused,
            TurnedOff = report.TurnedOff,
            Closing = report.Closing,
            LogReading = Clean(report.LogReading, CompanionHealthWords.MaxWord),
            Clips = Clean(report.Clips, CompanionHealthWords.MaxWord),
            Microphone = Clean(report.Microphone, CompanionHealthWords.MaxWord),
            MicrophoneMissing = report.MicrophoneMissing,
            Overlay = Clean(report.Overlay, CompanionHealthWords.MaxWord),
            LiveLink = Clean(report.LiveLink, CompanionHealthWords.MaxWord),
            Waiting = Math.Max(0, report.Waiting),
        };

        memory.Remember(next);

        var row = await db.CompanionHealth.FirstOrDefaultAsync(h => h.DeviceId == device.Id, ct);
        if (row is null)
        {
            db.CompanionHealth.Add(next);
        }
        else if (row.QuietSince is not null
            || !CompanionHealthMemory.SameStates(row, next)
            || row.ReportedAt <= now - DeviceStanding.SeenWriteEvery)
        {
            // Heard from again, so it is no longer found quiet. The told mark stays: it is what
            // the "back" notice is owed from.
            row.ReportedAt = now;
            row.Paused = next.Paused;
            row.TurnedOff = next.TurnedOff;
            row.Closing = next.Closing;
            row.LogReading = next.LogReading;
            row.Clips = next.Clips;
            row.Microphone = next.Microphone;
            row.MicrophoneMissing = next.MicrophoneMissing;
            row.Overlay = next.Overlay;
            row.LiveLink = next.LiveLink;
            row.Waiting = next.Waiting;
            row.QuietSince = null;
        }

        var lines = Lines(report.Errors, device.Id, now);
        db.CompanionErrors.AddRange(lines);

        await db.SaveChangesAsync(ct);

        if (lines.Count > 0)
            await TrimErrorsAsync(db, device.Id, ct);

        return Results.NoContent();
    }

    /// <summary>The report's error lines in the form kept: known levels only, every text field trimmed.</summary>
    private static List<CompanionErrorRecord> Lines(
        IReadOnlyList<CompanionHealthError>? errors, Guid deviceId, DateTimeOffset now)
    {
        var kept = new List<CompanionErrorRecord>();

        foreach (var error in (errors ?? []).Take(CompanionHealthWords.MaxErrorsPerReport))
        {
            if (error is null)
                continue;

            var level = CompanionHealthWords.ErrorLevels
                .FirstOrDefault(l => string.Equals(l, error.Level?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (level is null)
                continue;

            kept.Add(new CompanionErrorRecord
            {
                DeviceId = deviceId,
                At = error.At > now ? now : error.At,
                Level = level,
                Area = Clean(error.Area, CompanionHealthWords.MaxArea),
                What = Clean(error.What, CompanionHealthWords.MaxWhat),
                Kind = Clean(error.Kind, CompanionHealthWords.MaxKind),
                Times = Math.Clamp(error.Times, 1, 9999),
            });
        }

        return kept;
    }

    /// <summary>Drops the oldest lines of one device past <see cref="KeepErrors"/>.</summary>
    private static async Task TrimErrorsAsync(ModbotContext db, Guid deviceId, CancellationToken ct)
    {
        var extra = await db.CompanionErrors.AsNoTracking()
            .Where(e => e.DeviceId == deviceId)
            .OrderByDescending(e => e.At)
            .ThenByDescending(e => e.Id)
            .Skip(KeepErrors)
            .Select(e => e.Id)
            .ToListAsync(ct);

        if (extra.Count > 0)
            await db.CompanionErrors.Where(e => extra.Contains(e.Id)).ExecuteDeleteAsync(ct);
    }

    private static string Clean(string? value, int max)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }

    /// <summary>The stream's bytes, or null once more than <paramref name="cap"/> have arrived.</summary>
    private static async Task<MemoryStream?> ReadCappedAsync(Stream source, int cap, CancellationToken ct)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[cap + 1];

        while (true)
        {
            var read = await source.ReadAsync(chunk, ct);
            if (read == 0)
                break;

            if (buffer.Length + read > cap)
                return null;

            buffer.Write(chunk, 0, read);
        }

        buffer.Position = 0;
        return buffer;
    }
}
