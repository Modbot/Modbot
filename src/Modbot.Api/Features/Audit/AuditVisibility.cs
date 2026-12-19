using Modbot.Core.Data.Entities;
using System.Text.Json.Serialization;

namespace Modbot.Api.Features.Audit;

/// <summary>Which of the two logs a fact type belongs to (spec 5.9.2).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AuditCategory>))]
public enum AuditCategory
{
    /// <summary>Moderation history: who did what to whom. Gated on <c>ViewAuditLog</c>.</summary>
    Moderation = 1,

    /// <summary>
    /// Modbot's own operational record: logins, settings changes, sync failures, API keys.
    /// Gated on <c>ViewOperationalLog</c>.
    /// </summary>
    Operational = 2,
}

/// <summary>
/// Decides which facts a caller is allowed to see, from the permissions they hold.
/// </summary>
/// <remarks>
/// <para>
/// Spec 5.9.4: <c>ViewAuditLog</c> and <c>ViewOperationalLog</c> are distinct permissions, and
/// the split is not cosmetic — a moderator who should see bans and kicks does not automatically
/// need to see that the owner reconfigured SMTP or which API keys exist.
/// </para>
/// <para>
/// <strong>The filter is applied on every query, not only when the caller asks for a type.</strong>
/// The requested types are intersected with the visible set rather than validated against it, so
/// a request naming an operational type is answered with the moderation facts it was also
/// entitled to instead of a 403 — and a request naming nothing at all cannot fall through to
/// "everything". The SPA decides what to offer; this decides what is allowed.
/// </para>
/// <para>
/// Membership in a category is by explicit list rather than by numeric block. The blocks in
/// <see cref="FactType"/> are a retention grouping (spec 5.5), and retention class and
/// visibility class are different questions that happen to agree today — <c>UserPurged</c> takes
/// moderation retention because the record of a deletion must survive, and is nonetheless an
/// administrative action that belongs in the operational log.
/// </para>
/// </remarks>
public static class AuditVisibility
{
    private static readonly Dictionary<string, AuditCategory> Categories = new()
    {
        // Membership and moderation, from VRChat's audit log or inferred from a sync.
        [FactType.MemberJoined] = AuditCategory.Moderation,
        [FactType.MemberLeft] = AuditCategory.Moderation,
        [FactType.MemberBanned] = AuditCategory.Moderation,
        [FactType.MemberUnbanned] = AuditCategory.Moderation,
        [FactType.MemberKicked] = AuditCategory.Moderation,
        [FactType.RoleGranted] = AuditCategory.Moderation,
        [FactType.RoleRevoked] = AuditCategory.Moderation,
        [FactType.InviteCreated] = AuditCategory.Moderation,

        // Modbot inviting somebody on its own is an action taken on a person, so it sits with the
        // other actions rather than with the operational log: the group should read it the same
        // way it reads a kick.
        [FactType.GroupAutoInvited] = AuditCategory.Moderation,
        [FactType.GroupAutoInviteFailed] = AuditCategory.Moderation,
        [FactType.PlannedEventInviteSent] = AuditCategory.Moderation,
        [FactType.PlannedEventInviteFailed] = AuditCategory.Moderation,
        [FactType.EventInvitesWanted] = AuditCategory.Moderation,
        [FactType.EventInvitesStopped] = AuditCategory.Moderation,
        [FactType.GroupInfoChanged] = AuditCategory.Moderation,

        // The group's page changed from Modbot, beside VRChat's own record of the same change:
        // the moderation log is where "who changed the rules" is looked for.
        [FactType.GroupProfileChanged] = AuditCategory.Moderation,
        [FactType.GroupPostPosted] = AuditCategory.Moderation,
        [FactType.GroupPostChanged] = AuditCategory.Moderation,
        [FactType.GroupAnnouncementScheduled] = AuditCategory.Moderation,
        [FactType.GroupAnnouncementCancelled] = AuditCategory.Moderation,
        [FactType.GroupAnnouncementSent] = AuditCategory.Moderation,
        [FactType.GroupAnnouncementFailed] = AuditCategory.Moderation,
        [FactType.GroupPostRemoved] = AuditCategory.Moderation,
        [FactType.GroupRoleMade] = AuditCategory.Moderation,
        [FactType.GroupRoleEdited] = AuditCategory.Moderation,
        [FactType.GroupRoleRemoved] = AuditCategory.Moderation,
        [FactType.GroupInviteCancelled] = AuditCategory.Moderation,
        [FactType.GroupInviteSent] = AuditCategory.Moderation,
        [FactType.GroupRoleGiven] = AuditCategory.Moderation,
        [FactType.GroupRoleTaken] = AuditCategory.Moderation,
        [FactType.GroupGalleryImageRemoved] = AuditCategory.Moderation,
        [FactType.GroupGalleryImageAdded] = AuditCategory.Moderation,

        // The first read of each list: a headcount with a date on it, which is membership
        // history in the same sense the group-info baseline is.
        [FactType.MembersSnapshot] = AuditCategory.Moderation,
        [FactType.BansSnapshot] = AuditCategory.Moderation,

        // The rest of the group's audit log. Every one is something a person did in the group --
        // an instance kick is as much moderation as a group kick -- so every one is in the log a
        // moderator may read.
        [FactType.RoleUpdated] = AuditCategory.Moderation,
        [FactType.JoinRequestCreated] = AuditCategory.Moderation,
        [FactType.JoinRequestRejected] = AuditCategory.Moderation,
        [FactType.JoinRequestBlocked] = AuditCategory.Moderation,
        [FactType.GroupPostCreated] = AuditCategory.Moderation,
        [FactType.GroupPostDeleted] = AuditCategory.Moderation,
        [FactType.GroupPostUpdated] = AuditCategory.Moderation,
        [FactType.GroupInstanceCreated] = AuditCategory.Moderation,
        [FactType.GroupInstanceClosed] = AuditCategory.Moderation,

        // Modbot's own entry for an instance that ended with no close by hand, beside VRChat's close
        // entry for one that had: the same reader, the same log.
        [FactType.InstanceEndedOnItsOwn] = AuditCategory.Moderation,
        [FactType.GroupInstanceUpdated] = AuditCategory.Moderation,
        [FactType.GroupInstanceAnnouncement] = AuditCategory.Moderation,
        [FactType.GroupInstanceKick] = AuditCategory.Moderation,
        [FactType.GroupInstanceWarn] = AuditCategory.Moderation,
        [FactType.CalendarEventCreated] = AuditCategory.Moderation,
        [FactType.CalendarEventDeleted] = AuditCategory.Moderation,
        [FactType.CalendarEventSeriesUpdated] = AuditCategory.Moderation,
        [FactType.CalendarEventSeriesDeleted] = AuditCategory.Moderation,

        // A person's profile over time, and what a moderator decided about their 18+ flag. Member
        // history, read by the same person asking what they were banned for. The manual flag
        // changes are Modbot's own actions and still belong here: they are moderation decisions
        // about a member, not plumbing.
        [FactType.UserProfileFirstSeen] = AuditCategory.Moderation,
        [FactType.UserProfileChanged] = AuditCategory.Moderation,
        [FactType.UserProfileNotFound] = AuditCategory.Moderation,
        [FactType.UserAgeVerified] = AuditCategory.Moderation,
        [FactType.UserAgeFlagSet] = AuditCategory.Moderation,
        [FactType.UserAgeFlagCleared] = AuditCategory.Moderation,

        // Presence, reported by a moderator's client. It is member history, not operations:
        // "where was this person" is asked by the same person asking "what were they banned for",
        // in the same timeline (spec 5.9.5).
        [FactType.InstanceJoined] = AuditCategory.Moderation,
        [FactType.InstanceLeft] = AuditCategory.Moderation,
        [FactType.AvatarChanged] = AuditCategory.Moderation,
        [FactType.InstancePresenceObserved] = AuditCategory.Moderation,
        [FactType.InstanceLogStopped] = AuditCategory.Moderation,
        [FactType.InstanceClientHere] = AuditCategory.Moderation,
        [FactType.InstanceAway] = AuditCategory.Moderation,
        [FactType.InstanceBack] = AuditCategory.Moderation,

        // A moderator saving a clip in an instance: the same timeline as the presence around it,
        // and the same people asking.
        [FactType.InstanceClipSaved] = AuditCategory.Moderation,

        // Discord, once the bot is a second fact source (spec 9.1).
        [FactType.DiscordMemberJoined] = AuditCategory.Moderation,
        [FactType.DiscordMemberLeft] = AuditCategory.Moderation,
        [FactType.DiscordVoiceJoined] = AuditCategory.Moderation,
        [FactType.DiscordVoiceLeft] = AuditCategory.Moderation,
        [FactType.DiscordRoleGranted] = AuditCategory.Moderation,
        [FactType.DiscordRoleRevoked] = AuditCategory.Moderation,
        [FactType.DiscordMembersSnapshot] = AuditCategory.Moderation,
        [FactType.DiscordMemberBanned] = AuditCategory.Moderation,
        [FactType.DiscordMemberUnbanned] = AuditCategory.Moderation,
        [FactType.DiscordMemberKicked] = AuditCategory.Moderation,
        [FactType.DiscordMemberTimedOut] = AuditCategory.Moderation,
        [FactType.DiscordMemberTimeoutRemoved] = AuditCategory.Moderation,
        [FactType.DiscordMemberNicknameChanged] = AuditCategory.Moderation,
        [FactType.DiscordVoiceMoved] = AuditCategory.Moderation,
        [FactType.DiscordMessagesRemoved] = AuditCategory.Moderation,
        [FactType.DiscordMessagesBulkRemoved] = AuditCategory.Moderation,
        [FactType.DiscordChannelCreated] = AuditCategory.Moderation,
        [FactType.DiscordChannelChanged] = AuditCategory.Moderation,
        [FactType.DiscordChannelDeleted] = AuditCategory.Moderation,
        [FactType.DiscordRoleCreated] = AuditCategory.Moderation,
        [FactType.DiscordRoleChanged] = AuditCategory.Moderation,
        [FactType.DiscordRoleDeleted] = AuditCategory.Moderation,
        [FactType.DiscordRoleGainedPermission] = AuditCategory.Moderation,
        [FactType.DiscordMemberGainedPermission] = AuditCategory.Moderation,
        [FactType.DiscordTicketOpened] = AuditCategory.Moderation,
        [FactType.DiscordTicketClosed] = AuditCategory.Moderation,
        [FactType.DiscordTicketDeleted] = AuditCategory.Moderation,

        // Linking a member's accounts, and the roles that follow, are member history. The prompt
        // sent to a new member is plumbing.
        [FactType.DiscordLinkCreated] = AuditCategory.Moderation,
        [FactType.DiscordLinkRemoved] = AuditCategory.Moderation,
        [FactType.DiscordLinkRoleGranted] = AuditCategory.Moderation,
        [FactType.DiscordLinkRoleRemoved] = AuditCategory.Moderation,
        [FactType.DiscordLinkPrompted] = AuditCategory.Operational,
        [FactType.DiscordWelcomeSent] = AuditCategory.Operational,

        // Getting in, being let in and being removed at the join gate are member history; so are
        // holds and paused invites, which decide who gets in. The warning is plumbing, like the
        // link prompt.
        [FactType.DiscordGatePassed] = AuditCategory.Moderation,
        [FactType.DiscordGateLetIn] = AuditCategory.Moderation,
        [FactType.DiscordGateRemoved] = AuditCategory.Moderation,
        [FactType.DiscordGateRemoveRefused] = AuditCategory.Moderation,
        [FactType.DiscordGateWarned] = AuditCategory.Operational,
        [FactType.DiscordGateHeld] = AuditCategory.Moderation,
        [FactType.DiscordGateHoldLifted] = AuditCategory.Moderation,
        [FactType.DiscordGateInvitesPaused] = AuditCategory.Moderation,

        // A copied ban is a ban and a copied role is a role change, so they sit with the rest of
        // a person's moderation history. A copy that failed and a disagreement nobody resolved
        // are about the sync rather than about the person, and belong in the operational log.
        [FactType.CopiedBan] = AuditCategory.Moderation,
        [FactType.CopiedUnban] = AuditCategory.Moderation,
        [FactType.CopiedRemove] = AuditCategory.Moderation,
        [FactType.CopiedRoleGiven] = AuditCategory.Moderation,
        [FactType.CopiedRoleTaken] = AuditCategory.Moderation,
        [FactType.CopyFailed] = AuditCategory.Operational,
        [FactType.RolesDisagree] = AuditCategory.Operational,

        // A role a list gave or took is a role change, member history like a copied one. A pairing
        // that stopped is about the setup, not about anybody.
        [FactType.ListRoleGiven] = AuditCategory.Moderation,
        [FactType.ListRoleTaken] = AuditCategory.Moderation,
        [FactType.ListRoleStopped] = AuditCategory.Operational,

        // A role a supporter's tier gave or took is a role change, member history like the others.
        [FactType.SupporterRoleGiven] = AuditCategory.Moderation,
        [FactType.SupporterRoleTaken] = AuditCategory.Moderation,

        // A role an automatic role rule gave or took is a role change, member history like the others.
        [FactType.AutomaticRoleGiven] = AuditCategory.Moderation,
        [FactType.AutomaticRoleTaken] = AuditCategory.Moderation,

        // A role a member picked on a role menu is a role change, member history like the others.
        [FactType.RoleMenuRoleGiven] = AuditCategory.Moderation,
        [FactType.RoleMenuRoleTaken] = AuditCategory.Moderation,

        // Auth and config: spec 5.9.2's first two rows, and the reason the split exists.
        [FactType.Login] = AuditCategory.Operational,
        [FactType.LoginFailed] = AuditCategory.Operational,
        [FactType.PasswordChanged] = AuditCategory.Operational,

        // Staff accounts and roles (accounts and access design §6): the "Auth" row throughout.
        // Who was given which role and who was disabled is history worth keeping, and it is
        // administration rather than moderation, so it sits in the log gated on the operational
        // permission.
        [FactType.UsernameChanged] = AuditCategory.Operational,
        [FactType.ContactChanged] = AuditCategory.Operational,
        [FactType.VRChatLinked] = AuditCategory.Operational,
        [FactType.DiscordConnected] = AuditCategory.Operational,
        [FactType.DiscordDisconnected] = AuditCategory.Operational,
        [FactType.UserCreated] = AuditCategory.Operational,
        [FactType.UserInvited] = AuditCategory.Operational,
        [FactType.UserInviteUsed] = AuditCategory.Operational,
        [FactType.UserInviteRevoked] = AuditCategory.Operational,
        [FactType.UserDisabled] = AuditCategory.Operational,
        [FactType.UserEnabled] = AuditCategory.Operational,
        [FactType.UserDeleted] = AuditCategory.Operational,
        [FactType.UserRolesChanged] = AuditCategory.Operational,
        [FactType.StaffTrialStarted] = AuditCategory.Operational,
        [FactType.StaffTrialBuddyChanged] = AuditCategory.Operational,
        [FactType.StaffTrialSignedOff] = AuditCategory.Operational,
        [FactType.StaffTrialRemoved] = AuditCategory.Operational,
        [FactType.StaffTrialClosed] = AuditCategory.Operational,
        [FactType.ResetLinkCreated] = AuditCategory.Operational,
        [FactType.ResetLinkUsed] = AuditCategory.Operational,
        [FactType.SignedOutEverywhere] = AuditCategory.Operational,
        [FactType.UpdatesSubscribed] = AuditCategory.Operational,
        [FactType.RoleCreated] = AuditCategory.Operational,
        [FactType.RoleChanged] = AuditCategory.Operational,
        [FactType.RoleDeleted] = AuditCategory.Operational,
        [FactType.StaffRoleMapped] = AuditCategory.Operational,
        [FactType.StaffRoleUnmapped] = AuditCategory.Operational,
        [FactType.StaffRolesHeld] = AuditCategory.Operational,
        [FactType.StaffRolesApplied] = AuditCategory.Operational,
        [FactType.StaffRolesNoMemberUpdates] = AuditCategory.Operational,
        [FactType.DiscordSnapshotRestored] = AuditCategory.Operational,
        [FactType.ApiKeyCreated] = AuditCategory.Operational,
        [FactType.ApiKeyRevoked] = AuditCategory.Operational,
        [FactType.McpConnected] = AuditCategory.Operational,
        [FactType.McpDisconnected] = AuditCategory.Operational,
        [FactType.WebhookCreated] = AuditCategory.Operational,
        [FactType.WebhookChanged] = AuditCategory.Operational,
        [FactType.WebhookSecretChanged] = AuditCategory.Operational,
        [FactType.WebhookDeleted] = AuditCategory.Operational,
        [FactType.WebhookDisabled] = AuditCategory.Operational,
        [FactType.SettingsChanged] = AuditCategory.Operational,

        // Shown to everyone who can read the audit log (outside access plan, part 2), not only to
        // those who may read the operational log: the whole team should see when Modbot was opened
        // to the internet, and by whom.
        [FactType.OutsideAccessAccepted] = AuditCategory.Moderation,
        [FactType.OutsideAccessWithdrawn] = AuditCategory.Moderation,
        [FactType.BanLimitLocked] = AuditCategory.Moderation,
        [FactType.BanLimitUnlocked] = AuditCategory.Moderation,
        [FactType.BanLimitRolesRemoved] = AuditCategory.Moderation,
        [FactType.PlannedEventCreated] = AuditCategory.Operational,
        [FactType.PlannedEventChanged] = AuditCategory.Operational,
        [FactType.PlannedEventCancelled] = AuditCategory.Operational,
        [FactType.PlannedEventDeleted] = AuditCategory.Operational,
        [FactType.PlannedDateCancelled] = AuditCategory.Operational,
        [FactType.PlannedDateChanged] = AuditCategory.Operational,
        [FactType.PlannedEventOpened] = AuditCategory.Operational,
        [FactType.PlannedEventFinished] = AuditCategory.Operational,
        [FactType.PlannedEventInstanceOpened] = AuditCategory.Operational,
        [FactType.PlannedEventInstanceFailed] = AuditCategory.Operational,
        [FactType.PlannedEventPublishFailed] = AuditCategory.Operational,
        [FactType.PlannedEventPublished] = AuditCategory.Operational,
        [FactType.PlannedEventTakenDown] = AuditCategory.Operational,
        [FactType.PlannedEventPictureUploaded] = AuditCategory.Operational,
        [FactType.CalendarFeedRegenerated] = AuditCategory.Operational,
        [FactType.EventAlertSent] = AuditCategory.Operational,
        [FactType.CalendarWorldPicked] = AuditCategory.Operational,
        [FactType.WorldListCreated] = AuditCategory.Operational,
        [FactType.WorldListChanged] = AuditCategory.Operational,
        [FactType.WorldListDeleted] = AuditCategory.Operational,
        [FactType.CalendarCategoryCreated] = AuditCategory.Operational,
        [FactType.CalendarCategoryChanged] = AuditCategory.Operational,
        [FactType.CalendarCategoryDeleted] = AuditCategory.Operational,
        [FactType.CalendarTemplateCreated] = AuditCategory.Operational,
        [FactType.CalendarTemplateChanged] = AuditCategory.Operational,
        [FactType.CalendarTemplateDeleted] = AuditCategory.Operational,

        // System: operational noise, and the row spec 5.9.2 gives the short retention class.
        [FactType.SyncFailed] = AuditCategory.Operational,
        [FactType.RateLimitColdStop] = AuditCategory.Operational,
        [FactType.WafBlocked] = AuditCategory.Operational,
        [FactType.MigrationApplied] = AuditCategory.Operational,
        [FactType.RetentionPruned] = AuditCategory.Operational,
        [FactType.PartitionCreated] = AuditCategory.Operational,
        [FactType.AiLimitReached] = AuditCategory.Operational,
        [FactType.UserPurged] = AuditCategory.Operational,
        [FactType.InsightAlert] = AuditCategory.Operational,
        [FactType.SecondInstanceOpened] = AuditCategory.Operational,

        // A review of a moderator's pattern being opened and closed is moderation history about
        // that moderator (spec 5.8.5: resolutions are recorded as facts, so "this was reviewed and
        // found legitimate" is itself history). It belongs in the log the team reads.
        [FactType.ReviewOpened] = AuditCategory.Moderation,
        [FactType.ReviewClosed] = AuditCategory.Moderation,

        // The Discord bot. Who used a command is an access record, and what it posted is
        // plumbing; both belong to the operator's log rather than the member timeline.
        [FactType.DiscordCommandRun] = AuditCategory.Operational,
        [FactType.DiscordLogPosted] = AuditCategory.Operational,

        // A member's report names the reported person and, on the Reports page, shows who reported.
        // The facts carry only the report's id, but "somebody reported this person" is still not
        // something the moderation timeline of a person, who may be a staff account, should say to
        // everyone who reads it: it is the operator's log, and the Reports page is where a report
        // is read under its own permissions (Discord commands design §3.4). When the reported person
        // is a staff account the type is not enough: those two facts are then shown only to somebody
        // who also holds Review tickets, as the Reports page does. That depends on who the fact is
        // about, so it is not in this table: MemberReportAccess applies it where facts are read
        // (AuditQuery) and where they are sent (EventVisibility.CanSeeAsync, LiveReader).
        [FactType.MemberReportOpened] = AuditCategory.Operational,
        [FactType.MemberReportClosed] = AuditCategory.Operational,

        // A member asking for their data to be deleted is about them and is something the team
        // answers, so it sits in the log the team reads, beside the review it opens.
        [FactType.DataDeletionAsked] = AuditCategory.Moderation,

        // A case file is the group's written record of why somebody was banned (spec 5.8.3). Its
        // writing, editing and withdrawal are moderation history about the banned person and sit
        // beside the ban in the same timeline. The reason list is a setting, and goes with the
        // other settings changes.
        [FactType.ReportCreated] = AuditCategory.Moderation,
        [FactType.ReportUpdated] = AuditCategory.Moderation,
        [FactType.ReportWithdrawn] = AuditCategory.Moderation,
        [FactType.ReportSnapshotRecaptured] = AuditCategory.Moderation,
        [FactType.BanReasonsChanged] = AuditCategory.Operational,

        // A kick, ban or unban pressed in Modbot is moderation history about the person it was
        // done to, and belongs in their timeline beside VRChat's own record of it. A refused one
        // is too: "this was attempted and did not happen" is exactly what a moderator who thinks
        // they banned somebody needs to be able to find.
        [FactType.ActionKick] = AuditCategory.Moderation,
        [FactType.ActionBan] = AuditCategory.Moderation,
        [FactType.ActionUnban] = AuditCategory.Moderation,
        [FactType.ActionFailed] = AuditCategory.Moderation,
        [FactType.ActionDiscordBan] = AuditCategory.Moderation,
        [FactType.ActionDiscordUnban] = AuditCategory.Moderation,
        [FactType.ActionDiscordKick] = AuditCategory.Moderation,
        [FactType.ActionDiscordTimeOut] = AuditCategory.Moderation,

        // Letting somebody into the group, or turning them down, is a decision about a person and
        // belongs in their timeline beside VRChat's own record of the same event (join requests
        // design §7).
        [FactType.ActionJoinRequestApproved] = AuditCategory.Moderation,
        [FactType.ActionJoinRequestRejected] = AuditCategory.Moderation,

        // Looking somebody up through Chat is the same kind of access record as opening a piece of
        // evidence, and it belongs in the timeline of the person who was looked at rather than in
        // the operator's log: a moderator reading their own history should see who has been asking
        // about them.
        [FactType.ChatLookup] = AuditCategory.Moderation,

        // Evidence is moderation history, not plumbing: who attached what to a case, who opened
        // it, and who destroyed it are all part of the accountability record spec 5.8 exists for.
        [FactType.EvidenceAttached] = AuditCategory.Moderation,
        [FactType.EvidenceDetached] = AuditCategory.Moderation,
        [FactType.EvidenceViewed] = AuditCategory.Moderation,
        [FactType.EvidenceDownloaded] = AuditCategory.Moderation,
        [FactType.EvidenceDestroyed] = AuditCategory.Moderation,

        // AutoMod. What a rule flagged, dismissed or did to somebody is moderation history about
        // that person; a rule being changed is a setting, and goes with the other settings.
        [FactType.AutoModFlag] = AuditCategory.Moderation,
        [FactType.AutoModFlagDismissed] = AuditCategory.Moderation,
        [FactType.AutoModFlagConfirmed] = AuditCategory.Moderation,
        [FactType.AutoModMessageDeleted] = AuditCategory.Moderation,
        [FactType.AutoModTimeout] = AuditCategory.Moderation,
        [FactType.AutoModGroupBan] = AuditCategory.Moderation,
        [FactType.AutoModGroupRemove] = AuditCategory.Moderation,
        [FactType.AutoModRuleChanged] = AuditCategory.Operational,
        [FactType.AutoModRulePaused] = AuditCategory.Operational,
        [FactType.AiAcknowledged] = AuditCategory.Operational,

        // An upstream event Modbot has no name for yet. Its TypeRaw comes from the group's own
        // audit log, which is moderation history by definition -- an instance kick Modbot does
        // not map is still something a moderator did to somebody. The Operational default exists
        // for Modbot's internal events, and this is not one of those.
        [FactType.Unrecognised] = AuditCategory.Moderation,

        // A note is moderation history about the person it was written about, and so is the
        // record that one was taken back -- a note that was written and withdrawn is a different
        // thing from one nobody ever wrote (notes design §3.2). An import finishing is the
        // operator's business, like a settings change (import design §3.3).
        [FactType.NoteAdded] = AuditCategory.Moderation,
        [FactType.NoteTakenBack] = AuditCategory.Moderation,

        // A watch is a moderator's deliberate word about a person, like a note, and its history
        // belongs with the rest of theirs (watching a person design §3).
        [FactType.WatchStarted] = AuditCategory.Moderation,
        [FactType.WatchEnded] = AuditCategory.Moderation,

        [FactType.WatchFollowedUp] = AuditCategory.Moderation,

        // An appeal is moderation history about the person who made it, like a note.
        [FactType.AppealLogged] = AuditCategory.Moderation,
        [FactType.AppealDecided] = AuditCategory.Moderation,
        [FactType.ImportDone] = AuditCategory.Operational,

        // Giveaways: a Modbot feature Modbot runs itself, gated by its own ViewGiveaways and
        // RunGiveaways permissions rather than by the audit log's -- the same shape as Planned
        // Events, not an entry synced from VRChat's own audit log, so it sits in the operator's
        // log the same way (giveaways design §8.1).
        [FactType.GiveawayCreated] = AuditCategory.Operational,
        [FactType.GiveawayChanged] = AuditCategory.Operational,
        [FactType.GiveawayOpened] = AuditCategory.Operational,
        [FactType.GiveawayClosed] = AuditCategory.Operational,
        [FactType.GiveawayEntered] = AuditCategory.Operational,
        [FactType.GiveawayWithdrawn] = AuditCategory.Operational,
        [FactType.GiveawayDrawn] = AuditCategory.Operational,
        [FactType.GiveawayCancelled] = AuditCategory.Operational,
        [FactType.GiveawayDeleted] = AuditCategory.Operational,
        [FactType.GiveawayWinnerAnnounced] = AuditCategory.Operational,
        [FactType.GiveawayPublishFailed] = AuditCategory.Operational,

        // Saved lists: Modbot's own records about its own feature, the same shape as giveaways.
        // An export is here too, beside the change that would have mattered as much: it is the
        // operator's business who took a copy of the group's people (lists design §7).
        [FactType.ListCreated] = AuditCategory.Operational,
        [FactType.ListChanged] = AuditCategory.Operational,
        [FactType.ListDeleted] = AuditCategory.Operational,
        [FactType.ListExported] = AuditCategory.Operational,

        // Partners: staff-typed records about other groups, kept on the Partners page. Operational,
        // the same shape as lists.
        [FactType.PartnerCreated] = AuditCategory.Operational,
        [FactType.PartnerChanged] = AuditCategory.Operational,
        [FactType.PartnerDeleted] = AuditCategory.Operational,

        // Feedback: what staff told the admins, kept on this server. Operational, the same shape as
        // partners; the words themselves are read on the Feedback page with Review feedback.
        [FactType.FeedbackSent] = AuditCategory.Operational,
        [FactType.FeedbackStatusChanged] = AuditCategory.Operational,

        // Terms and rules: staff-typed words kept on the Terms and rules page, the same shape as partners.
        [FactType.TermChanged] = AuditCategory.Operational,
        [FactType.RuleChanged] = AuditCategory.Operational,

        // Posts: Modbot's own feature, gated by See posts and Manage posts on its own tab, the same
        // shape as giveaways. Live updates reach somebody with See posts through LiveScope.
        [FactType.PostCreated] = AuditCategory.Operational,
        [FactType.PostChanged] = AuditCategory.Operational,
        [FactType.PostCancelled] = AuditCategory.Operational,
        [FactType.PostSent] = AuditCategory.Operational,
        [FactType.PostFailed] = AuditCategory.Operational,
        [FactType.PostEdited] = AuditCategory.Operational,
        [FactType.PostRemoved] = AuditCategory.Operational,
        [FactType.PostPinned] = AuditCategory.Operational,
        [FactType.PostUnpinned] = AuditCategory.Operational,
        [FactType.PostPictureUploaded] = AuditCategory.Operational,

        // What the public said to the group on Bluesky: read with the moderation log, which is also
        // what the Now page's count of them needs (it counts for somebody who may read that log).
        [FactType.BlueskyReply] = AuditCategory.Moderation,
        [FactType.BlueskyMention] = AuditCategory.Moderation,
        [FactType.BlueskyQuote] = AuditCategory.Moderation,

        // Twitch: the poll's own records. Live updates reach somebody with See live instances
        // through LiveScope.
        [FactType.TwitchOnline] = AuditCategory.Operational,
        [FactType.TwitchUpdated] = AuditCategory.Operational,
        [FactType.TwitchOffline] = AuditCategory.Operational,
        [FactType.TwitchLinked] = AuditCategory.Operational,
    };

