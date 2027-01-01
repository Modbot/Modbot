using Modbot.VRChat;

namespace Modbot.Api.Features.Calendar;

/// <summary>An event as a person fills it in (calendar design §2).</summary>
/// <param name="StartsAt">The first start as wall-clock time in <paramref name="TimeZone"/>: <c>2026-09-20T20:00</c>.</param>
/// <param name="EndsAt">The first end, the same way.</param>
/// <param name="TimeZone">An IANA name, such as <c>Europe/London</c>.</param>
/// <param name="Repeat"><c>none</c>, <c>daily</c>, <c>weekly</c> or <c>monthly</c>.</param>
/// <param name="RepeatDays">For weekly: <c>MO</c> to <c>SU</c>.</param>
/// <param name="RepeatUntil">The last date an occurrence may start on, <c>2026-12-31</c>, or null.</param>
/// <param name="VRChatImageId">
/// The VRChat file id of the picture for VRChat's calendar, as <c>POST /api/calendar/vrchat-picture</c>
/// answered it, or one an older event already has. Null for none.
/// </param>
/// <param name="Draft">Save without publishing anything or opening anything.</param>
/// <param name="VRChatTitle">
/// The title VRChat shows, in place of <paramref name="Title"/>. Empty for the shared title; null
/// keeps what the event has. The same goes for the five fields after it, each for its own site.
/// </param>
/// <param name="VRChatDescription">VRChat's own description, plain text.</param>
/// <param name="DiscordTitle">The title Discord shows, in the server event and the channel post.</param>
/// <param name="DiscordDescription">Discord's own description, in Discord's markdown: <c>[words](https://address)</c> makes a link.</param>
/// <param name="GoogleTitle">The title Google Calendar shows.</param>
/// <param name="GoogleDescription">
/// Google's own description. <c>[words](https://address)</c> and bare web addresses become links;
/// nothing else typed is read as markup.
/// </param>
/// <param name="CoverPictureId">
/// The picture for Discord, as <c>POST /api/calendar/cover</c> answered it: the Discord event's cover
/// and the channel post's picture, in place of <paramref name="ImageUrl"/>. Null for none.
/// </param>
/// <param name="WorldListId">
/// Pick the world from this world list, date by date, instead of <paramref name="WorldId"/>.
/// </param>
/// <param name="InviteHostUserId">The staff account invited first when the instance opens.</param>
/// <param name="InviteStaffUserIds">The staff accounts invited after the host.</param>
/// <param name="InviteListId">
/// The saved list whose people are invited last. Picking or changing it needs See members and See
/// profiles.
/// </param>
/// <param name="AnnounceFirstJoinInDiscord">Post once in the channel post's channel when the first person is in the instance.</param>
/// <param name="AnnounceFirstJoinInVRChat">Post once in the VRChat group's posts when the first person is in the instance.</param>
/// <param name="AnnounceFirstJoinOnBluesky">Reply under the date's Bluesky post when the first person is in the instance.</param>
/// <param name="MentionRoleId">
/// A Discord role the channel post mentions, pinged once per date when the date's post first goes
/// up; null for none. Must be a role in the server that the bot may mention, and never @everyone.
/// </param>
/// <param name="PostColour">
/// The channel post's colour while the date is scheduled, <c>0xRRGGBB</c> as a number from 0 to
/// 16777215; null for Modbot's violet. Open, finished and cancelled dates keep green, dark and red.
/// </param>
/// <param name="RepeatEvery">
/// How many days, weeks or months apart the repeat falls, 1 to 52: 2 with <c>weekly</c> is every
/// other week. Null is 1.
/// </param>
/// <param name="RepeatTimes">
/// Stop after this many dates, the first included, 1 to 500; null for no count. Not together with
/// <paramref name="RepeatUntil"/>.
/// </param>
/// <param name="Featured">Ask VRChat to show the event as featured. Null keeps what the event has.</param>
/// <param name="CategoryIds">
/// The categories admins made in Modbot (<c>GET /api/calendar/categories</c>) that the event
/// carries, any number. Null keeps what the event has; empty takes them all off. These are Modbot's
/// own and VRChat never hears of them; <paramref name="Category"/> stays VRChat's.
/// </param>
/// <param name="PublishToGoogle">
/// Send the event to the Google calendar in Settings. Null keeps what the event has; for a new event,
/// null ticks it when Google Calendar is set up and the event is visible to everyone. An event only
/// the group's members see never goes, ticked or not.
/// </param>
/// <param name="GoogleColour">
/// The event's colour on Google Calendar, as Google's own id (<c>"1"</c> to <c>"11"</c>, the ones in Google's
/// event colours list). An empty text says the calendar's own colour; null keeps what the event has.
/// </param>
/// <param name="GoogleShowAs">
/// <c>busy</c> or <c>free</c>: whether the event makes the calendar's owner busy on Google Calendar. Null keeps what the
/// event has; a new event starts with free.
/// </param>
/// <param name="AgreedToDrop">
/// Save even when dates changed on their own (cancelled, or given their own times or words) cannot follow the series to its
/// new times and are lost. Without it such a save is refused with 409 and droppedDates, and nothing is saved.
/// </param>
/// <param name="PublishToBluesky">
/// Post each date of the event on the Bluesky account in Settings. Null keeps what the event has;
/// a new event starts with it off.
/// </param>
/// <param name="BlueskyTitle">The title Bluesky's post opens with, in place of <paramref name="Title"/>.</param>
/// <param name="BlueskyDescription">Bluesky's own description, plain text, 300 characters at most.</param>
/// <param name="BlueskyPostBeforeMinutes">
/// How long before a date starts its Bluesky reminder goes: 0, 60, 1440, 4320 or 10080. Null keeps what the
/// event has.
/// </param>
/// <param name="BlueskyAnnounce">
/// Whether each date gets a Bluesky post as soon as it is live. Null keeps what the event has; a new event
/// starts with it on.
/// </param>
/// <param name="BlueskyPictures">
/// The pictures of Bluesky's post, up to 4, first first, each a picture as <c>POST /api/calendar/cover</c>
/// answered it with its alt text. An empty list says no picture; null keeps what the event has, which for
/// an event never given a list is the cover alone.
/// </param>
/// <param name="BlueskyVideo">
/// The video of Bluesky's post, a kept file or a link with its alt text, instead of pictures: sent with
/// pictures it is refused. An object with neither a file nor a link takes the video away; null keeps what the event has.
/// </param>
/// <param name="BlueskyGif">
/// The GIF of Bluesky's post, a Klipy address with its alt text, instead of pictures or a video: sent with either it
/// is refused. An object with no address takes the GIF away; null keeps what the event has.
/// </param>
/// <param name="BlueskyWhoCanReply">
/// Who may reply to Bluesky's post: <c>anyone</c>, <c>nobody</c>, or any of <c>followers</c>, <c>following</c>
/// and <c>mentioned</c>. Null keeps what the event has; a new event starts with anyone.
/// </param>
/// <param name="BlueskyQuotesOff">Quote posts of Bluesky's post are not allowed. Null keeps what the event has; a new event allows them.</param>
/// <param name="BlueskyLanguages">The languages Bluesky's post is written in, up to 3 codes such as <c>en</c>. Null keeps what the event has; an empty list says none.</param>
/// <param name="Version">
/// Changing an event: the version the event had when the form was opened. A different one refuses the save
/// (409), because the event changed since. Null saves without the check. Ignored for a new event.
/// </param>
/// <param name="PublishToTwitch">
/// Put the event on the Twitch schedule of the channel in Settings. Null keeps what the event has; for a new
/// event, null ticks it when Twitch is set up and the event is visible to everyone. An event only the group's
/// members see never goes, ticked or not.
/// </param>
public sealed record CalendarEventRequest(
    string Title,
    string? Description,
    string StartsAt,
    string EndsAt,
    string TimeZone,
    string? Repeat,
    IReadOnlyList<string>? RepeatDays,
    string? RepeatUntil,
    string? WorldId,
    string? AccessType,
    string? Region,
    string? ImageUrl,
    string? VRChatImageId,
    string? Category,
    IReadOnlyList<string>? Languages,
    IReadOnlyList<string>? Platforms,
    IReadOnlyList<string>? Tags,
    string? Visibility,
    bool NotifyMembers,
    bool PublishToVRChat,
    bool PublishToDiscord,
    bool PostToChannel,
    string? ChannelId,
    bool AutoOpen,
    int? OpenMinutesBefore,
    bool Draft,
    Guid? WorldListId = null,
    Guid? InviteHostUserId = null,
    IReadOnlyList<Guid>? InviteStaffUserIds = null,
    Guid? InviteListId = null,
    bool AnnounceFirstJoinInDiscord = false,
    bool AnnounceFirstJoinInVRChat = false,
    string? MentionRoleId = null,
    int? RepeatEvery = null,
    int? RepeatTimes = null,
    bool? Featured = null,
    Guid? CoverPictureId = null,
    bool? PublishToGoogle = null,
    string? VRChatTitle = null,
    string? VRChatDescription = null,
    string? DiscordTitle = null,
    string? DiscordDescription = null,
    string? GoogleTitle = null,
    string? GoogleDescription = null,
    IReadOnlyList<Guid>? CategoryIds = null,
    bool? PublishToBluesky = null,
    string? BlueskyTitle = null,
    string? BlueskyDescription = null,
    int? BlueskyPostBeforeMinutes = null,
    bool AnnounceFirstJoinOnBluesky = false,
    int? PostColour = null,
    IReadOnlyList<CalendarBlueskyPicture>? BlueskyPictures = null,
    IReadOnlyList<string>? BlueskyWhoCanReply = null,
    bool? BlueskyQuotesOff = null,
    IReadOnlyList<string>? BlueskyLanguages = null,
    CalendarBlueskyVideoChoice? BlueskyVideo = null,
    CalendarBlueskyGifChoice? BlueskyGif = null,
    string? GoogleColour = null,
    string? GoogleShowAs = null,
    bool AgreedToDrop = false,
    int? Version = null,
    bool? PublishToTwitch = null,
    bool? BlueskyAnnounce = null);

