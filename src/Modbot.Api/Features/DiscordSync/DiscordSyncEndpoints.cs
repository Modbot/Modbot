using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Auth;
using Modbot.Api.Features.Settings;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.Core.Time;
using Modbot.Core.Users;
using Modbot.VRChat.Sync;

namespace Modbot.Api.Features.DiscordSync;

/// <param name="Decides">vrchat, discord or nobody.</param>
/// <param name="Rank">The group's own name for this level, or null.</param>
/// <param name="Problem">The last change this pair asked for that was refused.</param>
public sealed record RolePairView(
    Guid Id,
    string VRChatRoleId,
    string? VRChatRoleName,
    string DiscordRoleId,
    string? DiscordRoleName,
    string Decides,
    bool Enabled,
    bool BotCanAssign,
    string? Rank,
    string? Problem);

/// <param name="BanSyncFromBots">
/// Whether a Discord ban made by another bot is copied into the group too. Only asked about while
/// <paramref name="BanSyncToVRChat"/> is on.
/// </param>
/// <param name="BanCopyAction">ban or remove.</param>
/// <param name="BotCanBanMembers">Whether the bot holds Ban Members in the server.</param>
/// <param name="BotCanRemoveMembers">Whether the bot holds Kick Members in the server.</param>
/// <param name="BotCanManageRoles">Whether the bot holds Manage Roles in the server.</param>
public sealed record DiscordSyncSettingsView(
    bool RoleSyncOn,
    bool BanSyncToDiscord,
    bool BanSyncToVRChat,
    bool BanSyncFromBots,
    string BanCopyAction,
    bool BotCanBanMembers,
    bool BotCanRemoveMembers,
    bool BotCanManageRoles,
    DateTimeOffset? RolesRanAt,
    string? RolesProblem,
    DateTimeOffset? BansReadAt,
    string? BansProblem,
    IReadOnlyList<RolePairView> Pairs,
    IReadOnlyList<GroupRoleView> GroupRoles);

/// <summary>One of the managed group's roles, for the pair form to pick from.</summary>
public sealed record GroupRoleView(string Id, string Name);

/// <param name="BanSyncFromBots">Null leaves it as it is.</param>
public sealed record DiscordSyncSettingsUpdate(
    bool RoleSyncOn,
    bool BanSyncToDiscord,
    bool BanSyncToVRChat,
    string? BanCopyAction,
    bool? BanSyncFromBots = null);

/// <param name="Rank">Free text, up to 60 characters. Blank clears it.</param>
public sealed record RolePairUpdate(string VRChatRoleId, string DiscordRoleId, string Decides, bool Enabled, string? Rank = null);

/// <summary>One person out of step on one pair.</summary>
/// <param name="HeldIn">vrchat or discord: where they hold the role.</param>
/// <param name="GroupOwner">True when this is the group's owner.</param>
public sealed record OutOfStepMemberView(
    string? VRChatUserId,
    string? DiscordUserId,
    string? Name,
    string? VRChatRoleName,
    string? DiscordRoleName,
    string HeldIn,
    bool GroupOwner);

/// <summary>The people out of step on the pairs with one rank. A null rank is the pairs with none.</summary>
public sealed record OutOfStepRankView(string? Rank, IReadOnlyList<OutOfStepMemberView> Members);

/// <param name="Total">Everyone found, even if the groups were cut short.</param>
public sealed record OutOfStepView(int Total, IReadOnlyList<OutOfStepRankView> Ranks);

/// <summary>One change a sync would make, for the screen.</summary>
/// <param name="GroupOwner">True for a change to the group owner's group roles, which is never made.</param>
public sealed record PlannedChangeView(
    string What,
    string Platform,
    string? VRChatUserId,
    string? DiscordUserId,
    string? Name,
    string? RoleName,
    string Why,
    bool GroupOwner);

public sealed record SyncPreviewView(int Total, IReadOnlyList<PlannedChangeView> Changes, string? Problem);

