using Modbot.Core.Data.Entities;

namespace Modbot.Core.Discord;

/// <summary>Who can see a channel, worked out from what the bot stored about the server.</summary>
public static class DiscordChannelVisibility
{
    /// <summary>Discord's Administrator permission bit: sees every channel, whatever its overwrites say.</summary>
    public const long Administrator = 1L << 3;

    /// <summary>Discord's View Channels permission bit.</summary>
    public const long ViewChannels = 1L << 10;

    /// <summary>
    /// Whether somebody holding only this role (and so @everyone) can see the channel, worked out the
    /// way Discord does: the permissions of @everyone and the role together, Administrator seeing
    /// everything, then the channel's overwrite for @everyone, then its overwrite for the role, Deny
    /// before Allow at each step.
    /// </summary>
    /// <param name="everyonePermissions">@everyone's server-wide permission bits, or null when not read yet.</param>
    /// <param name="rolePermissions">The role's server-wide permission bits, or null when not read yet.</param>
    /// <param name="overwrites">The channel's own overwrites. A synced channel already holds a copy of its category's.</param>
    /// <returns>Null when something needed is not read yet: nothing can be said about the channel.</returns>
    public static bool? RoleCanView(
        string roleId, long? rolePermissions, string everyoneId, long? everyonePermissions, ChannelViewOverwrites? overwrites)
    {
        if (rolePermissions is not { } role || everyonePermissions is not { } everyone || overwrites is null)
            return null;

        var together = role | everyone;
        if ((together & Administrator) != 0)
            return true;

        var sees = (together & ViewChannels) != 0;

        if (overwrites.Deny.Contains(everyoneId))
            sees = false;
        else if (overwrites.Allow.Contains(everyoneId))
            sees = true;

        if (overwrites.Deny.Contains(roleId))
            sees = false;
        else if (overwrites.Allow.Contains(roleId))
            sees = true;

        return sees;
    }
}