/// <summary>
/// Why a calendar event was not changed (409). Only the refusal for dates that would be lost also has
/// <paramref name="DroppedDates"/>; send the same request again with <c>agreedToDrop</c> true to save anyway.
/// </summary>
/// <param name="Error">What is wrong, in a sentence.</param>
/// <param name="DroppedDates">
/// The dates changed on their own (cancelled, or given their own times, words or values) that the new times
/// cannot keep, each with its planned start before the change. Null for any other refusal.
/// </param>
public sealed record CalendarConflict(string Error, IReadOnlyList<Modbot.Core.Calendar.DroppedDate>? DroppedDates = null);

/// <summary>
/// The GIF of an event's Bluesky post: its address on Klipy's media host as Klipy gave it, and its alt text.
/// An empty address, in a request, takes the GIF away.
/// </summary>
/// <param name="Url">The GIF's address, on <c>static.klipy.com</c> over https. Anything else is refused.</param>
/// <param name="Alt">The GIF's description for people who cannot see it. Blank says the post's title.</param>
public sealed record CalendarBlueskyGifChoice(string? Url = null, string? Alt = null);

/// <summary>
/// The video of an event's Bluesky post: a kept file or a link, and its alt text. Exactly one of
/// <paramref name="VideoId"/> and <paramref name="Url"/> is set; neither, in a request, takes the video away.
/// </summary>
/// <param name="VideoId">A file kept by Modbot, as <c>POST /api/calendar/bluesky-video</c> answered it.</param>
/// <param name="Url">An https link Modbot fetches the video from as the post goes out.</param>
/// <param name="Alt">The video's description for people who cannot see it. Blank says the post's title.</param>
public sealed record CalendarBlueskyVideoChoice(Guid? VideoId = null, string? Url = null, string? Alt = null);

