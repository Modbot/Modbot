using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Auth;
using Modbot.Api.Features.OutsideAccess;
using Modbot.Core.Captcha;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.Core.Security;
using Modbot.Core.Time;

namespace Modbot.Api.Features.Settings;

/// <summary>The join gate's settings, as stored, with what the card needs to say about them.</summary>
/// <param name="Mode"><c>off</c>, <c>watch</c> or <c>on</c>.</param>
/// <param name="RemoveAfterMinutes">Null is never.</param>
/// <param name="RemoveChoices">The lengths Remove after may be, in minutes.</param>
/// <param name="HeldSince">Since when new joiners are held, or null.</param>
/// <param name="LinkingReady">Account linking is set up, so the link step can be asked for.</param>
/// <param name="InviteUrl">The bot invite link, asking for what the gate needs. Null without a client id.</param>
/// <param name="TurnstileSiteKey">Cloudflare Turnstile's site key.</param>
/// <param name="TurnstileSecretStored">A Turnstile secret key is saved. The key itself is never returned.</param>
public sealed record DiscordGateSettingsResponse(
    string Mode,
    string? MemberRoleId,
    string? LockRoleId,
    bool PutsOnLockRole,
    string? ChannelId,
    string? Message,
    bool NeedsLink,
    bool NeedsEighteenPlus,
    bool NeedsCaptcha,
    string? TurnstileSiteKey,
    bool TurnstileSecretStored,
    int? RemoveAfterMinutes,
    IReadOnlyList<int> RemoveChoices,
    bool HoldOnSpike,
    bool PauseInvites,
    DateTimeOffset? HeldSince,
    bool LinkingReady,
    string? InviteUrl);

/// <param name="Mode"><c>off</c>, <c>watch</c> or <c>on</c>.</param>
/// <param name="MemberRoleId">The role given on a pass. Needed unless the mode is off, or a lock role is set.</param>
/// <param name="ChannelId">Needed when the mode is on.</param>
/// <param name="Message">At most 2,000 characters. Null or empty uses the server's name.</param>
/// <param name="RemoveAfterMinutes">One of the choices, or null for never.</param>
/// <param name="NeedsCaptcha">The captcha step. Null keeps what is saved.</param>
/// <param name="TurnstileSiteKey">Null keeps what is saved; empty clears it.</param>
/// <param name="TurnstileSecret">A new Turnstile secret key. Null or empty keeps what is saved.</param>
/// <param name="LockRoleId">The role taken away on a pass. Null keeps what is saved; empty clears it.</param>
/// <param name="PutsOnLockRole">Modbot puts the lock role on each new member. Null keeps what is saved.</param>
public sealed record DiscordGateSettingsUpdate(
    string Mode,
    string? MemberRoleId,
    string? ChannelId,
    string? Message,
    bool NeedsLink,
    bool NeedsEighteenPlus,
    int? RemoveAfterMinutes,
    bool HoldOnSpike,
    bool PauseInvites,
    bool? NeedsCaptcha = null,
    string? TurnstileSiteKey = null,
    string? TurnstileSecret = null,
    string? LockRoleId = null,
    bool? PutsOnLockRole = null);

/// <summary>
/// Settings → Discord → Join gate (join gate design §3).
/// </summary>
/// <remarks>
/// <para>
/// A role the bot has read and cannot assign is refused here, as the linking card does, rather than
/// found out on the first joiner. So are the link step on a server where linking is not set up, and
/// the captcha step without its keys and a public address: a step nobody can finish would only ever
/// remove people.
/// </para>
/// <para>
/// Changing the mode ends the rows made under the old one (§9), so Watch only never turns into
/// removals, and starts the "who is gated" clock again: only people who join from now on are gated
/// by themselves.
/// </para>
/// </remarks>
public static class DiscordGateSettingsEndpoints
{
    public const int MaxMessageLength = 2000;

    /// <summary>The lengths Remove after may be, in minutes (join gate design §3).</summary>
    public static readonly IReadOnlyList<int> RemoveChoices =
        [30, 60, 6 * 60, 12 * 60, 24 * 60, 2 * 24 * 60, 3 * 24 * 60, 7 * 24 * 60];

