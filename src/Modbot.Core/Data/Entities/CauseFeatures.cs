namespace Modbot.Core.Data.Entities;

/// <summary>
/// The automatic features that can cause a fact, by the key stored in
/// <see cref="FactCause.Feature"/>, and the label a person reads.
/// </summary>
/// <remarks>
/// A key is stored, so it is never renamed; a label may change. The labels follow the page
/// titles in the docs.
/// </remarks>
public static class CauseFeatures
{
    public const string AutoMod = "automod";
    public const string AutomaticRoles = "automatic-roles";
    public const string RoleSync = "role-sync";
    public const string StaffRoles = "staff-roles";
    public const string ListRoles = "list-roles";
    public const string Supporters = "supporters";
    public const string JoinGate = "join-gate";
    public const string LinkedRoles = "linked-roles";
    public const string RoleMenus = "role-menus";
    public const string BanCopy = "ban-copy";

    private static readonly Dictionary<string, string> Labels = new()
    {
        [AutoMod] = "AutoMod",
        [AutomaticRoles] = "Automatic roles",
        [RoleSync] = "Role sync",
        [StaffRoles] = "Staff roles",
        [ListRoles] = "Roles from lists",
        [Supporters] = "Supporters",
        [JoinGate] = "Join gate",
        [LinkedRoles] = "Linked accounts",
        [RoleMenus] = "Role menus",
        [BanCopy] = "Copied bans",
    };

    /// <summary>Every key, in the order the labels are listed.</summary>
    public static IReadOnlyList<string> Keys { get; } = [.. Labels.Keys];

    /// <summary>Whether this build knows the key.</summary>
    public static bool IsKnown(string key) => Labels.ContainsKey(key);

    /// <summary>The label for a key, or null for a key this build does not know.</summary>
    public static string? LabelOf(string key) => Labels.GetValueOrDefault(key);
}