/// <summary>The key the form's GIF button searches Klipy with.</summary>
/// <param name="Key">Klipy's app key, or null when none is set: the form then has no GIF button.</param>
public sealed record CalendarGifKeyView(string? Key);

/// <summary>One picture of an event's Bluesky post: a kept picture and its alt text.</summary>
/// <param name="PictureId">The picture, as <c>POST /api/calendar/cover</c> answered it.</param>
/// <param name="Alt">The picture's description for people who cannot see it. Blank says the post's title.</param>
public sealed record CalendarBlueskyPicture(Guid PictureId, string Alt);

/// <summary>A category made in Modbot, by the id an event holds it by.</summary>
public sealed record CalendarCategoryView(Guid Id, string Name);

/// <summary>A category as a person saves it.</summary>
/// <param name="BlueskyTag">
/// The tag Bluesky posts of events with this category end with, with or without the <c>#</c>. Empty
/// is none. The tag the name makes counts as no choice at all, so a rename changes it. Null keeps what
/// the category has (a new category: the name's).
/// </param>
public sealed record CalendarCategoryRequest(string Name, string? BlueskyTag = null);

/// <param name="UsedBy">Events, not deleted, that carry it.</param>
/// <param name="BlueskyTag">The tag Bluesky posts end with, without the <c>#</c>. Empty for none.</param>
/// <param name="BlueskyTagIsOwn">The tag was set on the category rather than made from its name.</param>
public sealed record CalendarCategoryDetailView(Guid Id, string Name, int UsedBy, string BlueskyTag = "", bool BlueskyTagIsOwn = false);

/// <param name="CanManage">The account may make, rename and delete categories.</param>
public sealed record CalendarCategoriesView(IReadOnlyList<CalendarCategoryDetailView> Categories, bool CanManage);

/// <summary>How far the current time's invites have got (calendar auto-invite design §10).</summary>
/// <param name="Total">Everybody on the queue who was not skipped: the M in "Invited N of M".</param>
/// <param name="Invited">VRChat invites and Discord messages that went out: the N.</param>
/// <param name="Skipped">Banned, or already in the instance. Not in <paramref name="Total"/>.</param>
/// <param name="NotAsked">Did not ask for event invites, so nothing was sent. In <paramref name="Total"/>.</param>
public sealed record CalendarInvitesView(
    int Total,
    int Invited,
    int VRChat,
    int Discord,
    int CouldNotReach,
    int NoWay,
    int Waiting,
    int Stopped,
    int Skipped,
    int NotAsked = 0);

/// <summary>A staff account an event can invite.</summary>
public sealed record CalendarStaffChoice(Guid Id, string Name, bool HasVRChat, bool HasDiscord);

/// <summary>A saved list an event can invite.</summary>
public sealed record CalendarListChoice(Guid Id, string Name);

/// <param name="Lists">Null without See members and See profiles: picking a list needs both.</param>
public sealed record CalendarInviteChoicesView(
    IReadOnlyList<CalendarStaffChoice> Staff,
    IReadOnlyList<CalendarListChoice>? Lists);

