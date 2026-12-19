using Microsoft.EntityFrameworkCore;
using Modbot.Core.Data;
using Modbot.Core.Discord;
using Modbot.Core.Users;

namespace Modbot.Analytics.BanLimits;

/// <summary>Whoever made a ban, by whichever ids are known. Any of the three may be empty.</summary>
/// <param name="ModbotUserId">A Modbot account.</param>
/// <param name="VRChatUserId">A VRChat account.</param>
/// <param name="DiscordUserId">A Discord account.</param>
/// <param name="DisplayName">The name to show in the alert and on the settings page.</param>
public sealed record BanLimitWho(Guid? ModbotUserId, string? VRChatUserId, string? DiscordUserId, string DisplayName);

/// <summary>
/// Which person a ban belongs to. One person has one count, however many accounts they ban from.
/// </summary>
/// <remarks>
/// <para>
/// A key is <c>modbot:&lt;id&gt;</c> when any of the ids is a staff account's, else
/// <c>vrchat:&lt;id&gt;</c> (a Discord account linked to a VRChat one counts as that VRChat account),
/// else <c>discord:&lt;id&gt;</c>. A staff account's Discord id is the one
/// <see cref="StaffDiscord"/> accepts, never the raw column.
/// </para>
/// </remarks>
public static class BanLimitPeople
{
    public static string ModbotKey(Guid id) => $"modbot:{id:D}";

    public static async Task<string> KeyOfAsync(ModbotContext db, BanLimitWho who, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(who);

        if (who.ModbotUserId is { } known)
            return ModbotKey(known);

        var vrchat = Clean(who.VRChatUserId);
        var discord = Clean(who.DiscordUserId);

        // The two sides of an active link are one person.
        if (vrchat is not null && discord is null)
            discord = await db.LinkedDiscordUserIdAsync(vrchat, ct).ConfigureAwait(false);
        else if (discord is not null && vrchat is null)
            vrchat = await db.LinkedVRChatUserIdAsync(discord, ct).ConfigureAwait(false);

        if (vrchat is not null)
        {
            var account = await db.Users.AsNoTracking()
                .Where(u => u.DeletedAt == null && u.VRChatUserId == vrchat)
                .OrderBy(u => u.Id)
                .Select(u => (Guid?)u.Id)
                .FirstOrDefaultAsync(ct)
                .ConfigureAwait(false);

            if (account is { } id)
                return ModbotKey(id);
        }

        if (discord is not null
            && await StaffDiscord.AccountForAsync(db, discord, now, ct).ConfigureAwait(false) is { } staff)
            return ModbotKey(staff.Id);

        if (vrchat is not null)
            return $"vrchat:{vrchat}";

        if (discord is not null)
            return $"discord:{discord}";

        throw new ArgumentException("A ban needs at least one account id to count against.", nameof(who));
    }

    /// <summary>
    /// Every key this account could be counted under, so an account can be told apart from the
    /// person it would unlock even when that person was counted before the account linked its ids.
    /// </summary>
    public static async Task<IReadOnlySet<string>> KeysOfAccountAsync(ModbotContext db, Guid accountId, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        var keys = new HashSet<string>(StringComparer.Ordinal) { ModbotKey(accountId) };

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == accountId, ct).ConfigureAwait(false);
        if (user is null)
            return keys;

        var vrchat = Clean(user.VRChatUserId);
        var discord = await StaffDiscord.CountedIdAsync(db, user, now, ct).ConfigureAwait(false);

        if (vrchat is not null)
        {
            keys.Add($"vrchat:{vrchat}");
            if (await db.LinkedDiscordUserIdAsync(vrchat, ct).ConfigureAwait(false) is { } linkedDiscord)
                keys.Add($"discord:{linkedDiscord}");
        }

        if (discord is not null)
        {
            keys.Add($"discord:{discord}");
            if (await db.LinkedVRChatUserIdAsync(discord, ct).ConfigureAwait(false) is { } linkedVRChat)
                keys.Add($"vrchat:{linkedVRChat}");
        }

        return keys;
    }

    private static string? Clean(string? id) => string.IsNullOrWhiteSpace(id) ? null : id.Trim();
}