    /// <summary>
    /// Which log a type belongs to.
    /// </summary>
    /// <remarks>
    /// A type absent from the table is <see cref="AuditCategory.Operational"/> — the more
    /// restricted of the two. A fact type added without a line here is then invisible to a plain
    /// moderator rather than silently readable by one, which is the direction a mistake here
    /// should fail in. <c>AuditVisibilityTests</c> pins the table against the enum so the
    /// omission is caught by a test rather than by a person.
    /// </remarks>
    public static AuditCategory CategoryOf(string type)
        => Categories.TryGetValue(type, out var category) ? category : AuditCategory.Operational;

    public static bool CanSee(ModbotPermissions held, AuditCategory category)
    {
        if (held.HasFlag(ModbotPermissions.Administrator))
            return true;

        return category is AuditCategory.Moderation
            ? held.HasFlag(ModbotPermissions.ViewAuditLog)
            : held.HasFlag(ModbotPermissions.ViewOperationalLog);
    }

    /// <summary>The fact types that are about a piece of evidence: who put it on, took it off, looked at it, copied it or destroyed it.</summary>
    private static readonly HashSet<string> EvidenceTypes =
    [
        FactType.EvidenceAttached,
        FactType.EvidenceDetached,
        FactType.EvidenceViewed,
        FactType.EvidenceDownloaded,
        FactType.EvidenceDestroyed,
    ];

