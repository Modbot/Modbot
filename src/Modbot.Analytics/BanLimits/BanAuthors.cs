using Modbot.Core.Data.Entities;

namespace Modbot.Analytics.BanLimits;

/// <summary>Whose ban a ban fact is, in the one place that says so.</summary>
public static class BanAuthors
{
    /// <summary>
    /// The VRChat person who made a ban, or null when the ban was not made by a person in VRChat. A
    /// ban made through Modbot's own VRChat account is not a VRChat person's: the moderator who pressed
    /// the button in Modbot owns it.
    /// </summary>
    public static string? VRChatPersonOf(FactPlatform? platform, string? actorId, string? serviceAccountId)
        => platform == FactPlatform.VRChat
            && actorId is { Length: > 0 }
            && !string.Equals(actorId, serviceAccountId, StringComparison.Ordinal)
            ? actorId
            : null;
}