/// <summary>One place an event is published, and how that went.</summary>
/// <param name="Place">
/// <c>vrchat</c>, <c>discordEvent</c>, <c>channelPost</c>, <c>cancelPost</c> or <c>googleCalendar</c>; the Bluesky
/// lines are <c>blueskyAnnouncement</c>, <c>bluesky</c> (the reminder) and <c>blueskyCancelled</c>.
/// </param>
/// <param name="State">
/// <c>waiting</c> (being sent: waiting for edits to settle, for its turn, or for a rate limit),
/// <c>published</c>, <c>failed</c> or <c>removed</c>; a Bluesky announcement that was not sent for being too
/// close to the start is <c>skipped</c>, with the reason in <paramref name="Note"/>.
/// </param>
/// <param name="MissingGroupPermission">
/// Set when Modbot's VRChat account lacks a group permission the last write needed: VRChat refused
/// for it, or Modbot found it missing before sending.
/// </param>
/// <param name="CanTryAgain">
/// The place failed, and <c>POST /api/calendar/events/{id}/{place}/try-again</c> sends it again
/// without an edit. Changed 2026-10-02: until then only a VRChat create that got no answer and was
/// not on VRChat's calendar had it.
/// </param>
/// <param name="Problems">
/// VRChat's calendar only: Modbot sent nothing, because of what it found before sending. Every
/// problem, one sentence each, in order; a missing permission is in
/// <paramref name="MissingGroupPermission"/> instead, shown before them. Null when the failure was
/// VRChat's own answer (added 2026-10-02).
/// </param>
/// <param name="Link">
/// Google Calendar only, while it is published: the event's own address on Google, as Google gave
/// it. Null for every other place, and before Google has answered a write (Google Calendar design
/// step 3, 2026-10-03).
/// </param>
/// <param name="Note">
/// Google Calendar: the one short line about the last time Google and Modbot differed ("Took in
/// a new title from Google", "Replaced a change made on Google"). Null when nothing has (Google
/// Calendar read-back, 2026-12-06). VRChat, while published: the line about what was not sent
/// ("Picture not found on VRChat", "VRChat can't change an event that has started", 2026-12-31).
/// Bluesky, while skipped: why the announcement was not sent ("Too close to the start.").
/// </param>
/// <param name="SendAt">Bluesky only, while it waits: when its post goes.</param>
public sealed record CalendarPlaceView(
    string Place,
    string State,
    string? Error,
    DateTimeOffset? ErrorAt,
    DateTimeOffset UpdatedAt,
    MissingGroupPermission? MissingGroupPermission = null,
    bool CanTryAgain = false,
    IReadOnlyList<string>? Problems = null,
    string? Link = null,
    string? Note = null,
    DateTimeOffset? SendAt = null);

/// <param name="PlannedStartsAt">
/// One date of a repeating event, by its planned start, whose own VRChat or Google write failed.
/// Left out for the place itself.
/// </param>
public sealed record CalendarTryAgainRequest(DateTimeOffset? PlannedStartsAt);

/// <summary>The instance Modbot opened, or tried to, for the current occurrence.</summary>
/// <param name="InstanceId">The instance in <c>vrchat_instance</c>, for the instance popup.</param>
/// <param name="FirstJoinDiscordPostError">What Discord said when the post for the first person was refused.</param>
/// <param name="FirstJoinVRChatPostError">What VRChat said when the group post for the first person was refused.</param>
/// <param name="FirstJoinBlueskyPostError">Why the Bluesky reply for the first person was not made, or what Bluesky said when it refused it.</param>
/// <param name="Checking">
/// VRChat gave no clear answer to the attempt, and Modbot is looking for an instance it may have
/// made. Open now is refused meanwhile.
/// </param>
/// <param name="InstanceMade">VRChat made the instance, whether or not Modbot has it on record yet.</param>
public sealed record CalendarOpeningView(
    DateTimeOffset OccurrenceStartsAt,
    DateTimeOffset AttemptedAt,
    Guid? InstanceId,
    string? JoinLink,
    bool Closed,
    string? Error,
    string? FirstJoinDiscordPostError = null,
    string? FirstJoinVRChatPostError = null,
    bool Checking = false,
    bool InstanceMade = false,
    string? FirstJoinBlueskyPostError = null);

/// <summary>One date of an event.</summary>
/// <param name="PlannedStartsAt">
/// When the event's repeat says this date starts. The same as <paramref name="StartsAt"/> unless it
/// was moved on its own; what a change to this one date names it by.
/// </param>
/// <param name="Title">The date's own title, when it was given one.</param>
/// <param name="Description">The date's own description, when it was given one.</param>
/// <param name="VRChatError">What VRChat said when it refused this date's own change.</param>
/// <param name="GoogleError">What Google said when it refused this date's own change.</param>
/// <param name="VRChatNote">
/// The line for a date of its own change that was not sent, or went without its picture: not a failure
/// ("VRChat can't change an event that has started", 2026-12-31).
/// </param>
/// <param name="Values">
/// What the event says on this date, in the series form's own shape, for the form of this one date. Only on a
/// date that keeps values of its own, or when the date is asked for by itself. The repeat, the time zone, notifying
/// members, the draft switch, the five publish-to switches and the Modbot categories are the series': a date
/// cannot differ in them.
/// </param>
public sealed record CalendarOccurrenceView(
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    DateTimeOffset PlannedStartsAt,
    string? Title = null,
    string? Description = null,
    string? VRChatError = null,
    string? GoogleError = null,
    CalendarEventRequest? Values = null,
    string? VRChatNote = null);

/// <summary>A change to one date of a repeating event (calendar design §2.2).</summary>
/// <param name="PlannedStartsAt">The date, as its occurrence's <c>plannedStartsAt</c> names it.</param>
/// <param name="StartsAt">When that date starts now.</param>
/// <param name="EndsAt">When that date ends now.</param>
/// <param name="Title">Its own title. Empty, or the event's own, keeps the event's.</param>
/// <param name="Description">Its own description. Empty, or the event's own, keeps the event's.</param>
/// <param name="Values">
/// Everything else the series form can say, for this date only. Left out, the date's own values stay as they
/// are. Sent, it is the whole form of the date: a field that says what the series says follows the series, so a
/// later edit of the series reaches it. The request's own title, description and times are the date's; its
/// repeat, time zone, notify, draft, publish-to switches, categories and world list are ignored, because a date
/// cannot differ in them. A world typed here that is not the series' current pick is this date's own.
/// </param>
public sealed record CalendarDateRequest(
    DateTimeOffset PlannedStartsAt,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string? Title,
    string? Description,
    CalendarEventRequest? Values = null);

