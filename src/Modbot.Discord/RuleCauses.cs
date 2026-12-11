using Modbot.Analytics.Facts;
using Modbot.Core.Data.Entities;

namespace Modbot.Discord;

/// <summary>
/// The cause a Discord feature puts on the facts it writes: which feature, which of its rules, and
/// what that rule is called now (kept with the fact, so a rule deleted later can still be named).
/// </summary>
/// <remarks>
/// The names are computed here from what the writer already holds, in one place, so the five
/// features say them the same way. A name that is not known falls back to the id, never to a
/// made-up word.
/// </remarks>
public static class RuleCauses
{
    /// <summary>A role sync pair, named "<c>VRChat role</c> and <c>Discord role</c>" from the names stored on the pair.</summary>
    public static CauseRef RoleSync(DiscordRolePair pair)
    {
        ArgumentNullException.ThrowIfNull(pair);

        return new CauseRef(
            CauseFeatures.RoleSync,
            pair.Id.ToString(),
            $"{Named(pair.VRChatRoleName, pair.VRChatRoleId)} and {Named(pair.DiscordRoleName, pair.DiscordRoleId)}");
    }

    /// <summary>
    /// A staff role mapping, named "<c>Discord role</c> gives <c>Modbot role</c>". A change with no
    /// mapping behind it (an account whose Discord link came off) names the feature only.
    /// </summary>
    public static CauseRef StaffRole(Guid? mappingId, string? discordRoleName, string? discordRoleId, string modbotRoleName)
        => mappingId is { } id
            ? new CauseRef(CauseFeatures.StaffRoles, id.ToString(), $"{Named(discordRoleName, discordRoleId)} gives {modbotRoleName}")
            : StaffRolesFeature;

    /// <summary>Staff roles as a whole, for a fact about no one mapping.</summary>
    public static CauseRef StaffRolesFeature { get; } = new(CauseFeatures.StaffRoles, string.Empty, string.Empty);

    /// <summary>A list role pairing, named "<c>list name</c> gives <c>role name</c>".</summary>
    public static CauseRef ListRole(Guid pairingId, string listName, string roleName)
        => new(CauseFeatures.ListRoles, pairingId.ToString(), $"{listName} gives {roleName}");

    /// <summary>A supporter tier, named by the tier's own name. No tier known (it was deleted) names the feature only.</summary>
    public static CauseRef Supporter(SupporterTier? tier)
        => tier is null
            ? new CauseRef(CauseFeatures.Supporters, string.Empty, string.Empty)
            : new CauseRef(CauseFeatures.Supporters, tier.Id.ToString(), tier.Name);

    /// <summary>The linked and 18+ roles: a setting, not a rule, so the feature only.</summary>
    public static CauseRef LinkedAccounts { get; } = new(CauseFeatures.LinkedRoles, string.Empty, string.Empty);

    /// <summary>A role menu, named by the menu's own name.</summary>
    public static CauseRef RoleMenu(Guid menuId, string menuName)
        => new(CauseFeatures.RoleMenus, menuId.ToString(), menuName);

    /// <summary>The join gate's time limit: the warning halfway and the removal after the minutes. A gate step has no row, so its id is a fixed key.</summary>
    public static CauseRef JoinGateTimeLimit { get; } = new(CauseFeatures.JoinGate, "time-limit", "Time limit");

    /// <summary>The join gate's steps, all done: the member role is given.</summary>
    public static CauseRef JoinGateStepsDone { get; } = new(CauseFeatures.JoinGate, "steps-done", "Steps done");

    /// <summary>The join gate as a whole, for a fact that no one step caused (somebody let in through Discord itself).</summary>
    public static CauseRef JoinGateFeature { get; } = new(CauseFeatures.JoinGate, string.Empty, string.Empty);

    /// <summary>A ban or unban copied from one place to the other: a setting, not a rule, so the feature only.</summary>
    public static CauseRef BanCopy { get; } = new(CauseFeatures.BanCopy, string.Empty, string.Empty);

    private static string Named(string? name, string? id)
        => !string.IsNullOrWhiteSpace(name) ? name : id ?? string.Empty;
}
