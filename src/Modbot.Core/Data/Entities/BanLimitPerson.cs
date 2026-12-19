namespace Modbot.Core.Data.Entities;

/// <summary>
/// What Modbot remembers about one person's ban limit: whether they are locked now, and from when
/// their bans count again after somebody lifted the lock.
/// </summary>
public class BanLimitPerson
{
    /// <summary>The person, as <c>BanLimitPeople</c> names one.</summary>
    public string PersonKey { get; set; } = string.Empty;

    /// <summary>The name shown in the alert and on the settings page.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Set when somebody lifts the lock. Bans made at or before it no longer count, so the person
    /// starts again from nothing.
    /// </summary>
    public DateTimeOffset? ClearedAt { get; set; }

    /// <summary>
    /// When the person reached the limit. Null when they are not locked. The lock ends by itself
    /// once enough bans have aged out of the hour and the day, and this is cleared the next time
    /// anything asks.
    /// </summary>
    public DateTimeOffset? LockedAt { get; set; }

    /// <summary>Which limit was reached: <c>hour</c> or <c>day</c>.</summary>
    public string? LockedWhy { get; set; }

    /// <summary>How many bans they had made in that window when they reached it.</summary>
    public int? LockedCount { get; set; }

    /// <summary>
    /// When a ban made directly in VRChat was first counted while this person was over the limit in
    /// this locked stretch, and staff were told. Null until then, and cleared with the lock, so each
    /// stretch tells staff about VRChat bans once.
    /// </summary>
    public DateTimeOffset? MadeInVRChatAt { get; set; }
}