/// <param name="PlannedStartsAt">The date to cancel, as its occurrence's <c>plannedStartsAt</c> names it.</param>
/// <param name="PostInChannel">
/// Also post in the event's channel that this date is cancelled, once, as a whole-event cancel can.
/// </param>
public sealed record CalendarDateCancelRequest(DateTimeOffset PlannedStartsAt, bool PostInChannel = false);

/// <summary>Bring back one cancelled date of a repeating event.</summary>
/// <param name="PlannedStartsAt">The date as the repeat plans it.</param>
public sealed record CalendarDateBringBackRequest(DateTimeOffset PlannedStartsAt);

/// <summary>A picture uploaded to VRChat for an event's VRChat calendar entry.</summary>
/// <param name="FileId">The <c>file_…</c> id VRChat gave it, to save as the event's <c>vrChatImageId</c>.</param>
public sealed record CalendarVRChatPictureView(string FileId);

/// <summary>A picture cropped for Discord and kept by Modbot.</summary>
/// <param name="CoverId">Save it as the event's <c>coverPictureId</c>.</param>
public sealed record CalendarCoverView(Guid CoverId);

/// <summary>Covers an event uses that Bluesky has no copy of and could not be sent as they are.</summary>
/// <param name="CoverIds">At most 20, newest first.</param>
public sealed record CalendarCoversNeedingCopyView(IReadOnlyList<Guid> CoverIds);

/// <summary>A picture link to fetch for the form's crop box.</summary>
/// <param name="Url">An https link: a picture, a page with a picture, or a VRChat file link.</param>
public sealed record CalendarPictureLinkRequest(string? Url);

/// <param name="StartsAtLocal">The first start as wall-clock time in the event's zone, for the form.</param>
/// <param name="Occurrences">The occurrences inside the range asked for.</param>
/// <param name="MadeOnVRChat">Made on VRChat (on vrchat.com or in the game) and read in by Modbot.</param>
/// <param name="CancelledAt">When it was cancelled; its times after that never ran. Null when it was not.</param>
/// <param name="WorldId">The world; for an event that picks from a list, the one picked for the current date.</param>
/// <param name="WorldImageUrl">The world's full-size picture, which the form draws the platform icons into when the event has none of its own; null until Modbot has read it.</param>
/// <param name="WorldPlatforms">The platforms the world has a build for, in VRChat's words; null until Modbot has read them.</param>
/// <param name="WorldListId">The world list the world is picked from, or null.</param>
/// <param name="WorldListName">That list's name.</param>
/// <param name="WorldListEmpty">The list has no worlds, so there is nothing to pick from.</param>
/// <param name="CancelledDates">Dates of a repeating event cancelled on their own, inside the range asked for, at their planned times.</param>
/// <param name="InviteListName">The invite list's name, or null when it has none or the list is gone.</param>
/// <param name="Invites">How far the current time's invites have got; null before any were queued.</param>
/// <param name="RepeatEvery">How many days, weeks or months apart the repeat falls; 1 for every one.</param>
/// <param name="RepeatTimes">How many dates the repeat has before it stops, or null.</param>
/// <param name="Featured">Whether VRChat is asked to show the event as featured.</param>
/// <param name="Categories">The categories made in Modbot that the event carries, by name; none for an event with none.</param>
/// <param name="PublishToGoogle">Whether the event is ticked for the Google calendar in Settings.</param>
/// <param name="GoogleColour">The event's colour on Google Calendar as Google's id; null for the calendar's own.</param>
/// <param name="GoogleShowAs"><c>busy</c> or <c>free</c> on Google Calendar.</param>
/// <param name="PublishToTwitch">Whether the event is ticked for the Twitch schedule of the channel in Settings.</param>
/// <param name="PublishToBluesky">Whether each date of the event gets its own post on Bluesky.</param>
/// <param name="BlueskyPostBeforeMinutes">How long before a date starts its Bluesky reminder goes; 0 for none.</param>
/// <param name="BlueskyAnnounce">Whether each date gets a Bluesky post as soon as it is live.</param>
/// <param name="PostColour">The channel post's colour while a date is scheduled, <c>0xRRGGBB</c>; null for Modbot's violet.</param>
/// <param name="BlueskyPictures">The pictures of Bluesky's post, first first; null when the post goes with the cover alone.</param>
/// <param name="BlueskyVideo">The video of Bluesky's post, a kept file or a link; null for none.</param>
/// <param name="BlueskyGif">The GIF of Bluesky's post, a Klipy address; null for none.</param>
/// <param name="BlueskyWhoCanReply">Who may reply to Bluesky's post: <c>anyone</c>, <c>nobody</c>, or any of <c>followers</c>, <c>following</c>, <c>mentioned</c>.</param>
/// <param name="BlueskyQuotesOff">Quote posts of Bluesky's post are not allowed.</param>
/// <param name="BlueskyLanguages">The languages Bluesky's post is written in; empty for none.</param>
/// <param name="VRChatRoleIds">
/// The group roles VRChat shows the event to, kept as VRChat said them for an event read in from
/// VRChat; null or empty for everyone it is visible to. An event narrowed to roles is for members
/// only, and never goes to Google Calendar.
/// </param>
public sealed record CalendarEventView(
    Guid Id,
    string Title,
    string Description,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string StartsAtLocal,
    string EndsAtLocal,
    string TimeZone,
    string Repeat,
    IReadOnlyList<string> RepeatDays,
    string? RepeatUntil,
    string? WorldId,
    string? WorldName,
    string? WorldThumbnailUrl,
    string? WorldImageUrl,
    IReadOnlyList<string>? WorldPlatforms,
    string AccessType,
    string Region,
    string? ImageUrl,
    string? VRChatImageId,
    string Category,
    IReadOnlyList<string> Languages,
    IReadOnlyList<string> Platforms,
    IReadOnlyList<string> Tags,
    string Visibility,
    bool NotifyMembers,
    bool PublishToVRChat,
    bool PublishToDiscord,
    bool PostToChannel,
    string? ChannelId,
    bool AutoOpen,
    int OpenMinutesBefore,
    string State,
    DateTimeOffset? OccurrenceStartsAt,
    DateTimeOffset? OccurrenceEndsAt,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool MadeOnVRChat,
    IReadOnlyList<CalendarPlaceView> Places,
    CalendarOpeningView? Opening,
    IReadOnlyList<CalendarOccurrenceView> Occurrences,
    DateTimeOffset? CancelledAt = null,
    Guid? WorldListId = null,
    string? WorldListName = null,
    bool WorldListEmpty = false,
    IReadOnlyList<CalendarOccurrenceView>? CancelledDates = null,
    Guid? InviteHostUserId = null,
    IReadOnlyList<Guid>? InviteStaffUserIds = null,
    Guid? InviteListId = null,
    string? InviteListName = null,
    bool AnnounceFirstJoinInDiscord = false,
    CalendarInvitesView? Invites = null,
    bool AnnounceFirstJoinInVRChat = false,
    string? MentionRoleId = null,
    int RepeatEvery = 1,
    int? RepeatTimes = null,
    bool Featured = false,
    Guid? CoverPictureId = null,
    bool PublishToGoogle = false,
    IReadOnlyList<string>? VRChatRoleIds = null,
    IReadOnlyList<CalendarTwitchStreamView>? TwitchStreams = null,
    string? VRChatTitle = null,
    string? VRChatDescription = null,
    string? DiscordTitle = null,
    string? DiscordDescription = null,
    string? GoogleTitle = null,
    string? GoogleDescription = null,
    IReadOnlyList<CalendarCategoryView>? Categories = null,
    bool PublishToBluesky = false,
    int BlueskyPostBeforeMinutes = 60,
    string? BlueskyTitle = null,
    string? BlueskyDescription = null,
    bool AnnounceFirstJoinOnBluesky = false,
    int? PostColour = null,
    IReadOnlyList<CalendarBlueskyPicture>? BlueskyPictures = null,
    IReadOnlyList<string>? BlueskyWhoCanReply = null,
    bool BlueskyQuotesOff = false,
    IReadOnlyList<string>? BlueskyLanguages = null,
    CalendarBlueskyVideoChoice? BlueskyVideo = null,
    CalendarBlueskyGifChoice? BlueskyGif = null,
    string? GoogleColour = null,
    string GoogleShowAs = "free",
    bool PublishToTwitch = false,
    bool BlueskyAnnounce = true);

