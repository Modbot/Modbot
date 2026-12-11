using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Features.Companion.Devices;
using Modbot.Api.Features.Companion.Events;
using Modbot.Api.Features.Evidence;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Time;

namespace Modbot.Api.Features.Companion.ClipTexts;

/// <param name="Hash">The saved clip's SHA-256, lowercase hex: the one the companion reported when it saved the clip.</param>
/// <param name="WorldId">The world the clip was saved in, as reported with it.</param>
/// <param name="InstanceId">The instance the clip was saved in, as reported with it.</param>
/// <param name="Text">What was said in the clip, written out on the PC.</param>
public sealed record CompanionClipTextRequest(
    [property: JsonPropertyName("hash")] string? Hash,
    [property: JsonPropertyName("worldId")] string? WorldId,
    [property: JsonPropertyName("instanceId")] string? InstanceId,
    [property: JsonPropertyName("text")] string? Text);

/// <summary>
/// The text of a saved clip, sent by the companion that saved it, kept so a case file that holds the
/// clip can show it and be searched by it.
/// </summary>
/// <remarks>
/// <para><strong>The one upload a companion makes about a clip of its own</strong> (clips design spec
/// §6). It is the words written out on the moderator's PC, never the clip or any sound of it, and it
/// is sent only when the moderator ticked <strong>Tell the group's Modbot when I save a clip</strong>.</para>
/// <para><strong>The rule for which clip it belongs to.</strong> The text is kept under the clip's
/// SHA-256, and only when the device's owner reported saving a clip with that hash in that world and
/// instance (an <see cref="FactType.InstanceClipSaved"/> fact credited to them). Anything else is
/// refused with 404 and the companion does not try again: the server does not hold text for a clip
/// it was never told about, and a device cannot put words under somebody else's clip. When the clip
/// is attached to a case file afterwards, or already was, the case file finds the text by the same
/// hash.</para>
/// <para>A second send for the same clip replaces the first. Text over
/// <see cref="EvidenceClipText.MostCharacters"/> is refused with 413.</para>
/// </remarks>
public static class CompanionClipTextEndpoints
{
    public const string ClipUnknown = "clip_unknown";

    public static async Task<IResult> SaveAsync(
        int apiVersion,
        [FromBody] CompanionClipTextRequest? body,
        HttpContext context,
        [FromServices] DeviceAuthenticator authenticator,
        [FromServices] ModbotContext db,
        [FromServices] IModbotClock clock,
        CancellationToken ct)
    {
        if (!CompanionApiVersion.IsSupported(apiVersion))
            return CompanionApiErrors.VersionUnsupported(apiVersion);

        var authentication = await authenticator.AuthenticateAsync(context, ct);
        if (!authentication.Succeeded)
            return authentication.Failure!;

        if (body?.Hash is not { Length: 64 } hash
            || body.WorldId is not { Length: > 0 } worldId
            || body.InstanceId is not { Length: > 0 } instanceId
            || string.IsNullOrWhiteSpace(body.Text))
        {
            return CompanionApiErrors.Malformed("Say which clip, and what was said in it.");
        }

        if (body.Text.Length > EvidenceClipText.MostCharacters)
            return CompanionApiErrors.TooLarge("The text is too long to keep.");

        var device = authentication.Device!;
        var now = clock.UtcNow;

        var clip = await new SavedClips(db).FindByHashAsync(
            hash, worldId, instanceId, device.IssuedToUserId, now - EventsHandler.MaxBackdate, ct);

        // A clip whose bytes were destroyed keeps no words either.
        if (clip is null || await db.EvidenceBlobs.AnyAsync(b => b.Hash == clip.Hash && b.DestroyedAt != null, ct))
        {
            return Results.Json(
                new CompanionError(ClipUnknown, "No clip with that fingerprint was reported by this device's owner."),
                statusCode: StatusCodes.Status404NotFound);
        }

        var row = await db.EvidenceClipTexts.FirstOrDefaultAsync(t => t.Hash == clip.Hash, ct);
        if (row is null)
        {
            row = new EvidenceClipText { Hash = clip.Hash };
            db.EvidenceClipTexts.Add(row);
        }

        row.Text = body.Text;
        row.SavedByUserId = clip.SavedByUserId;
        row.DeviceId = device.Id;
        row.StoredAt = now;

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two sends for one clip at once: the other one won the insert, and this one is a repeat.
            return Results.NoContent();
        }

        return Results.NoContent();
    }
}