    /// <summary>Whether this is one of the facts about a piece of evidence.</summary>
    public static bool IsEvidence(string type) => EvidenceTypes.Contains(type);

    /// <summary>
    /// Whether this caller may read a fact of this type: its log's permission, and for a fact
    /// about evidence also <see cref="ModbotPermissions.ViewEvidence"/>.
    /// </summary>
    /// <remarks>
    /// An evidence line carries the name of the file, and a file's name says what it is a picture
    /// of. The built-in Viewer role reads the audit log and is not allowed to open evidence, so
    /// without this it could read the names of files it may not open.
    /// </remarks>
    public static bool CanSeeType(ModbotPermissions held, string type)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (!CanSee(held, CategoryOf(type)))
            return false;

        return !IsEvidence(type)
            || held.HasFlag(ModbotPermissions.Administrator)
            || held.HasFlag(ModbotPermissions.ViewEvidence);
    }

    /// <summary>Every fact type this caller may read. Empty means they may read none.</summary>
    public static IReadOnlyList<string> VisibleTypes(ModbotPermissions held)
        => Categories.Keys
            .Where(type => CanSeeType(held, type))
            .Order()
            .ToList();

    /// <summary>
    /// The types to actually query: what was asked for, narrowed to what is permitted.
    /// </summary>
    /// <param name="requested">
    /// Null or empty means "whatever I am allowed to see", which is the merged default
    /// timeline of spec 5.9.5.
    /// </param>
    public static IReadOnlyList<string> Resolve(
        ModbotPermissions held,
        IReadOnlyCollection<string>? requested)
    {
        var visible = VisibleTypes(held);

        if (requested is null || requested.Count == 0)
            return visible;

        var allowed = visible.ToHashSet();

        return requested.Where(allowed.Contains).Distinct().Order().ToList();
    }
}