/// <summary>A time the channel streamed on Twitch while this event was on (Twitch design, step 3).</summary>
/// <param name="Id">Twitch's stream id. Opaque.</param>
/// <param name="Link">The channel's page on Twitch, or null when no channel is set.</param>
public sealed record CalendarTwitchStreamView(
    string Id,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    string? Title,
    string? Link);

/// <param name="Categories">VRChat's category words.</param>
/// <param name="Platforms">VRChat's platform words.</param>
/// <param name="CanSeeResults">
/// True with See analytics as well: what each time an event ran did, and Past events.
/// </param>
/// <param name="Ready">Which places are set up, so a ticked place that is not can say so.</param>
/// <param name="VRChatPlus">Whether Modbot's VRChat account has VRChat+; null until it has been read.</param>
public sealed record CalendarView(
    IReadOnlyList<CalendarEventView> Events,
    bool CanManage,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> Platforms,
    DateTimeOffset Now,
    bool CanSeeResults = false,
    CalendarReadyView? Ready = null,
    bool PictureUploads = false,
    bool? VRChatPlus = null);

/// <summary>Whether the places an event can go are set up (calendar design §14.3).</summary>
/// <param name="VRChat">
/// The VRChat calendar and opening the instance: a managed group is chosen and Modbot has a VRChat
/// account to sign in as.
/// </param>
/// <param name="Discord">
/// The Discord event and the channel post: a server id is set and the bot is connected.
/// </param>
/// <param name="Google">
/// Google Calendar: a key and a calendar are saved, the last Check passed and found Modbot may change
/// events, and Sending is on (Google Calendar design §3.8).
/// </param>
/// <param name="EventsChannelId">
/// The server-wide Events channel a new event starts with, or null when none is picked.
/// </param>
public sealed record CalendarReadyView(bool VRChat, bool Discord, bool Google = false, bool Bluesky = false, bool Twitch = false, string? EventsChannelId = null);

/// <param name="PostInChannel">
/// Post a short message in the event's channel that it is cancelled. Needs a channel on the event.
/// Posted once, by the calendar's Discord loop.
/// </param>
public sealed record CalendarCancelRequest(bool PostInChannel);

