namespace Modbot.Core.Data.Entities;

/// <summary>
/// One award of points to one person for one date of an event they came to. The table is
/// <c>member_point</c>, the ledger: a person's total is the sum of their rows.
/// </summary>
/// <remarks>
/// <para>
/// Written from <see cref="EventAttendee"/> rows by the milestone counter, so only people Modbot counted
/// as coming are here. The key is the promise: the same attendance counted twice, in two copies of Modbot
/// or after a restart, gives the one row.
/// </para>
/// <para>
/// <see cref="Points"/> is what the setting said when the row was written, so a later change to the
/// setting never changes an award already made.
/// </para>
/// <para>
/// Seen by staff only. Names a VRChat account, so a purge of that account deletes its rows.
/// </para>
/// </remarks>
public class MemberPoint
{
    /// <summary>The longest <see cref="Reason"/> kept.</summary>
    public const int MaxReasonLength = 160;

    /// <summary>The VRChat user id. An opaque string; never parsed.</summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>The event.</summary>
    public Guid EventId { get; set; }

    /// <summary>The date, as <see cref="CalendarOpening.OccurrenceStartsAt"/> names it.</summary>
    public DateTimeOffset OccurrenceStartsAt { get; set; }

    /// <summary>How many points this award gave.</summary>
    public int Points { get; set; }

    /// <summary>Why, in plain words: "Came to" and the event's title when it was awarded.</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>When Modbot gave the award.</summary>
    public DateTimeOffset AwardedAt { get; set; }
}
