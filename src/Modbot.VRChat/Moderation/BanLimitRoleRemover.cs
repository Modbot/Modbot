using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modbot.Analytics.BanLimits;
using Modbot.Analytics.Facts;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.Core.Logging;
using Modbot.Core.Time;
using Modbot.VRChat.Sync;
using Serilog;

namespace Modbot.VRChat.Moderation;

/// <summary>
/// Takes the VRChat roles that can ban away from somebody who banned past the limit in VRChat itself,
/// where Modbot has no way to refuse the ban.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Its own switch, off until turned on.</strong> Staff are alerted by the limiter whatever
/// the switch says; this only acts when <see cref="Settings.BanLimitsRemovesRoles"/> is on, and never
/// for a ban Modbot itself refused (nothing was made in VRChat then).
/// </para>
/// <para>
/// <strong>Only roles that can ban.</strong> A role counts when its permissions hold
/// <see cref="VRChatGroupPermissions.ManageBans"/> or <see cref="VRChatGroupPermissions.Every"/>, read
/// from the stored group. The group's owner holds every permission whatever their roles, so for them
/// staff are told and nothing is taken.
/// </para>
/// <para>
/// <strong>No retry.</strong> Each role is taken once. The first failure of any kind, a 429 included,
/// stops the rest, and what was refused is said in the follow-up message and the audit log.
/// </para>
/// </remarks>
public sealed class BanLimitRoleRemover : IBanLimitHook
{
    private readonly ModbotContext _db;
    private readonly GroupRoles _roles;
    private readonly IFactWriter _facts;
    private readonly EventPartitionMaintainer _partitions;
    private readonly IModbotClock _clock;
    private readonly IDiscordChannelPoster _poster;
    private readonly ILogger _log;

    public BanLimitRoleRemover(
        ModbotContext db,
        GroupRoles roles,
        IFactWriter facts,
        EventPartitionMaintainer partitions,
        IModbotClock clock,
        IDiscordChannelPoster poster,
        ILogger? log = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(partitions);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(poster);

        _db = db;
        _roles = roles;
        _facts = facts;
        _partitions = partitions;
        _clock = clock;
        _poster = poster;
        _log = (log ?? Log.Logger).ForContext(LogArea.Name, LogArea.Moderation);
    }

    public async Task PassedAsync(BanLimitPassed passed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(passed);

        if (passed.Refused)
            return;

        var settings = await _db.GetSettingsAsync(ct).ConfigureAwait(false);
        if (!settings.BanLimitsRemovesRoles || settings.ManagedGroupId is not { Length: > 0 } groupId)
            return;

        var userId = await VRChatIdOfAsync(passed.Who, ct).ConfigureAwait(false);
        if (userId is null)
            return;

        var name = string.IsNullOrWhiteSpace(passed.Who.DisplayName) ? passed.PersonKey : passed.Who.DisplayName;
        var group = GroupInfoSnapshot.Parse(settings.GroupInfoSnapshot);

        var outcome = await RemoveAsync(groupId, userId, group, ct).ConfigureAwait(false);

        await TellAsync(settings, name, outcome, ct).ConfigureAwait(false);
        await WriteFactAsync(passed.PersonKey, name, outcome, ct).ConfigureAwait(false);
    }

    private async Task<string?> VRChatIdOfAsync(BanLimitWho who, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(who.VRChatUserId))
            return who.VRChatUserId.Trim();

        if (who.ModbotUserId is not { } account)
            return null;

