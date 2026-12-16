namespace Modbot.Core.Data.Entities;

/// <summary>What the alert sign-up page is limited to, in one place for the page, the save and the settings card.</summary>
public static class EventAlertLimits
{
    /// <summary>The most alerts the page offers. Matches a role menu's most roles.</summary>
    public const int MostAlerts = 25;

    public const int MostNameLength = 80;
}

/// <summary>
/// One event alert the member sign-up page offers: a name members see, and the Discord role that is
/// pinged for it. A member who switches the alert on is given the role; switching it off takes it
/// away. The table is <c>event_alert_option</c>.
/// </summary>
public class EventAlertOption
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>What the page calls the alert.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The Discord role given to members who want the alert. Text, never parsed. One alert each.</summary>
    public string RoleId { get; set; } = string.Empty;

    /// <summary>The alert's place on the page, from 0.</summary>
    public int Position { get; set; }
}
