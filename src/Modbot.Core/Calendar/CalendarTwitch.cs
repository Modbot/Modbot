using Modbot.Core.Data.Entities;
using Modbot.Core.Twitch;

namespace Modbot.Core.Calendar;

/// <summary>What an event wants of the Twitch schedule right now (calendar-on-Twitch plan §4.3).</summary>
public enum CalendarTwitchWants
{
    /// <summary>Not on the schedule: every entry Modbot holds for the event is taken off.</summary>
    Nothing,

    /// <summary>On the schedule: <see cref="CalendarTwitchPlan"/> says what each entry should be.</summary>
    There,

    /// <summary>
    /// Left as it is: a finished event keeps the entries it has, and none is made now.
    /// </summary>
    KeptOnly,
}

/// <summary>
/// What goes to the Twitch schedule, and when (calendar-on-Twitch plan §4.3): one set of rules for
/// the sending loop, the event's default tick, readiness and the tests. The shape is
/// <see cref="CalendarGoogle"/>'s.
/// </summary>
/// <remarks>
/// <para>
/// The event's own tick (<c>PublishToTwitch</c>), the "Keep Twitch schedule updated" switch, the
/// "Delete Modbot's entries" mode and whether the owner has signed in to Twitch are not columns yet
/// (the sign-in and the data come in later steps), so each is taken as a plain parameter here.
/// </para>
/// <para>
/// <strong>Members-only events never go</strong>: the schedule is public. The rule is Google's.
/// </para>
/// <para>
/// <strong>A cancelled event</strong> is marked cancelled on Twitch for a day after its date ends
/// and then taken off, when it is made of single entries. One made of weekly entries is taken off at
/// once, because Twitch cannot mark a whole weekly entry cancelled (it cancels only the next date).
/// </para>
/// </remarks>
public static class CalendarTwitch
{
    /// <summary>How long after its date a cancelled single entry stays on Twitch, marked cancelled.</summary>
    public static readonly TimeSpan KeepCancelledFor = TimeSpan.FromDays(1);

    /// <summary>
    /// Twitch is set up for the schedule: a client id, a secret, a channel and a Check that passed
    /// (<see cref="TwitchRules.SetUp"/>), and the channel's owner has signed in with the schedule's
    /// permission and has not had to sign in again (<paramref name="signedIn"/>).
    /// </summary>
    public static bool SetUp(Settings settings, bool signedIn)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return signedIn && TwitchRules.SetUp(settings);
    }

    /// <summary>Set up, "Keep Twitch schedule updated" is on and Modbot's entries are not being deleted: events are sent.</summary>
    public static bool Ready(Settings settings, bool signedIn, bool scheduleOn, bool removing) =>
        SetUp(settings, signedIn) && scheduleOn && !removing;

    /// <summary>Whether an event is for the group's members only, and so never goes: <see cref="CalendarGoogle.MembersOnly(CalendarEvent)"/>.</summary>
    public static bool MembersOnly(CalendarEvent calendarEvent) => CalendarGoogle.MembersOnly(calendarEvent);

    /// <summary>
    /// Whether a new event, or one read in from VRChat, starts ticked (owner's answer to question 3,
    /// 2026-12-05, as Google): Twitch is set up, and the event is not for members only.
    /// </summary>
    public static bool TicksByDefault(Settings settings, bool signedIn, CalendarEvent calendarEvent) =>
        SetUp(settings, signedIn) && !MembersOnly(calendarEvent);

    /// <summary>
    /// How the event stands towards the schedule at <paramref name="now"/>, from the event alone.
    /// </summary>
    /// <param name="publishToTwitch">The event's own tick for Twitch.</param>
    public static CalendarTwitchWants WantsOf(CalendarEvent calendarEvent, bool publishToTwitch, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);

        if (!publishToTwitch || calendarEvent.DeletedAt is not null || MembersOnly(calendarEvent))
            return CalendarTwitchWants.Nothing;

        return calendarEvent.State switch
        {
            CalendarEventStates.Scheduled or CalendarEventStates.Open => CalendarTwitchWants.There,
            CalendarEventStates.Finished => CalendarTwitchWants.KeptOnly,

            // Weekly entries cannot be marked cancelled, so they go at once (plan §4.6).
            CalendarEventStates.Cancelled when CalendarTwitchPlan.KindOf(calendarEvent) == CalendarTwitchKind.Single
                && now < KeptUntil(calendarEvent) => CalendarTwitchWants.There,
            _ => CalendarTwitchWants.Nothing,
        };
    }

    /// <summary>Whether the event goes to Twitch now: ready, and the event wants to be there.</summary>
    public static bool Wants(
        CalendarEvent calendarEvent, bool publishToTwitch, Settings settings, bool signedIn, bool scheduleOn, bool removing, DateTimeOffset now) =>
        Ready(settings, signedIn, scheduleOn, removing) && WantsOf(calendarEvent, publishToTwitch, now) == CalendarTwitchWants.There;

    /// <summary>Until when a cancelled event stays on Twitch, marked: a day after the date it was cancelled on ends.</summary>
    public static DateTimeOffset KeptUntil(CalendarEvent calendarEvent) =>
        CalendarGoogle.CancelledDate(calendarEvent).EndsAt + KeepCancelledFor;
}