        var id = await _db.Users.AsNoTracking()
            .Where(u => u.Id == account)
            .Select(u => u.VRChatUserId)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        return string.IsNullOrWhiteSpace(id) ? null : id.Trim();
    }

    private async Task<RolesOutcome> RemoveAsync(string groupId, string userId, GroupInfoSnapshot? group, CancellationToken ct)
    {
        if (group is null)
            return new RolesOutcome(RolesStop.GroupNotRead, [], [], null, null);

        if (group.IsOwner(userId))
            return new RolesOutcome(RolesStop.Owner, [], [], null, null);

        var held = await HeldRolesAsync(groupId, userId, ct).ConfigureAwait(false);
        var canBan = group.Roles
            .Where(r => held.Contains(r.Id) && CanBan(r))
            .OrderBy(r => r.Id, StringComparer.Ordinal)
            .ToList();

        if (canBan.Count == 0)
            return new RolesOutcome(RolesStop.NoneToTake, [], [], null, null);

        var removed = new List<string>();
        for (var i = 0; i < canBan.Count; i++)
        {
            var role = canBan[i];
            var result = await _roles.TakeAsync(groupId, userId, role.Id, ct, VRChatCallPriority.Interactive).ConfigureAwait(false);
            if (result.Success)
            {
                removed.Add(NameOf(role));
                continue;
            }

            _log.Warning("Ban limit: VRChat refused taking role {RoleId} from {UserId}: {Error}; no more roles are tried.",
                role.Id, userId, result.ErrorMessage);

            return new RolesOutcome(
                RolesStop.Refused,
                removed,
                [.. canBan.Skip(i + 1).Select(NameOf)],
                NameOf(role),
                result.ErrorMessage ?? "VRChat did not say why.");
        }

        return new RolesOutcome(RolesStop.Done, removed, [], null, null);
    }

    /// <summary>Whether the role can ban: it names the ban permission, or every permission.</summary>
    internal static bool CanBan(GroupRoleSnapshot role)
        => role.Permissions.Any(p =>
            string.Equals(p, VRChatGroupPermissions.ManageBans, StringComparison.Ordinal)
            || string.Equals(p, VRChatGroupPermissions.Every, StringComparison.Ordinal));

    private static string NameOf(GroupRoleSnapshot role) => string.IsNullOrWhiteSpace(role.Name) ? role.Id : role.Name;

    private async Task<HashSet<string>> HeldRolesAsync(string groupId, string userId, CancellationToken ct)
    {
        var json = await _db.GroupMembers.AsNoTracking()
            .Where(m => m.GroupId == groupId && m.UserId == userId && m.LeftAt == null)
            .Select(m => m.Roles)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        var ids = string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<List<string>>(json);
        return new HashSet<string>(ids ?? [], StringComparer.Ordinal);
    }

    private async Task TellAsync(Settings settings, string name, RolesOutcome outcome, CancellationToken ct)
    {
        if (settings.BanLimitsChannelId is not { Length: > 0 } channel)
            return;

        try
        {
            if (!await _poster.PostAsync(channel, outcome.Text(name), ct).ConfigureAwait(false))
                _log.Warning("The message about {Person}'s VRChat roles was not posted: Discord did not take it.", name);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Warning(ex, "The message about {Person}'s VRChat roles was not posted.", name);
        }
    }

    private async Task WriteFactAsync(string personKey, string name, RolesOutcome outcome, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        await _partitions.EnsureForAsync(now, ct).ConfigureAwait(false);

        var data = new JsonObject
        {
            ["name"] = name,
            ["result"] = outcome.Stop.ToString(),
            ["removed"] = new JsonArray([.. outcome.Removed.Select(r => (JsonNode?)JsonValue.Create(r))]),
        };

        if (outcome.NotTried.Count > 0)
            data["notTried"] = new JsonArray([.. outcome.NotTried.Select(r => (JsonNode?)JsonValue.Create(r))]);

        if (outcome.RefusedRole is not null)
        {
            data["refusedRole"] = outcome.RefusedRole;
            data["refusedWhy"] = outcome.RefusedWhy;
        }

        await _facts.WriteAsync(
            new FactRecord
            {
                Type = FactType.BanLimitRolesRemoved,
                OccurredAt = now,
                SubjectPlatform = FactPlatform.Modbot,
                SubjectId = personKey,
                Source = FactSource.Modbot,
                Data = data,
            },
            ct).ConfigureAwait(false);
    }

    private enum RolesStop
    {
        /// <summary>Every role that can ban was taken.</summary>
        Done,

        /// <summary>VRChat refused one; the rest were not tried.</summary>
        Refused,

        /// <summary>They own the group: nothing to take, staff were only alerted.</summary>
        Owner,

        /// <summary>They hold no role that can ban.</summary>
        NoneToTake,

        /// <summary>The group's roles are not stored yet, so there is no telling which can ban.</summary>
        GroupNotRead,
    }

    private sealed record RolesOutcome(
        RolesStop Stop,
        IReadOnlyList<string> Removed,
        IReadOnlyList<string> NotTried,
        string? RefusedRole,
        string? RefusedWhy)
    {
        public string Text(string name) => Stop switch
        {
            RolesStop.Done => $"{name}: took away the VRChat roles that can ban: {string.Join(", ", Removed)}.",
            RolesStop.Refused => RefusedText(name),
            RolesStop.Owner => $"{name} owns the VRChat group, so no role was taken away.",
            RolesStop.NoneToTake => $"{name} holds no VRChat role that can ban, so no role was taken away.",
            _ => $"{name}: Modbot has not read the group's roles yet, so no role was taken away.",
        };

        private string RefusedText(string name)
        {
            var done = Removed.Count > 0 ? $"Took away {string.Join(", ", Removed)}. " : string.Empty;
            var left = NotTried.Count > 0 ? $" Not tried: {string.Join(", ", NotTried)}." : string.Empty;

            return $"{name}: {done}VRChat refused taking away {RefusedRole}: {RefusedWhy}{left}";
        }
    }
}
