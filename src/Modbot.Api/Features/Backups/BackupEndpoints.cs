using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Modbot.Api.Auth;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;

namespace Modbot.Api.Features.Backups;

/// <summary>
/// Settings → Server → Backups (scheduled backups plan, 2026-12-05).
/// </summary>
/// <remarks>
/// <para>
/// <strong>No backup is ever served over HTTP.</strong> A backup holds every saved secret and the
/// key that opens them; nothing here reads one out. Files are taken from the folder or the bucket
/// directly, and these routes only set the schedule, make the recovery key and say how the runs
/// went. Every route needs a sign-in and Change settings, so none is on the outside access list.
/// </para>
/// </remarks>
public static class BackupEndpoints
{
    public static IEndpointRouteBuilder MapBackups(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup("/api/settings/backups")
            .WithTags("Settings")
            .RequireAuthorization();

        group.MapGet("", async (
                [FromServices] BackupSettingsService service,
                CancellationToken ct) => Results.Ok(await service.DescribeAsync(ct)))
            .RequiresFlag(ModbotPermissions.ManageSettings)
            .WithName("GetBackupSettings")
            .WithSummary("Get backup settings")
            .WithDescription(
                "The schedule, where backups go, whether a recovery key exists and has been saved, "
                + "and the newest runs. The recovery key's private half is never returned here.")
            .Produces<BackupSettingsView>()
            .Produces(StatusCodes.Status403Forbidden);

        group.MapPut("", async (
                HttpContext http,
                [FromBody] BackupSettingsRequest body,
                [FromServices] ModbotContext db,
                [FromServices] BackupSettingsService service,
                CancellationToken ct) =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                var administrator = ModbotAuth.PermissionsOf(http.User).HasFlag(ModbotPermissions.Administrator);
                var (saved, error) = await service.SaveAsync(
                    body, administrator, (change, token) => change.RecordAsync(http, token), ct);

                if (error == BackupSettingsService.AdministratorsOnly)
                    return Results.Json(new { error }, statusCode: StatusCodes.Status403Forbidden);

                if (saved is null)
                    return Results.BadRequest(new { error });

                await transaction.CommitAsync(ct);
                return Results.Ok(saved);
            })
            .RequiresFlag(ModbotPermissions.ManageSettings)
            .WithName("SetBackupSettings")
            .WithSummary("Update backup settings")
            .WithDescription(
                "Turning backups on is refused until a recovery key has been made and ticked as "
                + "saved. Where is automatic (the bucket when there is one, the folder until then), "
                + "folder, bucket or both; every is day or week; atHour is the UTC hour; keep is "
                + "2 to 90. Changing on, where or folder needs Administrator (403 otherwise); "
                + "every, atHour and keep need Change settings. A folder must be a full path, and "
                + "not in the web app's files, Modbot's install folder outside data, or the work folder.")
            .Produces<BackupSettingsView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden);

        group.MapPost("/recovery-key", async (
                HttpContext http,
                [FromServices] ModbotContext db,
                [FromServices] BackupSettingsService service,
                CancellationToken ct) =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                var (key, error) = await service.MakeRecoveryKeyAsync((change, token) => change.RecordAsync(http, token), ct);

                if (key is null)
                    return Results.BadRequest(new { error });

                await transaction.CommitAsync(ct);

                // The one answer that carries the private half. Nothing between here and the
                // browser may keep it.
                http.Response.Headers.CacheControl = "no-store";
                return Results.Ok(key);
            })
            // A backup holds every secret and the key that opens them, so whoever holds the
            // recovery key and picks where backups go can take the whole database: Administrators
            // only, the same check the outside access warning uses.
            .RequiresFlag(ModbotPermissions.Administrator)
            .WithName("MakeBackupRecoveryKey")
            .WithSummary("Make a recovery key")
            .WithDescription(
                "Makes a new recovery key with age-keygen. Modbot keeps the public half and locks "
                + "every backup to it; the private half is in this answer only and is never stored, "
                + "so it cannot be shown again. A new key turns backups off until it is ticked as "
                + "saved. Backups already made stay locked to the old key.")
            .Produces<RecoveryKeyView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden);

        group.MapPut("/recovery-key/saved", async (
                HttpContext http,
                [FromBody] RecoveryKeySavedRequest body,
                [FromServices] ModbotContext db,
                [FromServices] BackupSettingsService service,
                CancellationToken ct) =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                var (saved, error) = await service.SetKeySavedAsync(
                    body.Saved,
                    ModbotAuth.UserIdOf(http.User),
                    (change, token) => change.RecordAsync(http, token),
                    ct);

                if (saved is null)
                    return Results.BadRequest(new { error });

                await transaction.CommitAsync(ct);
                return Results.Ok(saved);
            })
            // A backup holds every secret and the key that opens them, so whoever holds the
            // recovery key and picks where backups go can take the whole database: Administrators
            // only, the same check the outside access warning uses.
            .RequiresFlag(ModbotPermissions.Administrator)
            .WithName("SetBackupRecoveryKeySaved")
            .WithSummary("Tick I saved the recovery key")
            .WithDescription("Backups cannot be turned on until this is ticked for the current key.")
            .Produces<BackupSettingsView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden);

        group.MapPost("/recovery-key/check", async (
                [FromBody] CheckRecoveryKeyRequest body,
                [FromServices] BackupSettingsService service,
                [FromServices] Modbot.Backups.BackupFiles files,
                CancellationToken ct) =>
            {
                var (result, error) = await service.CheckRecoveryKeyAsync(body, files.NewestLockedStartAsync, ct);

                return result is null
                    ? Results.BadRequest(new { error })
                    : Results.Ok(result);
            })
            .RequiresFlag(ModbotPermissions.ManageSettings)
            .WithName("CheckBackupRecoveryKey")
            .WithSummary("Check my recovery key")
            .WithDescription(
                "Opens the start of the newest backup with the pasted key. The key is used in "
                + "memory and never stored. Result is opens, matches (the right key, and no backup "
                + "yet to open), wrongKey or notAKey.")
            .Produces<CheckRecoveryKeyView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden);

        group.MapPut("/bucket", async (
                HttpContext http,
                [FromBody] BackupBucketRequest body,
                [FromServices] ModbotContext db,
                [FromServices] BackupSettingsService service,
                CancellationToken ct) =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                var result = await service.SetBucketAsync(body, (change, token) => change.RecordAsync(http, token), ct);

                if (result.Ok)
                    await transaction.CommitAsync(ct);

                return Results.Ok(result);
            })
            // A backup holds every secret and the key that opens them, so whoever holds the
            // recovery key and picks where backups go can take the whole database: Administrators
            // only, the same check the outside access warning uses.
            .RequiresFlag(ModbotPermissions.Administrator)
            .WithName("SetBackupBucket")
            .WithSummary("Set a bucket for backups")
            .WithDescription(
                "A bucket for backups only, used instead of the evidence bucket. A test file is "
                + "written under modbot-backups/, read back and deleted first, and nothing is saved "
                + "unless that worked; ok and error say how it went. Leave secretAccessKey empty to "
                + "keep the one on file. The secret is never sent back.")
            .Produces<BackupBucketResult>()
            .Produces(StatusCodes.Status403Forbidden);

        group.MapDelete("/bucket", async (
                HttpContext http,
                [FromServices] ModbotContext db,
                [FromServices] BackupSettingsService service,
                CancellationToken ct) =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                var (saved, error) = await service.ClearBucketAsync((change, token) => change.RecordAsync(http, token), ct);

                if (saved is null)
                    return Results.BadRequest(new { error });

                await transaction.CommitAsync(ct);
                return Results.Ok(saved);
            })
            // A backup holds every secret and the key that opens them, so whoever holds the
            // recovery key and picks where backups go can take the whole database: Administrators
            // only, the same check the outside access warning uses.
            .RequiresFlag(ModbotPermissions.Administrator)
            .WithName("ClearBackupBucket")
            .WithSummary("Forget the bucket for backups")
            .WithDescription(
                "Backups go to the evidence bucket again, if evidence is in one. Backups already in "
                + "the bucket stay there. Refused while Where is bucket or both and there would be "
                + "no bucket left.")
            .Produces<BackupSettingsView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden);

        group.MapPost("/run", async (
                [FromServices] ModbotContext db,
                [FromServices] Modbot.Backups.BackupRunState state,
                [FromServices] Modbot.Backups.BackupTrigger trigger,
                CancellationToken ct) =>
            {
                if (!trigger.Listening)
                    return Results.BadRequest(new { error = "Backups do not run on this server." });

                var settings = await db.GetSettingsAsync(ct);

                if (settings.BackupsRecoveryPublicKey is null)
                    return Results.BadRequest(new { error = "Make a recovery key first." });

                if (state.Running)
                    return Results.Conflict(new { error = "A backup is being made." });

                trigger.Request();
                return Results.Accepted(value: new BackupNowView(true));
            })
            .RequiresFlag(ModbotPermissions.ManageSettings)
            .WithName("BackUpNow")
            .WithSummary("Back up now")
            .WithDescription(
                "Starts a backup in the background and answers at once; the run appears in the "
                + "runs list when it starts. Refused while one is being made, and until a recovery "
                + "key exists. Works whether or not scheduled backups are on.")
            .Produces<BackupNowView>(StatusCodes.Status202Accepted)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status409Conflict);

        return app;
    }
}