/// <summary>
/// Settings → Discord → Role and ban sync (M5 §3, §4).
/// </summary>
/// <remarks>
/// <para>
/// Two permissions, not one. Setting the pairs up and seeing what a sync would do is
/// <see cref="ModbotPermissions.ManageDiscordSync"/>; making it happen against a server that is
/// already running is <see cref="ModbotPermissions.RunDiscordSync"/>, because the first run can
/// ban or move hundreds of people in one press.
/// </para>
/// <para>
/// <strong>A permission the bot does not hold is refused here</strong>, with the permission named,
/// rather than discovered as a failure on the first pass (M5 §7). A bot that has never connected
/// is not second-guessed: nothing is known about what it may do, so the switch is allowed and the
/// pass reports the refusal if there is one.
/// </para>
/// <para>
/// <strong>Switching a ban direction on starts from now.</strong> The marker ban sync reads from is
/// moved to the newest fact, so turning a switch on cannot replay years of history as a flood of
/// bans. The backlog is the catch-up button, pressed after looking at the list.
/// </para>
/// </remarks>
public static class DiscordSyncEndpoints
{
    public static IEndpointRouteBuilder MapDiscordSync(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup("/api/discord-sync").WithTags("Settings");

        group.MapGet("", async (
                [FromServices] ModbotContext db,
                CancellationToken ct) => Results.Ok(await ViewAsync(db, ct)))
            .WithName("GetDiscordSync")
            .WithSummary("Get Discord sync")
            .WithDescription("Role pairs, the sync switches, and what the bot may do in the server.")
            .Produces<DiscordSyncSettingsView>()
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ManageDiscordSync);

