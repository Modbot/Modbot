namespace Modbot.Analytics.BanLimits;

/// <summary>Somebody has just passed the ban limit.</summary>
/// <param name="Who">The person, with every id the ban was made under.</param>
/// <param name="PersonKey">See <see cref="BanLimitPeople"/>.</param>
/// <param name="Refused">True when Modbot refused a ban, false when the ban was already made (in VRChat) and could only be counted.</param>
/// <param name="Count">How many bans they have in the window that was passed.</param>
/// <param name="Window"><c>hour</c> or <c>day</c>.</param>
/// <param name="Limit">The limit of that window.</param>
/// <param name="FreeAt">When the lock ends by itself.</param>
public sealed record BanLimitPassed(
    BanLimitWho Who,
    string PersonKey,
    bool Refused,
    int Count,
    string Window,
    int Limit,
    DateTimeOffset? FreeAt);

/// <summary>
/// Something that wants to act when somebody passes the ban limit, once for each time they do. Runs
/// after the lock, the audit entry and the staff alert are saved. A hook that fails is logged and
/// does not stop the others.
/// </summary>
/// <remarks>
/// The VRChat part uses this to take away a role that can ban from somebody who banned in VRChat
/// itself, where Modbot has no way to refuse.
/// </remarks>
public interface IBanLimitHook
{
    Task PassedAsync(BanLimitPassed passed, CancellationToken ct);
}