/// <summary>An event as the form holds it, to be drawn the way each place would show it.</summary>
/// <param name="EventId">The event being edited, or null for a new one.</param>
/// <param name="BlueskyPost">
/// Which Bluesky post to draw: <see cref="CalendarPreviews.AnnouncementPost"/> or <see cref="CalendarPreviews.ReminderPost"/>.
/// Null draws the reminder.
/// </param>
public sealed record CalendarPreviewRequest(Guid? EventId, CalendarEventRequest Event, string? BlueskyPost = null);

/// <summary>
/// The event the way each place would show it, drawn by the code that sends it (calendar design
/// §14.2). Every place is drawn whether or not it is ticked; the form shows the ticked ones.
/// </summary>
/// <param name="DiscordEvent">The Discord server event. Null on a server without the Discord bot built in.</param>
/// <param name="ChannelPost">The card in the channel. Null on a server without the Discord bot built in.</param>
/// <param name="VRChat">What VRChat's calendar is sent.</param>
/// <param name="Feed">What a phone or desktop calendar reads from the calendar feed.</param>
/// <param name="Google">What the Google calendar in Settings is sent (added 2026-10-03).</param>
/// <param name="Bluesky">The Bluesky post for the event's current date (added 2026-10-14): the announcement or the reminder, as the request asked.</param>
public sealed record CalendarPreviewView(
    Modbot.Core.Calendar.CalendarDiscordEventPreview? DiscordEvent,
    Modbot.Core.Calendar.CalendarChannelPostPreview? ChannelPost,
    CalendarVRChatPreviewView VRChat,
    CalendarFeedPreviewView Feed,
    CalendarGooglePreviewView? Google = null,
    Modbot.Api.Features.Posts.BlueskyPostPreview? Bluesky = null);

/// <summary>
/// What the Google calendar is sent for the event, read out of the body the Google loop sends
/// (<c>CalendarGoogleBody</c>; Google Calendar design §3.8).
/// </summary>
/// <param name="CalendarName">The calendar's name as Check found it, or its id; null before one is saved.</param>
/// <param name="Title">The title, with "Cancelled: " in front for a cancelled event.</param>
/// <param name="Description">
/// The description as Google shows it, then the world's name and page; null for none. Google is sent
/// it with <c>&lt;</c>, <c>&gt;</c> and <c>&amp;</c> escaped, since it reads a description as HTML.
/// </param>
/// <param name="Location">The world's name, its id when Modbot has no name, or <c>VRChat</c>.</param>
/// <param name="StartsAt">The first start.</param>
/// <param name="EndsAt">The first end.</param>
/// <param name="TimeZone">The IANA zone Google shows the times and counts the repeat in.</param>
/// <param name="Repeat">The repeat Google is sent, or null for an event that does not repeat.</param>
/// <param name="Private">
/// Only the people the calendar is shared with see the event: Check found the calendar is not
/// public, or shows only free or busy, or the event itself is sent as private.
/// </param>
/// <param name="Colour">The event's colour as Google's id (<c>"1"</c> to <c>"11"</c>); null for the calendar's own.</param>
/// <param name="ShowAs"><c>busy</c> or <c>free</c>.</param>
public sealed record CalendarGooglePreviewView(
    string? CalendarName,
    string Title,
    string? Description,
    string Location,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string TimeZone,
    CalendarGoogleRepeatView? Repeat,
    bool Private,
    string? Colour = null,
    string ShowAs = "free");

/// <summary>The repeat line Google is sent (<c>RRULE</c>), in its parts.</summary>
/// <param name="Frequency"><c>daily</c>, <c>weekly</c> or <c>monthly</c>.</param>
/// <param name="Every">How many days, weeks or months apart.</param>
/// <param name="Days">For weekly, the days: <c>MO</c> to <c>SU</c>.</param>
/// <param name="Until">The last day a date may start on, in the event's zone (<c>yyyy-MM-dd</c>); null for none.</param>
/// <param name="Times">How many dates the repeat has; null for no count.</param>
public sealed record CalendarGoogleRepeatView(
    string Frequency,
    int Every,
    IReadOnlyList<string> Days,
    string? Until,
    int? Times);

/// <summary>What VRChat's calendar is sent, in VRChat's own words for each field.</summary>
/// <param name="Update">True when the event is on VRChat already, so the next write is an update.</param>
/// <param name="Category">VRChat's category word.</param>
/// <param name="Visibility"><c>group</c> or <c>public</c>.</param>
/// <param name="Platforms">VRChat's platform words.</param>
/// <param name="ImageId">The VRChat file id for the picture, when one was given.</param>
/// <param name="Repeat">The repeat VRChat is sent, or null for an event that does not repeat.</param>
/// <param name="Notify">Whether VRChat is asked to notify the group's members. Only a first create can.</param>
/// <param name="Featured">Whether VRChat is asked to show the event as featured.</param>
public sealed record CalendarVRChatPreviewView(
    bool Update,
    string Title,
    string Description,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string? Category,
    string? Visibility,
    IReadOnlyList<string> Languages,
    IReadOnlyList<string> Platforms,
    IReadOnlyList<string> Tags,
    string? ImageId,
    CalendarVRChatRepeatView? Repeat,
    bool Notify,
    bool Featured = false);

