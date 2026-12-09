using Modbot.Core.Data.Entities;

namespace Modbot.Core.Calendar;

/// <summary>
/// What Modbot knows about the linked channel's Twitch schedule rights. Twitch lets only Affiliates and
/// Partners add single (non-repeating) entries; anybody may add weekly ones (Twitch schedule plan §3).
/// </summary>
public enum CalendarTwitchChannelKind
{
    /// <summary>Not read yet: single entries are tried, and Twitch's refusal is shown if it comes.</summary>
    Unknown,

    /// <summary>Neither an Affiliate nor a Partner: weekly entries only.</summary>
    Neither,

    Affiliate,

    Partner,
}

/// <summary>
/// The Twitch settings the calendar rules read, as plain values. The columns behind them are added by the
/// sign-in and data steps of the Twitch schedule plan; whoever reads <see cref="Settings"/> maps them here.
/// </summary>
/// <param name="HasClient">The Twitch app's client id and secret are stored.</param>
/// <param name="ChannelChecked">The last Check found the channel and left no problem.</param>
/// <param name="SignedIn">The channel's owner signed in and the token has the schedule scope.</param>
/// <param name="SignInProblem">A refresh or a call was refused: the owner has to sign in again.</param>
/// <param name="ScheduleOn">Keep Twitch schedule updated is on.</param>
/// <param name="Removing">Delete Modbot's entries from Twitch is running.</param>
/// <param name="ChannelKind">What the channel may add.</param>
/// <param name="CategoryId">The Twitch category every entry carries; null for none.</param>
public sealed record CalendarTwitchSettings(
    bool HasClient,
    bool ChannelChecked,
    bool SignedIn,
    bool SignInProblem,
    bool ScheduleOn,
    bool Removing,
    CalendarTwitchChannelKind ChannelKind = CalendarTwitchChannelKind.Unknown,
    string? CategoryId = null)
{
    /// <summary>
    /// The values read from the settings row: a client id and secret are stored, Check found the channel
    /// and left no problem, the owner is signed in, and no refusal is held against the sign-in.
    /// </summary>
    public static CalendarTwitchSettings Of(Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new CalendarTwitchSettings(
            HasClient: !string.IsNullOrWhiteSpace(settings.TwitchClientId) && settings.TwitchClientSecretEncrypted is not null,
            ChannelChecked: settings.TwitchCheckedAt is not null && settings.TwitchProblem is null,
            SignedIn: settings.TwitchUserTokenEncrypted is not null,
            SignInProblem: settings.TwitchScheduleProblem is not null,
            ScheduleOn: settings.TwitchScheduleOn,
            Removing: settings.TwitchScheduleRemoving,
            ChannelKind: settings.TwitchChannelKind switch
            {
                "affiliate" => CalendarTwitchChannelKind.Affiliate,
                "partner" => CalendarTwitchChannelKind.Partner,
                "none" => CalendarTwitchChannelKind.Neither,
                _ => CalendarTwitchChannelKind.Unknown,
            },
            CategoryId: string.IsNullOrWhiteSpace(settings.TwitchScheduleCategoryId) ? null : settings.TwitchScheduleCategoryId);
    }
}

/// <summary>How an event stands towards the Twitch schedule right now.</summary>
public enum CalendarTwitchWants
{
    /// <summary>Not on Twitch: taken off it when it is there.</summary>
    Nothing,

    /// <summary>On Twitch: made there when it is not yet, and kept in line with the event.</summary>
    There,

    /// <summary>Kept on Twitch while it is there, but nothing new is made: a finished event, or a cancelled one in the day after its date.</summary>
    KeptOnly,
}

/// <summary>
/// What goes to the Twitch schedule, and when (Twitch schedule plan §4.3): one set of rules for the
/// sending loop, the event's default tick, readiness and the tests. Modelled on <see cref="CalendarGoogle"/>.
/// </summary>
public static class CalendarTwitch
{
    /// <summary>How long after its date a cancelled single entry stays on Twitch, marked cancelled.</summary>
    public static readonly TimeSpan KeepCancelledFor = CalendarGoogle.KeepCancelledFor;

    /// <summary>
    /// The channel is linked and checked, and its owner signed in with the schedule scope and has not been
    /// refused since. A refused sign-in counts as not set up until the owner signs in again.
    /// </summary>
    public static bool SetUp(Settings settings) => SetUp(CalendarTwitchSettings.Of(settings));

    /// <summary>Set up, and Keep Twitch schedule updated is on, read from the settings row.</summary>
    public static bool Ready(Settings settings) => Ready(CalendarTwitchSettings.Of(settings));

    /// <summary>Whether a new event starts ticked, read from the settings row.</summary>
    public static bool TicksByDefault(Settings settings, CalendarEvent calendarEvent) =>
        TicksByDefault(CalendarTwitchSettings.Of(settings), calendarEvent);

    /// <inheritdoc cref="SetUp(Settings)"/>
    public static bool SetUp(CalendarTwitchSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.HasClient && settings.ChannelChecked && settings.SignedIn && !settings.SignInProblem;
    }

    /// <summary>Set up, and Keep Twitch schedule updated is on: events are sent.</summary>
    public static bool Ready(CalendarTwitchSettings settings) =>
        SetUp(settings) && settings.ScheduleOn && !settings.Removing;

    /// <summary>Whether an event is for the group's members only, and so never goes: the schedule is public.</summary>
    public static bool MembersOnly(CalendarEvent calendarEvent) => CalendarGoogle.MembersOnly(calendarEvent);

    /// <summary>Whether a new event starts ticked (decision Q3 A): Twitch is set up, and the event is not for members only.</summary>
    public static bool TicksByDefault(CalendarTwitchSettings settings, CalendarEvent calendarEvent) =>
        SetUp(settings) && !MembersOnly(calendarEvent);

    /// <summary>How the event stands towards Twitch at <paramref name="now"/>, from the event and its Twitch tick alone.</summary>
    public static CalendarTwitchWants WantsOf(CalendarEvent calendarEvent, bool publishToTwitch, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);

        if (!publishToTwitch || calendarEvent.DeletedAt is not null || MembersOnly(calendarEvent))
            return CalendarTwitchWants.Nothing;

        return calendarEvent.State switch
        {
            CalendarEventStates.Scheduled or CalendarEventStates.Open => CalendarTwitchWants.There,
            CalendarEventStates.Finished => CalendarTwitchWants.KeptOnly,
            CalendarEventStates.Cancelled when now < KeptUntil(calendarEvent) => CalendarTwitchWants.KeptOnly,
            _ => CalendarTwitchWants.Nothing,
        };
    }

    /// <summary>Whether the event goes to Twitch now: the lane is ready and the event wants to be there.</summary>
    public static bool Wants(CalendarEvent calendarEvent, bool publishToTwitch, CalendarTwitchSettings settings, DateTimeOffset now) =>
        Ready(settings) && WantsOf(calendarEvent, publishToTwitch, now) == CalendarTwitchWants.There;

    /// <summary>Until when a cancelled event stays on Twitch, marked: a day after the date it was cancelled on ends.</summary>
    public static DateTimeOffset KeptUntil(CalendarEvent calendarEvent) => CalendarGoogle.KeptUntil(calendarEvent);
}
