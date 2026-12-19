using Modbot.Core.Data.Entities;

namespace Modbot.Api.Features.Audit;

/// <summary>
/// What each kind of fact is <em>about</em> — a person, an instance, the group, a role, an account.
/// </summary>
/// <remarks>
/// <para>
/// The subject column holds whatever the source put there. VRChat documents its own
/// <c>targetId</c> only as "typically a UserID, GroupID, GroupRoleID, or Location", and Modbot's
/// own entries put a Modbot account id there. Nothing in the value says which, and reading the
/// shape of an id to find out is exactly what spec 3.1.1 forbids — a legacy id looks like
/// nothing in particular.
/// </para>
/// <para>
/// So the answer comes from the fact's type, which is known. This is what lets a log row's
/// subject be clickable and open the right thing: an instance event opens the instance, a member event
/// opens the person.
/// </para>
/// <para>
/// The default is <see cref="SubjectKind.Person"/>, because the overwhelming majority of facts
/// are about a person and a type added later without an entry here will far more often be one of
/// those than not.
/// </para>
/// </remarks>
public static class FactSubjects
{
    private static readonly Dictionary<string, SubjectKind> Kinds = new(StringComparer.Ordinal)
    {
        // The subject is the location string itself: VRChat puts it in targetId for these four,
        // and the world and instance columns are filled beside it rather than instead of it.
        [FactType.GroupInstanceCreated] = SubjectKind.Instance,
        [FactType.GroupInstanceClosed] = SubjectKind.Instance,

        // Modbot's own entry, written with the location as its subject to match.
        [FactType.InstanceEndedOnItsOwn] = SubjectKind.Instance,
        [FactType.GroupInstanceUpdated] = SubjectKind.Instance,
        [FactType.GroupInstanceAnnouncement] = SubjectKind.Instance,

        // About the managed group as a whole, not about anybody in it.
        [FactType.GroupInfoChanged] = SubjectKind.Group,
        [FactType.GroupProfileChanged] = SubjectKind.Group,
        [FactType.GroupPostPosted] = SubjectKind.Group,
        [FactType.GroupPostChanged] = SubjectKind.Group,
        [FactType.GroupAnnouncementScheduled] = SubjectKind.Group,
        [FactType.GroupAnnouncementCancelled] = SubjectKind.Group,
        [FactType.GroupAnnouncementSent] = SubjectKind.Group,
        [FactType.GroupAnnouncementFailed] = SubjectKind.Group,
        [FactType.GroupPostRemoved] = SubjectKind.Group,
        [FactType.GroupRoleMade] = SubjectKind.Group,
        [FactType.GroupRoleEdited] = SubjectKind.Group,
        [FactType.GroupRoleRemoved] = SubjectKind.Group,
        [FactType.GroupGalleryImageRemoved] = SubjectKind.Group,
        [FactType.GroupGalleryImageAdded] = SubjectKind.Group,
        [FactType.MembersSnapshot] = SubjectKind.Group,
        [FactType.BansSnapshot] = SubjectKind.Group,
        [FactType.GroupPostCreated] = SubjectKind.Group,
        [FactType.GroupPostDeleted] = SubjectKind.Group,
        [FactType.GroupPostUpdated] = SubjectKind.Group,
        [FactType.CalendarEventCreated] = SubjectKind.Group,
        [FactType.CalendarEventDeleted] = SubjectKind.Group,
        [FactType.CalendarEventSeriesUpdated] = SubjectKind.Group,
        [FactType.CalendarEventSeriesDeleted] = SubjectKind.Group,

        // A VRChat group role. Its name is in the payload; the id is not a person's.
        [FactType.RoleUpdated] = SubjectKind.Role,

        // Modbot's own record of what happened inside Modbot. The subject is a staff account.
        [FactType.Login] = SubjectKind.Account,
        [FactType.LoginFailed] = SubjectKind.Account,
        [FactType.PasswordChanged] = SubjectKind.Account,
        [FactType.UsernameChanged] = SubjectKind.Account,
        [FactType.ContactChanged] = SubjectKind.Account,
        [FactType.VRChatLinked] = SubjectKind.Account,
        [FactType.DiscordConnected] = SubjectKind.Account,
        [FactType.DiscordDisconnected] = SubjectKind.Account,
        [FactType.UserCreated] = SubjectKind.Account,
        [FactType.UserDisabled] = SubjectKind.Account,
        [FactType.UserEnabled] = SubjectKind.Account,
        [FactType.UserDeleted] = SubjectKind.Account,
        [FactType.UserRolesChanged] = SubjectKind.Account,
        [FactType.AutomaticRoleGiven] = SubjectKind.Account,
        [FactType.AutomaticRoleTaken] = SubjectKind.Account,
        [FactType.StaffTrialStarted] = SubjectKind.Account,
        [FactType.StaffTrialBuddyChanged] = SubjectKind.Account,
        [FactType.StaffTrialSignedOff] = SubjectKind.Account,
        [FactType.StaffTrialRemoved] = SubjectKind.Account,
        [FactType.StaffTrialClosed] = SubjectKind.Account,
        [FactType.SignedOutEverywhere] = SubjectKind.Account,
        [FactType.UpdatesSubscribed] = SubjectKind.Account,

        // An operator's own act, recorded against their account: the rule or setting they changed
        // is named in the payload.
        [FactType.AutoModRuleChanged] = SubjectKind.Account,
        [FactType.AiAcknowledged] = SubjectKind.Account,

        // Neither a person nor a place: an invite link, a Modbot role, a case file, a key, a
        // channel, a partition name. Clicking these opens nothing, and pretending otherwise
        // would open the wrong popup on somebody's id-shaped case file number.
        [FactType.UserInvited] = SubjectKind.Other,
        [FactType.UserInviteUsed] = SubjectKind.Other,
        [FactType.UserInviteRevoked] = SubjectKind.Other,
        [FactType.ResetLinkCreated] = SubjectKind.Other,
        [FactType.ResetLinkUsed] = SubjectKind.Other,

        // The subject is the import's id (import design §4.4).
        [FactType.ImportDone] = SubjectKind.Other,
        [FactType.RoleCreated] = SubjectKind.Other,
        [FactType.RoleChanged] = SubjectKind.Other,
        [FactType.RoleDeleted] = SubjectKind.Other,
        [FactType.StaffRoleMapped] = SubjectKind.Other,
        [FactType.StaffRoleUnmapped] = SubjectKind.Other,
        [FactType.StaffRolesHeld] = SubjectKind.Other,
        [FactType.StaffRolesApplied] = SubjectKind.Other,
        [FactType.StaffRolesNoMemberUpdates] = SubjectKind.Other,
        [FactType.DiscordSnapshotRestored] = SubjectKind.Other,
        [FactType.ApiKeyCreated] = SubjectKind.Other,
        [FactType.ApiKeyRevoked] = SubjectKind.Other,
        [FactType.WebhookCreated] = SubjectKind.Other,
        [FactType.WebhookChanged] = SubjectKind.Other,
        [FactType.WebhookSecretChanged] = SubjectKind.Other,
        [FactType.WebhookDeleted] = SubjectKind.Other,
        [FactType.WebhookDisabled] = SubjectKind.Other,
        [FactType.SettingsChanged] = SubjectKind.Other,
        [FactType.OutsideAccessAccepted] = SubjectKind.Other,
        [FactType.OutsideAccessWithdrawn] = SubjectKind.Other,
        [FactType.BanLimitLocked] = SubjectKind.Other,
        [FactType.BanLimitUnlocked] = SubjectKind.Other,
        [FactType.BanLimitRolesRemoved] = SubjectKind.Other,
        [FactType.PlannedEventCreated] = SubjectKind.Other,
        [FactType.PlannedEventChanged] = SubjectKind.Other,
        [FactType.PlannedEventCancelled] = SubjectKind.Other,
        [FactType.PlannedEventDeleted] = SubjectKind.Other,
        [FactType.PlannedDateCancelled] = SubjectKind.Other,
        [FactType.PlannedDateChanged] = SubjectKind.Other,
        [FactType.PlannedEventOpened] = SubjectKind.Other,
        [FactType.PlannedEventFinished] = SubjectKind.Other,
        [FactType.PlannedEventInstanceOpened] = SubjectKind.Other,
        [FactType.PlannedEventInstanceFailed] = SubjectKind.Other,
        [FactType.PlannedEventPublishFailed] = SubjectKind.Other,
        [FactType.PlannedEventPublished] = SubjectKind.Other,
        [FactType.PlannedEventTakenDown] = SubjectKind.Other,
        [FactType.PlannedEventPictureUploaded] = SubjectKind.Other,
        [FactType.CalendarFeedRegenerated] = SubjectKind.Other,
        [FactType.EventAlertSent] = SubjectKind.Other,
        [FactType.CalendarWorldPicked] = SubjectKind.Other,
        [FactType.WorldListCreated] = SubjectKind.Other,
        [FactType.WorldListChanged] = SubjectKind.Other,
        [FactType.WorldListDeleted] = SubjectKind.Other,
        [FactType.CalendarCategoryCreated] = SubjectKind.Other,
        [FactType.CalendarCategoryChanged] = SubjectKind.Other,
        [FactType.CalendarCategoryDeleted] = SubjectKind.Other,
        [FactType.CalendarTemplateCreated] = SubjectKind.Other,
        [FactType.CalendarTemplateChanged] = SubjectKind.Other,
        [FactType.CalendarTemplateDeleted] = SubjectKind.Other,

        // The subject is the giveaway's id. Entering and withdrawing are about the person on
        // Discord, so those two keep the default.
        [FactType.GiveawayCreated] = SubjectKind.Other,
        [FactType.GiveawayChanged] = SubjectKind.Other,
        [FactType.GiveawayOpened] = SubjectKind.Other,
        [FactType.GiveawayClosed] = SubjectKind.Other,
        [FactType.GiveawayDrawn] = SubjectKind.Other,
        [FactType.GiveawayCancelled] = SubjectKind.Other,
        [FactType.GiveawayDeleted] = SubjectKind.Other,
        [FactType.GiveawayWinnerAnnounced] = SubjectKind.Other,
        [FactType.GiveawayPublishFailed] = SubjectKind.Other,

        // The subject is the list's id: a list is about nobody in particular.
        [FactType.ListCreated] = SubjectKind.Other,
        [FactType.ListChanged] = SubjectKind.Other,
        [FactType.ListDeleted] = SubjectKind.Other,
        [FactType.ListExported] = SubjectKind.Other,
        [FactType.PartnerCreated] = SubjectKind.Other,
        [FactType.PartnerChanged] = SubjectKind.Other,
        [FactType.PartnerDeleted] = SubjectKind.Other,
        [FactType.FeedbackSent] = SubjectKind.Other,
        [FactType.FeedbackStatusChanged] = SubjectKind.Other,
        [FactType.TermChanged] = SubjectKind.Other,
        [FactType.RuleChanged] = SubjectKind.Other,

        // The subject is the post's id: the group's own words, about nobody.
        [FactType.PostCreated] = SubjectKind.Other,
        [FactType.PostChanged] = SubjectKind.Other,
        [FactType.PostCancelled] = SubjectKind.Other,
        [FactType.PostSent] = SubjectKind.Other,
        [FactType.PostFailed] = SubjectKind.Other,
        [FactType.PostEdited] = SubjectKind.Other,
        [FactType.PostRemoved] = SubjectKind.Other,
        [FactType.PostPinned] = SubjectKind.Other,
        [FactType.PostUnpinned] = SubjectKind.Other,
        [FactType.PostPictureUploaded] = SubjectKind.Other,

        // The subject is the author's post on Bluesky, by address: not a person Modbot knows.
        [FactType.BlueskyReply] = SubjectKind.Other,
        [FactType.BlueskyMention] = SubjectKind.Other,
        [FactType.BlueskyQuote] = SubjectKind.Other,

        // The subject is the Twitch stream's id: the channel's own, public, about nobody.
        [FactType.TwitchOnline] = SubjectKind.Other,
        [FactType.TwitchUpdated] = SubjectKind.Other,
        [FactType.TwitchOffline] = SubjectKind.Other,
        [FactType.TwitchLinked] = SubjectKind.Other,

        // The pairing's id. A role given or taken is about the person on Discord, so those two
        // keep the default.
        [FactType.ListRoleStopped] = SubjectKind.Other,

        // A rule that paused itself, and a watcher that saw something unusual. Neither is anybody.
        [FactType.AutoModRulePaused] = SubjectKind.Other,
        [FactType.InsightAlert] = SubjectKind.Other,
        [FactType.SecondInstanceOpened] = SubjectKind.Other,
        [FactType.BanReasonsChanged] = SubjectKind.Other,
        [FactType.SyncFailed] = SubjectKind.Other,
        [FactType.RateLimitColdStop] = SubjectKind.Other,
        [FactType.WafBlocked] = SubjectKind.Other,
        [FactType.MigrationApplied] = SubjectKind.Other,
        [FactType.RetentionPruned] = SubjectKind.Other,
        [FactType.PartitionCreated] = SubjectKind.Other,
        [FactType.AiLimitReached] = SubjectKind.Other,
        [FactType.UserPurged] = SubjectKind.Other,
        [FactType.DiscordLogPosted] = SubjectKind.Other,
        [FactType.DiscordMembersSnapshot] = SubjectKind.Other,
        [FactType.DiscordMessagesBulkRemoved] = SubjectKind.Other,
        [FactType.DiscordChannelCreated] = SubjectKind.Other,
        [FactType.DiscordChannelChanged] = SubjectKind.Other,
        [FactType.DiscordChannelDeleted] = SubjectKind.Other,
        [FactType.DiscordRoleCreated] = SubjectKind.Other,
        [FactType.DiscordRoleChanged] = SubjectKind.Other,
        [FactType.DiscordRoleDeleted] = SubjectKind.Other,
        [FactType.DiscordRoleGainedPermission] = SubjectKind.Other,

        // The link role and prompt facts are about a Discord account, so they take the default:
        // a person, with the subject platform saying Discord, which opens the Discord person popup
        // rather than the VRChat one. The link facts themselves are about the VRChat person.

        // About a case file, not about the person on it: the subject is the case file's id, so a
        // purge of the person leaves these behind.
        [FactType.EvidenceAttached] = SubjectKind.Other,
        [FactType.EvidenceDetached] = SubjectKind.Other,
        [FactType.EvidenceViewed] = SubjectKind.Other,
        [FactType.EvidenceDownloaded] = SubjectKind.Other,
        [FactType.EvidenceDestroyed] = SubjectKind.Other,
    };

    public static SubjectKind For(string type)
        => Kinds.TryGetValue(type, out var kind) ? kind : SubjectKind.Person;
}