        group.MapPut("", async (
                HttpContext http,
                [FromBody] DiscordSyncSettingsUpdate body,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                var action = body.BanCopyAction ?? DiscordBanCopyActions.Ban;

                if (!DiscordBanCopyActions.IsKnown(action))
                    return Results.BadRequest(new { error = "A VRChat ban can either ban in Discord or remove from the server." });

                var settings = await db.GetSettingsAsync(ct);
                var server = await ServerAsync(db, settings.DiscordGuildId, ct);

                if (body.RoleSyncOn && !settings.DiscordRoleSyncOn && server is { BotCanManageRoles: false })
                    return Results.BadRequest(new { error = "The bot needs Manage Roles in the Discord server before roles can be kept in step." });

                if (body.BanSyncToDiscord && !settings.DiscordBanSyncToDiscord && server is not null)
                {
                    if (action == DiscordBanCopyActions.Ban && !server.BotCanBanMembers)
                        return Results.BadRequest(new { error = "The bot needs Ban Members in the Discord server before a group ban can be copied there." });

                    if (action == DiscordBanCopyActions.Remove && !server.BotCanRemoveMembers)
                        return Results.BadRequest(new { error = "The bot needs Kick Members in the Discord server before a group ban can remove somebody there." });
                }

                // A direction going from off to on starts from now, not from the beginning of the
                // log. The bans that are already different are the catch-up button's business.
                var switchedOn = (body.BanSyncToDiscord && !settings.DiscordBanSyncToDiscord)
                                 || (body.BanSyncToVRChat && !settings.DiscordBanSyncToVRChat);

                var change = new SettingsChange("discordSync")
                    .Field("roleSyncOn", settings.DiscordRoleSyncOn, body.RoleSyncOn)
                    .Field("banSyncToDiscord", settings.DiscordBanSyncToDiscord, body.BanSyncToDiscord)
                    .Field("banSyncToVRChat", settings.DiscordBanSyncToVRChat, body.BanSyncToVRChat)
                    .Field("banSyncFromBots", settings.DiscordBanSyncFromBots, body.BanSyncFromBots ?? settings.DiscordBanSyncFromBots)
                    .Field("banCopyAction", settings.DiscordBanCopyAction, action);

                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                settings.DiscordRoleSyncOn = body.RoleSyncOn;
                settings.DiscordBanSyncToDiscord = body.BanSyncToDiscord;
                settings.DiscordBanSyncToVRChat = body.BanSyncToVRChat;
                settings.DiscordBanSyncFromBots = body.BanSyncFromBots ?? settings.DiscordBanSyncFromBots;
                settings.DiscordBanCopyAction = action;

                if (switchedOn)
                    await StartFromNowAsync(db, clock, ct);

                await db.SaveChangesAsync(ct);
                await change.RecordAsync(http, ct);
                await transaction.CommitAsync(ct);

                return Results.Ok(await ViewAsync(db, ct));
            })
            .WithName("SetDiscordSync")
            .WithSummary("Update Discord sync")
            .WithDescription("Save the sync switches.")
            .Produces<DiscordSyncSettingsView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ManageDiscordSync);

        group.MapPost("/pairs", async (
                HttpContext http,
                [FromBody] RolePairUpdate body,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                if (Refuse(body) is { } refusal)
                    return Results.BadRequest(new { error = refusal });

                var vrchatRoleId = body.VRChatRoleId.Trim();
                var discordRoleId = body.DiscordRoleId.Trim();

                // The same lock linked roles take, so a pair and a both-ways link saved at once
                // cannot both pass the check that keeps them off one Discord role.
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                await StaffRoles.LockSavesAsync(db, ct);

                var taken = await db.DiscordRolePairs.AsNoTracking()
                    .AnyAsync(p => p.VRChatRoleId == vrchatRoleId || p.DiscordRoleId == discordRoleId, ct);

                if (taken)
                    return Results.BadRequest(new { error = "One of those roles is already paired with another." });

                // A Discord role a linked role gives and takes both ways is that sync's to write;
                // two syncs writing one role would undo each other (staff roles from Discord §3.1).
                if (await db.DiscordStaffRoles.AsNoTracking()
                        .AnyAsync(m => m.DiscordRoleId == discordRoleId && m.Direction == StaffRoleDirections.Both, ct))
                {
                    return Results.BadRequest(new { error = LinkedBothWays });
                }

                // A list giving the same role would undo what the pair decides every minute (roles
                // from lists design §4).
                if (await db.DiscordListRoles.AsNoTracking().AnyAsync(p => p.DiscordRoleId == discordRoleId, ct))
                    return Results.BadRequest(new { error = "A list already gives that Discord role." });

                var now = clock.UtcNow;

                var pair = new DiscordRolePair
                {
                    VRChatRoleId = vrchatRoleId,
                    DiscordRoleId = discordRoleId,
                    Decides = body.Decides,
                    Enabled = body.Enabled,
                    Rank = CleanRank(body.Rank),
                    CreatedAt = now,
                    UpdatedAt = now,
                };

                db.DiscordRolePairs.Add(pair);
                await NameRolesAsync(db, pair, ct);
                await db.SaveChangesAsync(ct);

                await new SettingsChange("discordSyncPairs")
                    .Items<string>("pairs", [], [Describe(pair)])
                    .RecordAsync(http, ct);

                await transaction.CommitAsync(ct);

                return Results.Ok(await ViewAsync(db, ct));
            })
            .WithName("AddDiscordRolePair")
            .WithSummary("Add role pair")
            .WithDescription("Pair a group role with a Discord role.")
            .Produces<DiscordSyncSettingsView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ManageDiscordSync);

        group.MapPut("/pairs/{id:guid}", async (
                HttpContext http,
                Guid id,
                [FromBody] RolePairUpdate body,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                CancellationToken ct) =>
            {
                ArgumentNullException.ThrowIfNull(body);

                if (Refuse(body) is { } refusal)
                    return Results.BadRequest(new { error = refusal });

                var pair = await db.DiscordRolePairs.FirstOrDefaultAsync(p => p.Id == id, ct);

                if (pair is null)
                    return Results.NotFound();

                var vrchatRoleId = body.VRChatRoleId.Trim();
                var discordRoleId = body.DiscordRoleId.Trim();

                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                await StaffRoles.LockSavesAsync(db, ct);

                var taken = await db.DiscordRolePairs.AsNoTracking()
                    .AnyAsync(p => p.Id != id && (p.VRChatRoleId == vrchatRoleId || p.DiscordRoleId == discordRoleId), ct);

                if (taken)
                    return Results.BadRequest(new { error = "One of those roles is already paired with another." });

                // A Discord role a linked role gives and takes both ways is that sync's to write;
                // two syncs writing one role would undo each other (staff roles from Discord §3.1).
                if (await db.DiscordStaffRoles.AsNoTracking()
                        .AnyAsync(m => m.DiscordRoleId == discordRoleId && m.Direction == StaffRoleDirections.Both, ct))
                {
                    return Results.BadRequest(new { error = LinkedBothWays });
                }

                // A list giving the same role would undo what the pair decides every minute (roles
                // from lists design §4).
                if (await db.DiscordListRoles.AsNoTracking().AnyAsync(p => p.DiscordRoleId == discordRoleId, ct))
                    return Results.BadRequest(new { error = "A list already gives that Discord role." });

                var pairBefore = Describe(pair);

                pair.VRChatRoleId = vrchatRoleId;
                pair.DiscordRoleId = discordRoleId;
                pair.Decides = body.Decides;
                pair.Enabled = body.Enabled;
                pair.Rank = CleanRank(body.Rank);
                pair.UpdatedAt = clock.UtcNow;
                pair.Problem = null;

                await NameRolesAsync(db, pair, ct);
                await db.SaveChangesAsync(ct);

                await new SettingsChange("discordSyncPairs")
                    .Items<string>("pairs", [pairBefore], [Describe(pair)])
                    .RecordAsync(http, ct);

                await transaction.CommitAsync(ct);

                return Results.Ok(await ViewAsync(db, ct));
            })
            .WithName("SetDiscordRolePair")
            .WithSummary("Update role pair")
            .WithDescription("Change a role pair.")
            .Produces<DiscordSyncSettingsView>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .RequiresFlag(ModbotPermissions.ManageDiscordSync);

        group.MapDelete("/pairs/{id:guid}", async (
                HttpContext http,
                Guid id,
                [FromServices] ModbotContext db,
                CancellationToken ct) =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                var pair = await db.DiscordRolePairs.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);

                await db.DiscordRolePairs.Where(p => p.Id == id).ExecuteDeleteAsync(ct);

                if (pair is not null)
                {
                    await new SettingsChange("discordSyncPairs")
                        .Items<string>("pairs", [Describe(pair)], [])
                        .RecordAsync(http, ct);
                }

                await transaction.CommitAsync(ct);

                return Results.Ok(await ViewAsync(db, ct));
            })
            .WithName("DeleteDiscordRolePair")
            .WithSummary("Delete role pair")
            .WithDescription("Stop pairing two roles. Neither role is changed.")
            .Produces<DiscordSyncSettingsView>()
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ManageDiscordSync);

        group.MapPost("/preview", async (
                [FromServices] IDiscordSyncRunner runner,
                CancellationToken ct) => Results.Ok(View(await runner.PreviewAsync(ct))))
            .WithName("PreviewDiscordSync")
            .WithSummary("Preview Discord sync")
            .WithDescription("What the two syncs would change right now. Changes nothing.")
            .Produces<SyncPreviewView>()
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ManageDiscordSync);

        group.MapGet("/out-of-step", async (
                [FromServices] IDiscordSyncRunner runner,
                CancellationToken ct) => Results.Ok(GroupByRank(await runner.OutOfStepAsync(ct))))
            .WithName("GetOutOfStep")
            .WithSummary("Get who is out of step")
            .WithDescription("Linked members whose group roles and Discord roles disagree on a paired role, grouped by rank. Changes nothing.")
            .Produces<OutOfStepView>()
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ManageDiscordSync);

        group.MapPost("/run", async (
                [FromServices] IDiscordSyncRunner runner,
                CancellationToken ct) => Results.Ok(View(await runner.CatchUpAsync(ct))))
            .WithName("RunDiscordSync")
            .WithSummary("Run Discord sync")
            .WithDescription("Copy the roles and bans that are already different.")
            .Produces<SyncPreviewView>()
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.RunDiscordSync);

        return app;
    }

    // ── Pieces ─────────────────────────────────────────────────────────────────────────────

    internal const string LinkedBothWays = "That Discord role is linked to a Modbot role both ways, so it cannot be paired.";

    /// <summary>One pair in the words the audit log shows: "Staff with Staff, decided by vrchat, on".</summary>
    private static string Describe(DiscordRolePair pair)
        => $"{pair.VRChatRoleName ?? pair.VRChatRoleId} with {pair.DiscordRoleName ?? pair.DiscordRoleId}, "
           + $"decided by {pair.Decides}, {(pair.Enabled ? "on" : "off")}"
           + (pair.Rank is null ? "" : $", rank {pair.Rank}");

    private static string? CleanRank(string? rank) => string.IsNullOrWhiteSpace(rank) ? null : rank.Trim();

    /// <summary>
    /// Groups the people by rank label, in the order the ranks first appear (the order their pairs
    /// were made), with the people on pairs that have no rank last. Labels that differ only in
    /// capital letters are one group.
    /// </summary>
    private static OutOfStepView GroupByRank(OutOfStepList list)
    {
        var ranks = list.Members
            .GroupBy(m => m.Rank ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .Select((g, index) => (Order: g.Key.Length == 0 ? int.MaxValue : index, Group: g))
            .OrderBy(x => x.Order)
            .Select(x => new OutOfStepRankView(
                x.Group.Key.Length == 0 ? null : x.Group.First().Rank,
                x.Group
                    .Select(m => new OutOfStepMemberView(
                        m.VRChatUserId, m.DiscordUserId, m.Name, m.VRChatRoleName, m.DiscordRoleName, m.HeldIn,
                        m.GroupOwner))
                    .ToList()))
            .ToList();

        return new OutOfStepView(list.Total, ranks);
    }

    private static string? Refuse(RolePairUpdate body)
    {
        if (string.IsNullOrWhiteSpace(body.VRChatRoleId))
            return "Pick a group role.";

        if (string.IsNullOrWhiteSpace(body.DiscordRoleId))
            return "Pick a Discord role.";

        if (!RoleSyncDecides.IsKnown(body.Decides))
            return "A pair is decided by VRChat, by Discord, or by nobody.";

        if (CleanRank(body.Rank) is { Length: > DiscordRolePair.RankMaxLength })
            return $"A rank can be at most {DiscordRolePair.RankMaxLength} characters.";

        return null;
    }

    /// <summary>
    /// Writes today's names for both roles onto the pair, so a fact about a role change years from
    /// now can say "Staff" rather than an id.
    /// </summary>
    private static async Task NameRolesAsync(ModbotContext db, DiscordRolePair pair, CancellationToken ct)
    {
        var settings = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct);

        pair.DiscordRoleName = await db.DiscordRoles.AsNoTracking()
            .Where(r => r.RoleId == pair.DiscordRoleId)
            .Select(r => r.Name)
            .FirstOrDefaultAsync(ct);

        pair.VRChatRoleName = (GroupInfoSnapshot.Parse(settings?.GroupInfoSnapshot)?.Roles ?? [])
            .FirstOrDefault(r => r.Id == pair.VRChatRoleId)?.Name;
    }

    /// <summary>Moves the ban marker to the newest fact, so a switch turned on starts from now.</summary>
    private static async Task StartFromNowAsync(ModbotContext db, IModbotClock clock, CancellationToken ct)
    {
        var newest = await db.Events.AsNoTracking().OrderByDescending(e => e.Id).Select(e => e.Id).FirstOrDefaultAsync(ct);

        var state = await db.DiscordSyncState.FirstOrDefaultAsync(s => s.Id == 1, ct);

        if (state is null)
        {
            state = new DiscordSyncState { Id = 1 };
            db.DiscordSyncState.Add(state);
        }

        state.BansReadThrough = newest;
        state.BansReadAt = clock.UtcNow;
        state.BansProblem = null;
    }

    private static Task<DiscordServer?> ServerAsync(ModbotContext db, string? guildId, CancellationToken ct)
        => string.IsNullOrWhiteSpace(guildId)
            ? Task.FromResult<DiscordServer?>(null)
            : db.DiscordServers.AsNoTracking().FirstOrDefaultAsync(s => s.GuildId == guildId, ct);

    private static async Task<DiscordSyncSettingsView> ViewAsync(ModbotContext db, CancellationToken ct)
    {
        var settings = await db.GetSettingsAsync(ct);
        var server = await ServerAsync(db, settings.DiscordGuildId, ct);
        var state = await db.DiscordSyncState.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct);

        var snapshot = GroupInfoSnapshot.Parse(settings.GroupInfoSnapshot);
        var vrchatNames = (snapshot?.Roles ?? [])
            .Where(r => r.Name is { Length: > 0 })
            .ToDictionary(r => r.Id, r => r.Name!, StringComparer.Ordinal);

        var discordRoles = settings.DiscordGuildId is null
            ? []
            : await db.DiscordRoles.AsNoTracking()
                .Where(r => r.GuildId == settings.DiscordGuildId)
                .ToDictionaryAsync(r => r.RoleId, StringComparer.Ordinal, ct);

        var pairs = await db.DiscordRolePairs.AsNoTracking()
            .OrderBy(p => p.CreatedAt)
            .ToListAsync(ct);

        return new DiscordSyncSettingsView(
            settings.DiscordRoleSyncOn,
            settings.DiscordBanSyncToDiscord,
            settings.DiscordBanSyncToVRChat,
            settings.DiscordBanSyncFromBots,
            settings.DiscordBanCopyAction,
            server?.BotCanBanMembers ?? false,
            server?.BotCanRemoveMembers ?? false,
            server?.BotCanManageRoles ?? false,
            state?.RolesRanAt,
            state?.RolesProblem,
            state?.BansReadAt,
            state?.BansProblem,
            pairs.Select(p => new RolePairView(
                    p.Id,
                    p.VRChatRoleId,
                    vrchatNames.TryGetValue(p.VRChatRoleId, out var vrchatName) ? vrchatName : p.VRChatRoleName,
                    p.DiscordRoleId,
                    discordRoles.TryGetValue(p.DiscordRoleId, out var role) ? role.Name : p.DiscordRoleName,
                    p.Decides,
                    p.Enabled,
                    role?.BotCanAssign ?? false,
                    p.Rank,
                    p.Problem))
                .ToList(),
            (snapshot?.Roles ?? [])
                .Select(r => new GroupRoleView(r.Id, string.IsNullOrWhiteSpace(r.Name) ? r.Id : r.Name!))
                .ToList());
    }

    private static SyncPreviewView View(SyncPreview preview) => new(
        preview.Total,
        preview.Changes
            .Select(c => new PlannedChangeView(
                c.What, c.Platform, c.VRChatUserId, c.DiscordUserId, c.Name, c.RoleName, c.Why, c.GroupOwner))
            .ToList(),
        preview.Problem);
}