/// <param name="Frequency">VRChat's word: <c>daily</c>, <c>weekly</c> or <c>monthly</c>.</param>
/// <param name="Days">For weekly, VRChat's day names.</param>
/// <param name="Until">The last day, as VRChat is sent it, or null.</param>
/// <param name="TimeZone">The time zone the repeat is counted in.</param>
/// <param name="Every">How many days, weeks or months apart, as VRChat's <c>interval</c>.</param>
/// <param name="Times">
/// How many times, as VRChat's "after N times" is sent: counted from where the series sent starts,
/// so the dates already past are not in it. Null when it has no count.
/// </param>
public sealed record CalendarVRChatRepeatView(
    string Frequency,
    IReadOnlyList<string> Days,
    string? Until,
    string? TimeZone,
    int Every = 1,
    int? Times = null);

/// <summary>What a calendar program reads from the feed for this event.</summary>
/// <param name="CalendarName">The name the feed gives the calendar: the group's.</param>
/// <param name="Notes">The description, or null.</param>
/// <param name="Location">The world's name, or its id when Modbot has no name; null without a world.</param>
/// <param name="StartsAt">The first start.</param>
/// <param name="EndsAt">The first end.</param>
/// <param name="Repeat">The repeat rule as the feed writes it (<c>RRULE</c>), or null.</param>
public sealed record CalendarFeedPreviewView(
    string CalendarName,
    string Title,
    string? Notes,
    string? Location,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string TimeZone,
    string? Repeat);

public sealed record CalendarWorldView(string WorldId, string? Name, string? ThumbnailUrl);

/// <param name="InstanceId">The instance whose people count is used: the one the instance popup is open on.</param>
/// <param name="Instead">The world on screen, to put back and pick the one after it in its place (Pick another).</param>
public sealed record NextGameRequest(Guid? InstanceId, string? Instead);

/// <summary>A world picked as the next game, with what the page shows of it.</summary>
public sealed record NextGameWorldView(
    string WorldId,
    string? Name,
    string? ThumbnailUrl,
    int? MinPlayers,
    int? MaxPlayers,
    DateTimeOffset PickedAt);

/// <summary>Next game during an event that picks from a world list (world lists design §6).</summary>
/// <param name="InstanceId">The event's instance whose people were counted; null when there is none.</param>
/// <param name="People">How many people are in it now; null when unknown, and then players are ignored.</param>
/// <param name="PeopleUnsure">The count came from <c>n_users</c>, shown as "8?".</param>
/// <param name="Game">The world picked last as the next game, still standing; null before the first.</param>
/// <param name="NoneFits">Nothing in the list fits the people now: the answer to a pick that picked nothing.</param>
/// <param name="CanPick">The account may press Next game and Pick another.</param>
public sealed record NextGameView(
    Guid EventId,
    string EventTitle,
    Guid ListId,
    string ListName,
    Guid? InstanceId,
    int? People,
    bool PeopleUnsure,
    NextGameWorldView? Game,
    bool NoneFits,
    bool CanPick);

/// <param name="From">The start of the range the page shows. Left out with <paramref name="Upcoming"/>.</param>
/// <param name="To">The end of the range the page shows.</param>
/// <param name="Upcoming">Read what the next event needs instead of a range: this month, and the next when nothing is left in this one.</param>
/// <param name="Refresh">Ask VRChat again even for a month read in the last five minutes.</param>
public sealed record CalendarVRChatReadRequest(DateTimeOffset? From, DateTimeOffset? To, bool Upcoming, bool Refresh);

/// <param name="Outcome"><c>read</c>, <c>remembered</c>, <c>notConfigured</c>, <c>waiting</c> or <c>failed</c>.</param>
/// <param name="Error">What went wrong, in VRChat's words when it gave any.</param>
public sealed record CalendarVRChatReadView(string Outcome, string? Error);

/// <param name="Path">The feed's path on this server, always known.</param>
/// <param name="Url">The whole address, when the public address is set.</param>
public sealed record CalendarFeedView(string? Path, string? Url);

/// <summary>The public feed's switch and address (calendar design §6.1).</summary>
/// <param name="On">Whether the public feed answers. Off, its address answers 404.</param>
/// <param name="Path">The public feed's path on this server, always known.</param>
/// <param name="Url">The whole address, when the public address is set.</param>
public sealed record PublicCalendarFeedView(bool On, string Path, string? Url);

/// <param name="On">Turn the public feed on or off.</param>
public sealed record SetPublicCalendarFeedRequest(bool On);

/// <summary>The event alert settings (event alerts design §3).</summary>
/// <param name="On">Whether members are told before an event. Off, nothing is queued or sent.</param>
/// <param name="DirectMessage">Whether an alert may go as a direct message.</param>
/// <param name="Ping">Whether an alert may go as a ping in <paramref name="ChannelId"/>.</param>
/// <param name="ChannelId">The Discord channel the ping is posted in; null for none.</param>
/// <param name="MinutesBefore">How long before the start an alert goes: 5 to 1,440.</param>
public sealed record EventAlertSettingsView(bool On, bool DirectMessage, bool Ping, string? ChannelId, int MinutesBefore);

/// <param name="On">Turn alerts on or off.</param>
/// <param name="DirectMessage">Allow alerts by direct message.</param>
/// <param name="Ping">Allow alerts as a ping in the channel. Needs <paramref name="ChannelId"/>.</param>
/// <param name="ChannelId">The channel the ping goes in; null or empty for none.</param>
/// <param name="MinutesBefore">Minutes before the start, 5 to 1,440.</param>
public sealed record SetEventAlertSettingsRequest(bool On, bool DirectMessage, bool Ping, string? ChannelId, int MinutesBefore);