    public static IEndpointRouteBuilder MapDiscordGateSettings(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup("/api/settings/discord-gate").WithTags("Settings");

        group.MapGet("", async ([FromServices] ModbotContext db, CancellationToken ct)
                => Results.Ok(View(await db.GetSettingsAsync(ct))))
            .WithName("GetDiscordGateSettings")
            .WithSummary("Get join gate settings")
            .WithDescription("The Discord join gate's settings: its mode, the member role and the lock role, the gate channel and message, the steps, the removal time and join spike protection.")
            .Produces<DiscordGateSettingsResponse>()
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ManageSettings);

        group.MapPut("", async (
                HttpContext http,
                [FromBody] DiscordGateSettingsUpdate body,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                [FromServices] IJoinGateActions gate,
                [FromServices] ISecretProtector protector,
                [FromServices] CaptchaCheckState captchaCheck,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                var mode = body.Mode?.Trim().ToLowerInvariant();
                if (!DiscordGateModes.IsKnown(mode))
                    return Results.BadRequest(new { error = "`mode` is off, watch or on." });

                // While no pass runs: a pass that started before this save must not go on removing
                // people under a removal time or a mode that has just changed.
                return await gate.RunAloneAsync(
                    () => SaveAsync(http, body, mode!, db, clock, protector, captchaCheck, ct), ct);
            })
            .WithName("SetDiscordGateSettings")
            .WithSummary("Update join gate settings")
            .WithDescription(
                "Save the join gate's settings. `mode` is off, watch (record what would happen, do "
                + "nothing in Discord) or on. Changing the mode ends everybody's current time at the "
                + "gate and gates only people who join from then on. `removeAfterMinutes` is one of "
                + "`removeChoices`, or null for never; changing it, or the steps, starts everybody "
                + "waiting no later than halfway again, with a new warning. `needsEighteenPlus` "
                + "needs `needsLink`, and `needsLink` needs account linking to be set up. `needsCaptcha` "
                + "needs a Turnstile site key, a Turnstile secret key and the public address unless "
                + "`mode` is off. Left out, "
                + "`needsCaptcha`, `turnstileSiteKey` and `turnstileSecret` keep what is saved. The secret "
                + "key is never returned. `memberRoleId` is given on a pass and `lockRoleId` is taken "
                + "away on a pass; either or both may be set, and at least one is needed unless `mode` "
                + "is off. `putsOnLockRole` makes Modbot put the lock role on each new member; left "
                + "out, `lockRoleId` and `putsOnLockRole` keep what is saved.")
            .Produces<DiscordGateSettingsResponse>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status409Conflict)
            .RequiresFlag(ModbotPermissions.ManageSettings);

        return app;
    }

    private static async Task<IResult> SaveAsync(
        HttpContext http,
        DiscordGateSettingsUpdate body,
        string mode,
        ModbotContext db,
        IModbotClock clock,
        ISecretProtector protector,
        CaptchaCheckState captchaCheck,
        CancellationToken ct)
    {
        var settings = await db.GetSettingsAsync(ct);

        var role = Blank(body.MemberRoleId);
        var lockRole = body.LockRoleId is null ? settings.DiscordGateLockRoleId : Blank(body.LockRoleId);

        // The switch means nothing without a lock role to put on.
        var putsOnLock = (body.PutsOnLockRole ?? settings.DiscordGatePutsOnLockRole) && lockRole is not null;
        var channel = Blank(body.ChannelId);
        var message = Blank(body.Message);

        if (mode != DiscordGateModes.Off && role is null && lockRole is null)
            return Results.BadRequest(new { error = "Pick the member role or the role to take away." });

        if (role is not null && string.Equals(role, lockRole, StringComparison.Ordinal))
            return Results.BadRequest(new { error = "The member role and the role to take away must be different." });

        if (mode == DiscordGateModes.On && channel is null)
            return Results.BadRequest(new { error = "Pick the gate channel." });

        if (message is { Length: > MaxMessageLength })
            return Results.BadRequest(new { error = $"The message is longer than {MaxMessageLength} characters." });

        if (body.RemoveAfterMinutes is { } minutes && !RemoveChoices.Contains(minutes))
            return Results.BadRequest(new { error = "`removeAfterMinutes` is one of the choices, or null for never." });

        if (body.NeedsEighteenPlus && !body.NeedsLink)
            return Results.BadRequest(new { error = "18+ on VRChat needs the Link VRChat account step." });

        var linkingReady = LinkingReady(settings);
        if (body.NeedsLink && !linkingReady)
            return Results.BadRequest(new { error = "Account linking is not set up." });

        var needsCaptcha = body.NeedsCaptcha ?? settings.DiscordGateNeedsCaptcha;
        var siteKey = body.TurnstileSiteKey is null ? settings.DiscordGateTurnstileSiteKey : Blank(body.TurnstileSiteKey);
        var newSecret = Blank(body.TurnstileSecret);
        var secretBefore = settings.DiscordGateTurnstileSecretEncrypted;

        if (mode != DiscordGateModes.Off
            && needsCaptcha
            && (siteKey is null
                || (newSecret is null && secretBefore is null)
                || string.IsNullOrWhiteSpace(settings.PublicAddress)))
        {
            return Results.BadRequest(new { error = "The captcha is not set up." });
        }

        var captchaOnAfter = mode == DiscordGateModes.On && needsCaptcha;
        if (OutsideAccessWarning.Require(settings, OutsideAccessWarning.CaptchaOn(settings), captchaOnAfter) is { } refused)
            return refused;

        foreach (var picked in new[] { role, lockRole }.OfType<string>())
        {
            var guild = settings.DiscordGuildId ?? string.Empty;
            var known = await db.DiscordRoles.AsNoTracking()
                .FirstOrDefaultAsync(r => r.GuildId == guild && r.RoleId == picked && r.RemovedAt == null, ct);

            if (known is { BotCanAssign: false })
                return Results.BadRequest(new { error = $"The bot cannot assign {known.Name}." });
        }

        var secret = newSecret is null ? secretBefore : protector.Protect(newSecret);

        // Asked before the new values are written over the old. The card may send them as they are.
        var captchaChanged = needsCaptcha != settings.DiscordGateNeedsCaptcha
                             || !string.Equals(siteKey, settings.DiscordGateTurnstileSiteKey, StringComparison.Ordinal)
                             || (newSecret is not null && !IsSavedSecret(protector, secretBefore, newSecret));

        // The secret key is a secret: the entry says it changed and never what it was.
        var change = new SettingsChange("discordGate")
            .Field("mode", settings.DiscordGateMode, mode)
            .Field("memberRoleId", settings.DiscordGateMemberRoleId, role)
            .Field("lockRoleId", settings.DiscordGateLockRoleId, lockRole)
            .Field("putsOnLockRole", settings.DiscordGatePutsOnLockRole, putsOnLock)
            .Field("channelId", settings.DiscordGateChannelId, channel)
            .Field("message", settings.DiscordGateMessage, message)
            .Field("needsLink", settings.DiscordGateNeedsLink, body.NeedsLink)
            .Field("needsEighteenPlus", settings.DiscordGateNeedsEighteenPlus, body.NeedsEighteenPlus)
            .Field("needsCaptcha", settings.DiscordGateNeedsCaptcha, needsCaptcha)
            .Field("turnstileSiteKey", settings.DiscordGateTurnstileSiteKey, siteKey)
            .Secret("turnstileSecret", !string.Equals(secretBefore, secret, StringComparison.Ordinal))
            .Field("removeAfterMinutes", settings.DiscordGateRemoveAfterMinutes, body.RemoveAfterMinutes)
            .Field("holdOnSpike", settings.DiscordGateHoldOnSpike, body.HoldOnSpike)
            .Field("pauseInvites", settings.DiscordGatePauseInvites, body.PauseInvites);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        var now = clock.UtcNow;
        var modeChanged = !string.Equals(settings.DiscordGateMode, mode, StringComparison.Ordinal);

        if (modeChanged)
        {
            // The rows of the old mode end here, and the gate counts joiners from now.
            await db.DiscordGateEntries
                .Where(e => e.ClosedAt == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(e => e.ClosedAt, now)
                    .SetProperty(e => e.Outcome, DiscordGateOutcomes.GateChanged), ct);

            settings.DiscordGateStartedAt = mode == DiscordGateModes.Off ? null : now;
            settings.DiscordGateSpikeSeenAt = mode == DiscordGateModes.Off ? null : now;

            // A hold belongs to the gate that was on; a new mode starts without one.
            settings.DiscordGateHeldAt = null;
        }
        else if (settings.DiscordGateRemoveAfterMinutes != body.RemoveAfterMinutes
                 || settings.DiscordGateNeedsLink != body.NeedsLink
                 || settings.DiscordGateNeedsEighteenPlus != body.NeedsEighteenPlus
                 || settings.DiscordGateNeedsCaptcha != needsCaptcha)
        {
            // A new removal time, or new steps somebody waiting now has to do as well: nobody is past
            // the deadline at once, and everybody is warned again with what is asked of them now.
            await RestartClocksAsync(db, body.RemoveAfterMinutes, ct);
        }

        settings.DiscordGateMode = mode!;
        settings.DiscordGateMemberRoleId = role;
        settings.DiscordGateLockRoleId = lockRole;
        settings.DiscordGatePutsOnLockRole = putsOnLock;
        settings.DiscordGateChannelId = channel;
        settings.DiscordGateMessage = message;
        settings.DiscordGateNeedsLink = body.NeedsLink;
        settings.DiscordGateNeedsEighteenPlus = body.NeedsEighteenPlus;
        settings.DiscordGateNeedsCaptcha = needsCaptcha;
        settings.DiscordGateTurnstileSiteKey = siteKey;
        settings.DiscordGateTurnstileSecretEncrypted = secret;
        settings.DiscordGateRemoveAfterMinutes = body.RemoveAfterMinutes;
        settings.DiscordGateHoldOnSpike = body.HoldOnSpike;
        settings.DiscordGatePauseInvites = body.PauseInvites;

        await db.SaveChangesAsync(ct);
        await change.RecordAsync(http, ct);
        await transaction.CommitAsync(ct);

        // The keys or the step changed: what failed before may be put right, and the next answer
        // says whether it is.
        if (captchaChanged)
            captchaCheck.Clear();

        return Results.Ok(View(settings));
    }

    /// <summary>Whether this is the secret already saved. One that cannot be read counts as another.</summary>
    private static bool IsSavedSecret(ISecretProtector protector, string? saved, string secret)
    {
        try
        {
            return saved is not null && string.Equals(protector.Unprotect(saved), secret, StringComparison.Ordinal);
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// A new removal time, or new steps, must not put anybody past the deadline at once (join gate
    /// design §6). Everybody waiting goes back to no later than halfway and loses the warning they had, so the next pass
    /// warns them again with the new deadline and the removal comes at least the warning window
    /// after that. Removal turned off clears the time counted altogether.
    /// </summary>
    public static Task RestartClocksAsync(ModbotContext db, int? removeAfterMinutes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        var open = db.DiscordGateEntries.Where(e => e.ClosedAt == null);

        if (removeAfterMinutes is not { } minutes)
        {
            return open.ExecuteUpdateAsync(s => s
                .SetProperty(e => e.MinutesCounted, 0)
                .SetProperty(e => e.WarnedAt, (DateTimeOffset?)null)
                .SetProperty(e => e.WouldRemoveAt, (DateTimeOffset?)null), ct);
        }

        var half = minutes / 2;

        return open.ExecuteUpdateAsync(s => s
            .SetProperty(e => e.MinutesCounted, e => e.MinutesCounted > half ? half : e.MinutesCounted)
            .SetProperty(e => e.WarnedAt, (DateTimeOffset?)null)
            .SetProperty(e => e.WouldRemoveAt, (DateTimeOffset?)null), ct);
    }

    private static DiscordGateSettingsResponse View(Core.Data.Entities.Settings settings) => new(
        DiscordGateModes.IsKnown(settings.DiscordGateMode) ? settings.DiscordGateMode : DiscordGateModes.Off,
        settings.DiscordGateMemberRoleId,
        settings.DiscordGateLockRoleId,
        settings.DiscordGatePutsOnLockRole,
        settings.DiscordGateChannelId,
        settings.DiscordGateMessage,
        settings.DiscordGateNeedsLink,
        settings.DiscordGateNeedsEighteenPlus,
        settings.DiscordGateNeedsCaptcha,
        settings.DiscordGateTurnstileSiteKey,
        settings.DiscordGateTurnstileSecretEncrypted is not null,
        settings.DiscordGateRemoveAfterMinutes,
        RemoveChoices,
        settings.DiscordGateHoldOnSpike,
        settings.DiscordGatePauseInvites,
        settings.DiscordGateHeldAt,
        LinkingReady(settings),
        DiscordInvite.LinkFor(settings));

    private static bool LinkingReady(Core.Data.Entities.Settings settings)
        => !string.IsNullOrWhiteSpace(settings.DiscordOAuthClientId)
           && settings.DiscordOAuthClientSecretEncrypted is not null
           && DiscordInvite.RedirectUrlFor(settings.PublicAddress) is not null;

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
