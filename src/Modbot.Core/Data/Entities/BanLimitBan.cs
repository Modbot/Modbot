namespace Modbot.Core.Data.Entities;

/// <summary>
/// One ban that counts towards one person's ban limit. Group and Discord bans go in the same table.
/// </summary>
/// <remarks>
/// <see cref="SourceKey"/> is unique: a ban Modbot reserved when a moderator pressed the button and
/// the same ban read back later from VRChat's audit log name the same key, so it counts once.
/// </remarks>
public class BanLimitBan
{
    public long Id { get; set; }

    /// <summary>Who made the ban, as <c>BanLimitPeople</c> names a person.</summary>
    public string PersonKey { get; set; } = string.Empty;

    /// <summary>When the ban was made. For a ban read back from VRChat, the time VRChat gives, not the time it was read.</summary>
    public DateTimeOffset At { get; set; }

    /// <summary>Names this ban, so it can only be counted once.</summary>
    public string SourceKey { get; set; } = string.Empty;

    /// <summary>Where the ban was made, such as <c>modbot</c>, <c>discord</c> or <c>vrchat</c>.</summary>
    public string Source { get; set; } = string.Empty;
}
