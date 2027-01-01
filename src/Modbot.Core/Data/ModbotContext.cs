using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Modbot.Core.Calendar;
using Modbot.Core.Data.Entities;
using Npgsql;

namespace Modbot.Core.Data;

public class ModbotContext : DbContext, IDataProtectionKeyContext
{
    public ModbotContext(DbContextOptions<ModbotContext> options) : base(options) { }

    public DbSet<Settings> Settings => Set<Settings>();

    public DbSet<ProtectorKey> ProtectorKeys => Set<ProtectorKey>();

    public DbSet<ModbotUser> Users => Set<ModbotUser>();

    /// <summary>Named permission sets (accounts and access design §3).</summary>
    public DbSet<ModbotRole> Roles => Set<ModbotRole>();

    public DbSet<ModbotUserRole> UserRoles => Set<ModbotUserRole>();

    /// <summary>Invite and password reset links, stored as hashes (design §4.1).</summary>
    public DbSet<OneTimeLink> OneTimeLinks => Set<OneTimeLink>();

    /// <summary>Every email from the last day, and the ones waiting under the daily limit (design §4.4).</summary>
    public DbSet<EmailQueueEntry> EmailQueue => Set<EmailQueueEntry>();

    /// <summary>Keys for programs, stored as hashes (API keys design §3).</summary>
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    /// <summary>Addresses events are sent to (API keys design §6).</summary>
    public DbSet<Webhook> Webhooks => Set<Webhook>();

    /// <summary>AI apps that registered with the MCP server (MCP server design).</summary>
    public DbSet<McpClient> McpClients => Set<McpClient>();

    /// <summary>Approved MCP sign-ins waiting to be exchanged for tokens.</summary>
    public DbSet<McpAuthorizationCode> McpAuthorizationCodes => Set<McpAuthorizationCode>();

    /// <summary>Each person's connected AI apps, and the hashed tokens they hold.</summary>
    public DbSet<McpGrant> McpGrants => Set<McpGrant>();

    /// <summary>The last attempts per webhook.</summary>
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();

    /// <summary>Uploads of old data, and how each one went (import design §7).</summary>
    public DbSet<Import> Imports => Set<Import>();

    /// <summary>Which imported records are already in the log, so a re-upload writes nothing twice.</summary>
    public DbSet<ImportRecord> ImportRecords => Set<ImportRecord>();

    /// <summary>The fact log (spec 5.3). Append-only: never update or delete a row here.</summary>
    public DbSet<ModbotEvent> Events => Set<ModbotEvent>();

    /// <summary>
    /// Facts that belong to the same decision as another fact (spec 5.3.2). Derived from
    /// <see cref="Events"/> and rebuildable from them.
    /// </summary>
    public DbSet<LinkedFact> LinkedFacts => Set<LinkedFact>();
    public DbSet<FactCause> FactCauses => Set<FactCause>();

    /// <summary>
    /// The other clients that reported a fact already recorded. Nothing counts from here; it only
    /// says who else saw the same thing.
    /// </summary>
    public DbSet<EventReport> EventReports => Set<EventReport>();

    /// <summary>Daily aggregates (spec 5.4). Derived from <see cref="Events"/>, kept forever.</summary>
    public DbSet<DailyTotal> DailyTotals => Set<DailyTotal>();

    /// <summary>Where the incremental daily totals run got to.</summary>
    public DbSet<DailyTotalsState> DailyTotalsState => Set<DailyTotalsState>();

    /// <summary>
    /// Rate-limit budgets and penalty state (spec 4.3.2). Persisted rather than held in memory so
    /// that a restart resumes a cold stop instead of walking back into it.
    /// </summary>
    public DbSet<RateLimitBucket> RateLimitBuckets => Set<RateLimitBucket>();

    /// <summary>Requests that could count as a VRChat sign-in, kept for an hour (spec 4.1.2).</summary>
    public DbSet<VRChatSignInAttempt> VRChatSignInAttempts => Set<VRChatSignInAttempt>();

    /// <summary>
    /// ASP.NET Core's data protection key ring, persisted rather than held in memory.
    /// </summary>
    /// <remarks>
    /// Without this the keys are regenerated on every start, which invalidates every auth cookie —
    /// so a redeploy, a crash, or a container restart silently signs out every moderator. On a
    /// platform that restarts containers routinely that is not an edge case, it is Tuesday.
    ///
    /// These keys protect session cookies. They are not the same thing as
    /// <see cref="Entities.ProtectorKey"/>, which encrypts the secrets in
    /// <see cref="Entities.Settings"/> (spec section 8.3) — different keys, different jobs, and
    /// rotating one has nothing to do with the other.
    /// </remarks>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<CompanionDeviceRecord> CompanionDevices => Set<CompanionDeviceRecord>();
    public DbSet<CompanionPairingCodeRecord> CompanionPairingCodes => Set<CompanionPairingCodeRecord>();
    public DbSet<CompanionHealthRecord> CompanionHealth => Set<CompanionHealthRecord>();
    public DbSet<CompanionErrorRecord> CompanionErrors => Set<CompanionErrorRecord>();
    public DbSet<EvidenceBlob> EvidenceBlobs => Set<EvidenceBlob>();

    /// <summary>What was said in a saved clip, sent by the companion that saved it, found by the clip's hash.</summary>
    public DbSet<EvidenceClipText> EvidenceClipTexts => Set<EvidenceClipText>();

    /// <summary>Which case files hold which evidence files, and which have been taken off.</summary>
    public DbSet<EvidenceAttachment> EvidenceAttachments => Set<EvidenceAttachment>();

    /// <summary>
    /// Every VRChat user Modbot has ever seen, with their profile as last fetched. Not derived
    /// from facts and not rebuildable from them -- see <see cref="VRChatUser"/>.
    /// </summary>
    public DbSet<VRChatUser> VRChatUsers => Set<VRChatUser>();

    /// <summary>Per-person action counts (spec 5.8.4). Derived from <see cref="Events"/>; a cache.</summary>
    public DbSet<RepeatOffender> RepeatOffenders => Set<RepeatOffender>();

    /// <summary>People a moderator asked to keep an eye on (watching a person design).</summary>
    public DbSet<PersonWatch> PersonWatches => Set<PersonWatch>();

    /// <summary>Avatar names a moderator marked as problems, which raise a flagged alert on whoever wears one.</summary>
    public DbSet<ProblemAvatar> ProblemAvatars => Set<ProblemAvatar>();

    /// <summary>Bans staff were asked to lift, logged by hand, and how each ended (batch 3, step G).</summary>
    public DbSet<Appeal> Appeals => Set<Appeal>();

    /// <summary>Actions a clip was asked for, and how each ended (clip requests).</summary>
    public DbSet<ClipRequest> ClipRequests => Set<ClipRequest>();

    /// <summary>How far the clip requests have read the fact log. One row.</summary>
    public DbSet<ClipRequestCursor> ClipRequestCursors => Set<ClipRequestCursor>();

    /// <summary>Automatic role rules: a role held only while the rule's conditions hold.</summary>
    public DbSet<AutomaticRole> AutomaticRoles => Set<AutomaticRole>();

    /// <summary>The automatic roles Modbot gave, open while held and closed when Modbot took them back.</summary>
    public DbSet<AutomaticRoleGrant> AutomaticRoleGrants => Set<AutomaticRoleGrant>();

    /// <summary>Short notes moderators leave from the companion for staff in the same instance.</summary>
    public DbSet<HeadsUp> HeadsUps => Set<HeadsUp>();

    /// <summary>Moderator patterns opened for a human look (spec 5.8.5).</summary>
    public DbSet<Review> Reviews => Set<Review>();

    /// <summary>What each moderator usually does in a day. Derived from <see cref="DailyTotals"/>; a cache.</summary>
    public DbSet<ModeratorBaseline> ModeratorBaselines => Set<ModeratorBaseline>();

    /// <summary>Where the last detection run got to.</summary>
    public DbSet<ReviewRunState> ReviewRunState => Set<ReviewRunState>();

    /// <summary>How big the data was, one row per day, for the storage chart.</summary>
    public DbSet<StorageDay> StorageDays => Set<StorageDay>();

    /// <summary>The group's member list as last swept. Current state; the history is in <see cref="Events"/>.</summary>
    /// <summary>
    /// Worlds Modbot has seen somebody in, so a place can be shown by name instead of by id.
    /// </summary>
    public DbSet<VRChatWorld> VRChatWorlds => Set<VRChatWorld>();

    /// <summary>
    /// Instances, each with an id of Modbot's own because VRChat reissues instance numbers.
    /// </summary>
    public DbSet<VRChatInstance> VRChatInstances => Set<VRChatInstance>();

    /// <summary>Every change in an instance's head count, keyed on Modbot's own instance id.</summary>
    public DbSet<InstanceHeadCount> InstanceHeadCounts => Set<InstanceHeadCount>();

    /// <summary>A world's page, read every two minutes while the group has an instance open in it.</summary>
    public DbSet<WorldHeadCount> WorldHeadCounts => Set<WorldHeadCount>();

    /// <summary>Other groups' instances' names, each asked of VRChat once, for the World tab.</summary>
    public DbSet<OtherInstanceName> OtherInstanceNames => Set<OtherInstanceName>();

    /// <summary>Other groups' names, each asked of VRChat once, for the World tab.</summary>
    public DbSet<OtherGroupName> OtherGroupNames => Set<OtherGroupName>();

    /// <summary>The group's member count and online member count, one row per poll.</summary>
    public DbSet<GroupMemberCount> GroupMemberCounts => Set<GroupMemberCount>();

    public DbSet<GroupMember> GroupMembers => Set<GroupMember>();

    /// <summary>The group's ban list as last swept.</summary>
    public DbSet<GroupBan> GroupBans => Set<GroupBan>();

    /// <summary>Who Modbot has invited to the group on its own, and when (auto-invites design §6).</summary>
    public DbSet<GroupAutoInvite> GroupAutoInvites => Set<GroupAutoInvite>();

    /// <summary>The reasons a moderator picks from when writing up a ban (spec 5.8.2).</summary>
    public DbSet<BanReason> BanReasons => Set<BanReason>();

    /// <summary>The questions on every member's profile (member profiles design §2).</summary>
    public DbSet<ProfileField> ProfileFields => Set<ProfileField>();

    /// <summary>The answers a pick-list profile field offers.</summary>
    public DbSet<ProfileOption> ProfileOptions => Set<ProfileOption>();

    /// <summary>Each member's answers to the profile fields, and who they let read them.</summary>
    public DbSet<ProfileValue> ProfileValues => Set<ProfileValue>();

    public DbSet<MemberProfile> MemberProfiles => Set<MemberProfile>();

    /// <summary>Each week's member spotlight and its Marketing draft (spotlight design §4).</summary>
    public DbSet<SpotlightWeek> SpotlightWeeks => Set<SpotlightWeek>();

    /// <summary>The write-up of each ban: reasons, the moderator's words, the profile at the time (spec 5.8.3).</summary>
    public DbSet<CaseFile> CaseFiles => Set<CaseFile>();

    /// <summary>Each kick, ban and unban a moderator asked Modbot to perform, and how it went (M4 §4.1).</summary>
    public DbSet<ModerationAction> ModerationActions => Set<ModerationAction>();

    /// <summary>The Discord server the bot serves, as last seen, so settings can offer its channels and roles.</summary>
    public DbSet<DiscordServer> DiscordServers => Set<DiscordServer>();

    /// <summary>The server's channels and the bot's permissions in each. Removed channels are marked, never deleted.</summary>
    public DbSet<DiscordChannel> DiscordChannels => Set<DiscordChannel>();

    /// <summary>The server's roles and whether the bot could hand each out. Removed roles are marked, never deleted.</summary>
    public DbSet<DiscordRole> DiscordRoles => Set<DiscordRole>();

    /// <summary>AI-written summaries of Modbot's own figures (AI insights design).</summary>
    public DbSet<Insight> Insights => Set<Insight>();

    public DbSet<InsightSettings> InsightSettings => Set<InsightSettings>();

    public DbSet<InsightSchedule> InsightSchedules => Set<InsightSchedule>();

    /// <summary>Times something ran far outside this deployment's own normal (AI insights design §8).</summary>
    public DbSet<Alert> Alerts => Set<Alert>();

    public DbSet<AlertWatch> AlertWatches => Set<AlertWatch>();

    public DbSet<AlertSettings> AlertSettings => Set<AlertSettings>();

    /// <summary>Conversations on the Chat page, one owner each (AI chat design §6).</summary>
    public DbSet<AiChatConversation> AiChatConversations => Set<AiChatConversation>();

    public DbSet<AiChatMessage> AiChatMessages => Set<AiChatMessage>();
    /// <summary>Rules for which events go to which Discord channel (Discord event routes design).</summary>
    public DbSet<DiscordEventRoute> DiscordEventRoutes => Set<DiscordEventRoute>();

    /// <summary>How far each routed channel has been sent, and its last refusal.</summary>
    public DbSet<DiscordEventChannel> DiscordEventChannels => Set<DiscordEventChannel>();

    /// <summary>AI moderation term lists, local and from Modbot Hub (AI moderation design §2).</summary>
    public DbSet<ModerationTermList> ModerationTermLists => Set<ModerationTermList>();

    public DbSet<ModerationTopic> ModerationTopics => Set<ModerationTopic>();

    /// <summary>What the rules matched, and whether a moderator dismissed it (design §5).</summary>
    public DbSet<ModerationFlag> ModerationFlags => Set<ModerationFlag>();

    /// <summary>Sample texts a rule is tried against before it is allowed to act (design §12).</summary>
    public DbSet<ModerationTestSample> ModerationTestSamples => Set<ModerationTestSample>();

    /// <summary>Each run of a rule's test set, with the model that answered (design §12.3).</summary>
    public DbSet<ModerationTestRun> ModerationTestRuns => Set<ModerationTestRun>();

    /// <summary>Each version of a rule's text, so a flag can show the rule as it was (design §14).</summary>
    public DbSet<ModerationRuleVersion> ModerationRuleVersions => Set<ModerationRuleVersion>();

    /// <summary>Token counts of every AI request, by feature, for spend limits and cost estimates.</summary>
    public DbSet<AiUsage> AiUsage => Set<AiUsage>();

    /// <summary>Every AI call and what came of it, the failed ones included (the call log).</summary>
    public DbSet<AiCall> AiCalls => Set<AiCall>();

    /// <summary>Monthly token limits kept from before prices, until the feature's model has a price.</summary>
    public DbSet<AiFeatureLimit> AiFeatureLimits => Set<AiFeatureLimit>();

    /// <summary>What each model costs per million tokens, as the operator entered it.</summary>
    public DbSet<AiModelPrice> AiModelPrices => Set<AiModelPrice>();

    /// <summary>What each model costs per million tokens, as fetched from OpenRouter.</summary>
    public DbSet<AiFetchedPrice> AiFetchedPrices => Set<AiFetchedPrice>();

    /// <summary>OpenRouter's model list as last fetched, for the model picker (AI chat design §10.9).</summary>
    public DbSet<AiCatalogModel> AiCatalogModels => Set<AiCatalogModel>();

    /// <summary>Daily and monthly caps on AI spend, for everyone, a feature, a role or one account (AI chat design §10).</summary>
    public DbSet<AiSpendLimit> AiSpendLimits => Set<AiSpendLimit>();

    /// <summary>A team member's own monthly AI allowance, in place of the default every member gets.</summary>
    public DbSet<AiMemberAllowance> AiMemberAllowances => Set<AiMemberAllowance>();

    /// <summary>Which spend limits were reached in which day or month, so each is recorded once.</summary>
    public DbSet<AiLimitReachedRecord> AiLimitsReached => Set<AiLimitReachedRecord>();

    /// <summary>Discord and VRChat accounts proved to be the same person. Ended links are kept.</summary>
    public DbSet<DiscordAccountLink> DiscordAccountLinks => Set<DiscordAccountLink>();

    /// <summary>VRChat bio codes waiting to be checked, one per signed-in Discord account.</summary>
    public DbSet<DiscordLinkCode> DiscordLinkCodes => Set<DiscordLinkCode>();

    /// <summary>
    /// Codes staff run <c>/verifyaccount</c> with to prove their Discord account, one per account
    /// (Discord account linking design §14).
    /// </summary>
    public DbSet<StaffDiscordCode> StaffDiscordCodes => Set<StaffDiscordCode>();

    /// <summary>
    /// The hours of the week each staff account is free or free if needed, in the account's own time
    /// zone (availability design §4).
    /// </summary>
    public DbSet<StaffAvailability> StaffAvailabilities => Set<StaffAvailability>();

    /// <summary>The time zone each account's <see cref="StaffAvailabilities"/> hours are in.</summary>
    public DbSet<StaffAvailabilityZone> StaffAvailabilityZones => Set<StaffAvailabilityZone>();

    /// <summary>People's time at the join gate, open while they wait (join gate design §11).</summary>
    public DbSet<DiscordGateEntry> DiscordGateEntries => Set<DiscordGateEntry>();

    /// <summary>The steps the smart welcome can send, rules and defaults (smart welcome design §7).</summary>
    public DbSet<DiscordWelcomeStep> DiscordWelcomeSteps => Set<DiscordWelcomeStep>();

    /// <summary>The kinds of ticket members can open from a panel.</summary>
    public DbSet<DiscordTicketType> DiscordTicketTypes => Set<DiscordTicketType>();

    /// <summary>Tickets members opened: a private thread each, open, closed or deleted.</summary>
    public DbSet<DiscordTicket> DiscordTickets => Set<DiscordTicket>();

    /// <summary>Who the smart welcome has seen, so each member is welcomed once (smart welcome design §5.1).</summary>
    public DbSet<DiscordWelcome> DiscordWelcomes => Set<DiscordWelcome>();

    /// <summary>The one link reminder each Discord member is ever sent.</summary>
    public DbSet<DiscordLinkNudge> DiscordLinkNudges => Set<DiscordLinkNudge>();

    /// <summary>When each group of things that answer without a sign-in last answered somebody.</summary>
    public DbSet<OutsideGroupUse> OutsideGroupUses => Set<OutsideGroupUse>();

    /// <summary>Messages with buttons or a drop-down list that give people roles.</summary>
    public DbSet<DiscordRoleMenu> DiscordRoleMenus => Set<DiscordRoleMenu>();

    /// <summary>The roles on each role menu.</summary>
    public DbSet<DiscordRoleMenuRole> DiscordRoleMenuRoles => Set<DiscordRoleMenuRole>();

    /// <summary>The event alerts members can switch on from the sign-up page, each one a Discord role.</summary>
    public DbSet<EventAlertOption> EventAlertOptions => Set<EventAlertOption>();

    /// <summary>The Discord server's invite links and its vanity link, with the use count Modbot last accounted for.</summary>
    public DbSet<DiscordInviteLink> DiscordInviteLinks => Set<DiscordInviteLink>();

    /// <summary>Each person who joined the Discord server, with the invite they used when that was clear.</summary>
    public DbSet<DiscordInviteJoin> DiscordInviteJoins => Set<DiscordInviteJoin>();

    /// <summary>Saved pictures of the Discord server's roles and channels with their permissions.</summary>
    public DbSet<DiscordSnapshot> DiscordSnapshots => Set<DiscordSnapshot>();

    /// <summary>New staff members' trials: the buddy, the start date, and the note the buddy wrote.</summary>
    public DbSet<StaffTrial> StaffTrials => Set<StaffTrial>();

    /// <summary>The lines of each trial's checklist, with the answers and sign-offs.</summary>
    public DbSet<StaffTrialItem> StaffTrialItems => Set<StaffTrialItem>();

    /// <summary>The levels supporters pay at, each with the Discord role and the VRChat group role it gives.</summary>
    public DbSet<SupporterTier> SupporterTiers => Set<SupporterTier>();

    /// <summary>People who pay monthly through Ko-fi, and the roles Modbot gave them.</summary>
    public DbSet<Supporter> Supporters => Set<Supporter>();

    /// <summary>Each supporter payment taken in, so a repeated message counts once.</summary>
    public DbSet<SupporterPayment> SupporterPayments => Set<SupporterPayment>();

    /// <summary>The code each Discord account got from <c>/supporter-code</c>, to match their Ko-fi payment.</summary>
    public DbSet<SupporterCode> SupporterCodes => Set<SupporterCode>();

    /// <summary>Questions Modbot posts in Discord for members to vote on, open or closed.</summary>
    public DbSet<Vote> Votes => Set<Vote>();

    /// <summary>The options on each vote.</summary>
    public DbSet<VoteOption> VoteOptions => Set<VoteOption>();

    /// <summary>Each person's pick on a vote.</summary>
    public DbSet<VotePick> VotePicks => Set<VotePick>();

    /// <summary>
    /// Every message in the Discord server, in full (M5 spec §5.1). Partitioned by month; edits and
    /// deletes change the row, and a deleted message keeps it.
    /// </summary>
    public DbSet<DiscordMessage> DiscordMessages => Set<DiscordMessage>();

    /// <summary>Earlier texts of edited messages.</summary>
    public DbSet<DiscordMessageEdit> DiscordMessageEdits => Set<DiscordMessageEdit>();

    /// <summary>How far back each channel and thread has been read.</summary>
    public DbSet<DiscordReadBack> DiscordReadBacks => Set<DiscordReadBack>();

    /// <summary>The Discord server's members as last seen. Current state; the history is in <see cref="Events"/>.</summary>
    public DbSet<DiscordMember> DiscordMembers => Set<DiscordMember>();

    /// <summary>The Discord server's bans as last seen. Current state; the history is in <see cref="Events"/>.</summary>
    public DbSet<DiscordBan> DiscordBans => Set<DiscordBan>();

    /// <summary>VRChat group roles paired with Discord roles, and which side decides each (M5 §3.1).</summary>
    public DbSet<DiscordRolePair> DiscordRolePairs => Set<DiscordRolePair>();

    public DbSet<DiscordStaffRole> DiscordStaffRoles => Set<DiscordStaffRole>();

    public DbSet<DiscordStaffRoleState> DiscordStaffRoleStates => Set<DiscordStaffRoleState>();

    /// <summary>What Modbot copied from one platform to the other, and how the loop is broken (M5 §4.2).</summary>
    public DbSet<CopiedAction> CopiedActions => Set<CopiedAction>();

    /// <summary>Saved lists paired with Discord roles (roles from lists design).</summary>
    public DbSet<DiscordListRole> DiscordListRoles => Set<DiscordListRole>();

    /// <summary>Who each list pairing gave its role to, and has not taken back (roles from lists design §3).</summary>
    public DbSet<DiscordListRoleGiven> DiscordListRolesGiven => Set<DiscordListRoleGiven>();

    /// <summary>How far the role and ban sync have got. One row.</summary>
    public DbSet<DiscordSyncState> DiscordSyncState => Set<DiscordSyncState>();

    /// <summary>Planned events and their repeat rules (calendar design §2).</summary>
    public DbSet<CalendarEvent> CalendarEvents => Set<CalendarEvent>();

    /// <summary>Saved sets of event fields to make an event from (calendar templates plan).</summary>
    public DbSet<CalendarTemplate> CalendarTemplates => Set<CalendarTemplate>();

    public DbSet<CalendarCoverPicture> CalendarCoverPictures => Set<CalendarCoverPicture>();

    /// <summary>Videos kept for events' Bluesky posts until the posts go out.</summary>
    public DbSet<CalendarBlueskyVideo> CalendarBlueskyVideos => Set<CalendarBlueskyVideo>();

    /// <summary>The birthdays members set with <c>/birthday set</c>: a month and a day, no year.</summary>
    public DbSet<MemberBirthday> MemberBirthdays => Set<MemberBirthday>();

    /// <summary>The dates of events each person came to, for the member milestones.</summary>
    public DbSet<EventAttendee> EventAttendees => Set<EventAttendee>();

    /// <summary>The last visit, the latest return and the once-only marks of each person, for the member milestones.</summary>
    public DbSet<MemberMilestone> MemberMilestones => Set<MemberMilestone>();
    public DbSet<MemberPoint> MemberPoints => Set<MemberPoint>();

    /// <summary>Pictures members posted in Discord for the group gallery, waiting for staff or decided.</summary>
    public DbSet<GallerySubmission> GallerySubmissions => Set<GallerySubmission>();

    /// <summary>Posts Modbot sends to Discord and other sites at a time (posts design §2.2).</summary>
    public DbSet<Post> Posts => Set<Post>();

    /// <summary>Each time the channel was live on Twitch, as the poll saw it (Twitch design).</summary>
    public DbSet<TwitchStream> TwitchStreams => Set<TwitchStream>();

    /// <summary>Each site a post goes to, and how it went there.</summary>
    public DbSet<PostDestination> PostDestinations => Set<PostDestination>();

    /// <summary>Messages to everyone in one of the group's instances, sent now or at a time.</summary>
    public DbSet<VRChatAnnouncement> VRChatAnnouncements => Set<VRChatAnnouncement>();

    /// <summary>Dates of repeating events cancelled or changed on their own (calendar design §2.2).</summary>
    public DbSet<CalendarDateChange> CalendarDateChanges => Set<CalendarDateChange>();

    /// <summary>Where each event is published and what was last written there (calendar design §3).</summary>
    public DbSet<CalendarEventPlace> CalendarEventPlaces => Set<CalendarEventPlace>();

    public DbSet<CalendarOldPost> CalendarOldPosts => Set<CalendarOldPost>();

    /// <summary>The dates whose channel post has pinged the event's role (calendar design §3.3.1).</summary>
    public DbSet<CalendarRolePing> CalendarRolePings => Set<CalendarRolePing>();

    /// <summary>The entries Modbot put on the Twitch schedule, an event having many (Twitch schedule plan §4.7).</summary>
    public DbSet<CalendarTwitchEntryRow> CalendarTwitchEntries => Set<CalendarTwitchEntryRow>();

    /// <summary>One row per occurrence whose instance Modbot tried to open (calendar design §4).</summary>
    public DbSet<CalendarOpening> CalendarOpenings => Set<CalendarOpening>();

    /// <summary>How many people were interested in each date of an event when it started, on Discord and on VRChat.</summary>
    public DbSet<CalendarInterest> CalendarInterests => Set<CalendarInterest>();

    /// <summary>The people each opened occurrence invites, in order (calendar auto-invite design).</summary>
    public DbSet<CalendarInvite> CalendarInvites => Set<CalendarInvite>();

    /// <summary>Who Modbot has learned is a friend of its VRChat account, or not (calendar auto-invite design §3.1).</summary>
    public DbSet<VRChatFriend> VRChatFriends => Set<VRChatFriend>();

    /// <summary>Who asked for event invites through <c>/me</c>, or stopped them (calendar auto-invite design §2.1).</summary>
    public DbSet<EventInviteChoice> EventInviteChoices => Set<EventInviteChoice>();

    /// <summary>Members' reminders for one date of an event, from <c>/remindme</c> (Discord commands design §3.5).</summary>
    public DbSet<EventReminder> EventReminders => Set<EventReminder>();

    /// <summary>Members' wishes to hear before events of a category, or one event (event alerts design §4).</summary>
    public DbSet<EventAlertSignup> EventAlertSignups => Set<EventAlertSignup>();

    /// <summary>How each member wants to be told, when both ways are on.</summary>
    public DbSet<EventAlertMember> EventAlertMembers => Set<EventAlertMember>();

    /// <summary>The event dates that have been alerted: the promise that a date alerts once.</summary>
    public DbSet<EventAlert> EventAlerts => Set<EventAlert>();

    /// <summary>One member's alert for one alerted date.</summary>
    public DbSet<EventAlertDelivery> EventAlertDeliveries => Set<EventAlertDelivery>();

    /// <summary>What members told the mods with <c>/report</c> and Report to mods (Discord commands design §3.4).</summary>
    public DbSet<MemberReport> MemberReports => Set<MemberReport>();

    /// <summary>The calendar feed's secret link. One row.</summary>
    public DbSet<CalendarFeed> CalendarFeeds => Set<CalendarFeed>();

    /// <summary>Lists of worlds for an event to pick its world from (world lists design).</summary>
    public DbSet<WorldList> WorldLists => Set<WorldList>();

    /// <summary>The worlds in each list, with the players each is for.</summary>
    public DbSet<WorldListItem> WorldListItems => Set<WorldListItem>();

    /// <summary>Each list's shuffle for each event: this round's order and what has been played.</summary>
    public DbSet<WorldListShuffle> WorldListShuffles => Set<WorldListShuffle>();

    /// <summary>The categories admins made for events, on top of VRChat's own list.</summary>
    public DbSet<CalendarCategory> CalendarCategories => Set<CalendarCategory>();

    /// <summary>Worlds picked from a list, for a date or as the next game.</summary>
    public DbSet<WorldPick> WorldPicks => Set<WorldPick>();

    /// <summary>Giveaways, with their rules, exclusions and weighting (giveaways design §3).</summary>
    public DbSet<Giveaway> Giveaways => Set<Giveaway>();

    /// <summary>Each giveaway's Discord post and what was last written to it.</summary>
    public DbSet<GiveawayPost> GiveawayPosts => Set<GiveawayPost>();

    /// <summary>Reactions on a giveaway's post: who entered, and who took it back.</summary>
    public DbSet<GiveawayEntry> GiveawayEntries => Set<GiveawayEntry>();

    /// <summary>Draws. Written once, never changed, never re-run in place (giveaways design §5.3).</summary>
    public DbSet<GiveawayDraw> GiveawayDraws => Set<GiveawayDraw>();

    /// <summary>Each draw's frozen entrant list, with every weight (giveaways design §5.1).</summary>
    public DbSet<GiveawayEntrant> GiveawayEntrants => Set<GiveawayEntrant>();

    /// <summary>Saved lists: a name and a rule tree, asked again whenever one is opened (lists design).</summary>
    public DbSet<SavedList> SavedLists => Set<SavedList>();

    /// <summary>The other groups this one works with, kept by staff (partner tracker).</summary>
    public DbSet<Partner> Partners => Set<Partner>();

    /// <summary>What staff sent the admins: bugs, ideas and changes, kept on this server only (feedback design).</summary>
    public DbSet<FeedbackItem> Feedback => Set<FeedbackItem>();

    /// <summary>The words staff explain on the Terms and rules page, answered by <c>/term</c>.</summary>
    public DbSet<GlossaryTerm> GlossaryTerms => Set<GlossaryTerm>();

    /// <summary>The community's rules for members, kept on the Terms and rules page and answered by <c>/rule</c>.</summary>
    public DbSet<ServerRule> ServerRules => Set<ServerRule>();

    /// <summary>
    /// Modbot's own log, so it can be read in the app without Seq or a disk. Written only by
    /// <c>DatabaseLogSink</c>; outbound API traffic is left out.
    /// </summary>
    public DbSet<LogEntry> Logs => Set<LogEntry>();

    /// <summary>What Modbot watches about itself, and what each check last said.</summary>
    public DbSet<HealthWatch> HealthWatches => Set<HealthWatch>();

    public DbSet<HealthAlertSettings> HealthAlertSettings => Set<HealthAlertSettings>();

    /// <summary>Every backup run, newest last (scheduled backups plan).</summary>
    public DbSet<BackupRun> BackupRuns => Set<BackupRun>();

    /// <summary>The bans that count towards a person's ban limit.</summary>
    public DbSet<BanLimitBan> BanLimitBans => Set<BanLimitBan>();

    /// <summary>Who is locked by the ban limit, and from when their bans count again.</summary>
    public DbSet<BanLimitPerson> BanLimitPeople => Set<BanLimitPerson>();

    /// <summary>The staff accounts the health emails go to.</summary>
    public DbSet<HealthAlertRecipient> HealthAlertRecipients => Set<HealthAlertRecipient>();

    /// <summary>Everything Modbot has decided somebody should be told (foundation §4.5).</summary>
    public DbSet<NotificationRecord> Notifications => Set<NotificationRecord>();

    /// <summary>Who each notification was addressed to, and whether they have seen it.</summary>
    public DbSet<NotificationForPerson> NotificationsForPeople => Set<NotificationForPerson>();

    /// <summary>What each channel did with each notification.</summary>
    public DbSet<NotificationSend> NotificationSends => Set<NotificationSend>();

    /// <summary>What each person wants on each channel. A row exists only where somebody changed something.</summary>
    public DbSet<NotificationChoice> NotificationChoices => Set<NotificationChoice>();

    public DbSet<NotificationSettings> NotificationSettings => Set<NotificationSettings>();

    /// <summary>
    /// Reads the singleton, creating it on first call. Every caller uses this rather than
    /// querying <see cref="Settings"/> directly, so "the row might not exist yet" is handled once.
    /// </summary>
    public async Task<Settings> GetSettingsAsync(CancellationToken ct = default)
    {
        var settings = await Settings.FirstOrDefaultAsync(s => s.Id == 1, ct);
        if (settings is not null)
            return settings;

        settings = new Settings { Id = 1 };
        Settings.Add(settings);

        try
        {
            await SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Another caller made the row between our read and our write (two parts starting on an empty
            // database); theirs is the row, so drop ours and read it.
            Entry(settings).State = EntityState.Detached;
            return await Settings.FirstAsync(s => s.Id == 1, ct);
        }

        return settings;
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Every DateTimeOffset reaches PostgreSQL as UTC. Npgsql refuses any other offset for a
        // "timestamp with time zone" -- the column holds an instant, not a clock reading -- and
        // the values that arrive here are not all UTC: the companion reports what VRChat's
        // log says, and VRChat's log is in the player's local time. The first live client batch
        // failed the fact writer's dedup lookup with "Cannot write DateTimeOffset with
        // Offset=-05:00". Converting at the boundary means no caller has to remember, and it
        // applies to query parameters compared against these columns as well as to writes.
        configurationBuilder.Properties<DateTimeOffset>()
            .HaveConversion<UtcDateTimeOffsetConverter>();

        base.ConfigureConventions(configurationBuilder);
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        // Postgres convention, applied here rather than at every call site so no construction path
        // -- host, tests, `dotnet ef` -- can accidentally produce a differently-named schema.
        // Without it EF emits "OnboardingComplete", which needs double-quoting in every
        // hand-written SQL statement, and the fact log's partitioning is hand-written SQL.
        optionsBuilder.UseSnakeCaseNamingConvention();

        // Same reason: Postgres refuses a null character in text and jsonb alike, and the one
        // writer that forgot would stall its whole queue on the first bio that had one.
        optionsBuilder.AddInterceptors(NullCharacterInterceptor.Instance);

        // The searchable form of every display name and username is written beside the name
        // itself, here rather than at each of the syncs, links and seeders that write one.
        optionsBuilder.AddInterceptors(SearchableNamesInterceptor.Instance);

        // Same reason again: the line EF writes for every statement belongs at Debug on every
        // construction path, not only the host's. It was configured at the host's AddDbContext
        // until 2026-09-18, which left the test suites and `dotnet ef` narrating their own SQL.
        optionsBuilder.LogQueriesAtDebug();

        base.OnConfiguring(optionsBuilder);
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<Settings>(entity =>
        {
            entity.ToTable("settings", t =>
                t.HasCheckConstraint("ck_settings_singleton", "id = 1"));

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            // Plain words in the database as well as in code (PlainNamesInSchema migration). The
            // one-off walk through existing history is the "catch-up"; the tail poll's unread
            // window is the "backlog". Somebody reading the table should not need a glossary.
            entity.Property(e => e.DiscordOAuthClientId).HasColumnName("discord_oauth_client_id");
            entity.Property(e => e.DiscordOAuthClientSecretEncrypted).HasColumnName("discord_oauth_client_secret_encrypted");
            entity.Property(e => e.BlueskyOAuthSignedIn).HasColumnName("bluesky_oauth_signed_in");
            entity.Property(e => e.BlueskyOAuthKeyEncrypted).HasColumnName("bluesky_oauth_key_encrypted");
            entity.Property(e => e.BlueskyOAuthPendingEncrypted).HasColumnName("bluesky_oauth_pending_encrypted");
            entity.Property(e => e.AuditLogCatchUpOffset).HasColumnName("audit_log_catch_up_offset");
            entity.Property(e => e.AuditLogCatchUpComplete).HasColumnName("audit_log_catch_up_complete");
            entity.Property(e => e.AuditLogCatchUpVersion).HasColumnName("audit_log_catch_up_version");
            entity.Property(e => e.AuditLogBacklogOffset).HasColumnName("audit_log_backlog_offset");
            entity.Property(e => e.PretendVRChat).HasColumnName("pretend_vrchat");

            // The one setting that ships on. The database default matters as well as the C# one:
            // the column is added to a row that already exists, and without it every Modbot that
            // upgraded would silently have the listing off.
            entity.Property(e => e.SharePublicInstances).HasDefaultValue(true);

            // Backups: off, but with the plan's defaults written into the row that exists already,
            // so turning them on later starts from daily at 03:00, newest 14 kept.
            entity.Property(e => e.BackupsWhere).HasMaxLength(16).HasDefaultValue(BackupPlaces.Automatic);
            entity.Property(e => e.BackupsEvery).HasMaxLength(16).HasDefaultValue(BackupPeriods.Day);
            entity.Property(e => e.BackupsAtHour).HasDefaultValue(Entities.Settings.DefaultBackupsAtHour);
            entity.Property(e => e.BackupsKeep).HasDefaultValue(Entities.Settings.DefaultBackupsKeep);
            entity.Property(e => e.BackupsFolder).HasMaxLength(500);
            entity.Property(e => e.BackupsRecoveryPublicKey).HasMaxLength(200);
            entity.Property(e => e.BackupsS3Bucket).HasMaxLength(200);
            entity.Property(e => e.BackupsS3Endpoint).HasMaxLength(500);
            entity.Property(e => e.BackupsS3AccessKeyId).HasMaxLength(200);
            entity.Property(e => e.BackupsS3Region).HasMaxLength(64);
            entity.Property(e => e.BackupsS3Prefix).HasMaxLength(200);

            // Ban limits are on for the row that exists already, with the plan's numbers.
            entity.Property(e => e.BanLimitsOn).HasDefaultValue(true);
            entity.Property(e => e.BanLimitsPerHour).HasDefaultValue(Entities.Settings.DefaultBanLimitsPerHour);
            entity.Property(e => e.BanLimitsPerDay).HasDefaultValue(Entities.Settings.DefaultBanLimitsPerDay);
            entity.Property(e => e.BanLimitsChannelId).HasMaxLength(32);

            // On for the row that exists already: nothing goes out without a person ticking it on
            // a post, and the calendar's one-off Discord posts were already on (posts design §4.6).
            entity.Property(e => e.DiscordPostsOn).HasDefaultValue(true);
            entity.Property(e => e.VRChatPostsOn).HasDefaultValue(true);

            // Off, for the row that exists already as much as for a new one.
            entity.Property(e => e.DiscordGateMode).HasMaxLength(16).HasDefaultValue(DiscordGateModes.Off);
            entity.Property(e => e.DiscordSnapshotSchedule).HasMaxLength(16).HasDefaultValue(DiscordSnapshotSchedules.Off);
            entity.Property(e => e.NewStaffTasks).HasColumnType("jsonb");
            entity.Property(e => e.NewStaffSignOffs).HasColumnType("jsonb");
            entity.Property(e => e.StaffRemindersChannelId).HasMaxLength(32);

            // Off, and sent as a direct message, for the row that exists already.
            entity.Property(e => e.DiscordWelcomeVia).HasMaxLength(16).HasDefaultValue(DiscordWelcomeWhere.DirectMessage);

            // Event alerts (event alerts design §3): off for the row that exists already, but direct
            // messages and the hour are what turning them on should find, so they are written out.
            entity.Property(e => e.EventAlertsDirectMessage).HasDefaultValue(true);
            entity.Property(e => e.EventAlertsMinutesBefore).HasDefaultValue(EventAlertSettings.DefaultMinutesBefore);
        });

        builder.Entity<ProtectorKey>(entity =>
        {
            entity.ToTable("protector_key", t =>
                t.HasCheckConstraint("ck_protector_key_singleton", "id = 1"));

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
        });

        builder.Entity<ModbotUser>(entity =>
        {
            entity.ToTable("modbot_user");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Username).HasMaxLength(64);
            entity.Property(e => e.UsernameNormalized).HasMaxLength(64);

            // The uniqueness that matters is on the normalised form: without it "Alice" and
            // "alice" are two accounts, and which one a login reaches depends on collation.
            entity.HasIndex(e => e.UsernameNormalized).IsUnique();

            entity.Property(e => e.Email).HasMaxLength(256);

            // One address, one account (accounts and access design §4.5). Stored lower-cased by
            // EmailAddress.Normalize, so a plain unique index over the column *is* the
            // case-insensitive rule -- no expression index, no second column to keep in step.
            // Filtered to non-null because deployments set up before the address was required
            // still hold accounts without one, and those must keep signing in.
            entity.HasIndex(e => e.Email).IsUnique().HasFilter("email IS NOT NULL");

            // VRChat ids are opaque (spec 3.1.1): text, no length assumption. Unique because one
            // VRChat account is one person, and two Modbot accounts claiming it would make the
            // attribution the link exists for ambiguous. Nulls do not collide in PostgreSQL.
            entity.Property(e => e.VRChatUserId).HasColumnType("text");
            entity.Property(e => e.VRChatLinkPendingUserId).HasColumnType("text");
            entity.Property(e => e.VRChatDisplayName).HasMaxLength(128);
            entity.Property(e => e.VRChatLinkCode).HasMaxLength(32);
            entity.HasIndex(e => e.VRChatUserId).IsUnique();

            // One proven Discord account, one Modbot account (accounts and access design §4.6):
            // the bot acts as whichever account proved it. Filtered to proven ids because ids typed
            // in before proving existed were never checked, and two accounts may hold the same
            // one; those count for nobody once typed ids stop counting (StaffDiscord).
            entity.Property(e => e.DiscordUserId).HasColumnType("text");
            entity.Property(e => e.DiscordUsername).HasMaxLength(64);

            // A short list of page names; read whole and written whole, never searched.
            entity.Property(e => e.PinnedPages).HasColumnType("jsonb");
            entity.HasIndex(e => e.DiscordUserId).IsUnique().HasFilter("discord_verified_at IS NOT NULL");
        });

        builder.Entity<ModbotRole>(entity =>
        {
            entity.ToTable("modbot_role");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Name).HasMaxLength(64);
            entity.Property(e => e.NameNormalized).HasMaxLength(64);
            entity.Property(e => e.Description).HasMaxLength(256);

            // Same reasoning as usernames: "Moderator" and "moderator" must be one role.
            entity.HasIndex(e => e.NameNormalized).IsUnique();
        });

        builder.Entity<ModbotUserRole>(entity =>
        {
            entity.ToTable("modbot_user_role");

            entity.HasKey(e => new { e.UserId, e.RoleId });

            entity.HasOne(e => e.User)
                .WithMany(u => u.Roles)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            // Restrict, not cascade: deleting a role that people still hold is refused by the
            // service, and the database agrees rather than quietly stripping their access.
            entity.HasOne(e => e.Role)
                .WithMany(r => r.Users)
                .HasForeignKey(e => e.RoleId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<OneTimeLink>(entity =>
        {
            entity.ToTable("modbot_one_time_link");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.TokenHash).HasMaxLength(64);
            entity.Property(e => e.RoleIds).HasColumnType("jsonb");

            // Every use of a link is a lookup by hash, and two links must never share one.
            entity.HasIndex(e => e.TokenHash).IsUnique();

            // "This account's outstanding reset links" and "who created this invite" are the
            // other two questions asked of the table.
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.CreatedByUserId);
        });

        builder.Entity<Webhook>(entity =>
        {
            entity.ToTable("api_webhook");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Name).HasMaxLength(64);
            entity.Property(e => e.Url).HasMaxLength(2048);
            entity.Property(e => e.EventTypes).HasColumnType("jsonb");
            entity.Property(e => e.SubjectIds).HasColumnType("jsonb");
            entity.Property(e => e.LastError).HasMaxLength(512);
            entity.Property(e => e.DisabledReason).HasMaxLength(640);

            entity.HasIndex(e => e.CreatedByUserId);
        });

        builder.Entity<EmailQueueEntry>(entity =>
        {
            entity.ToTable("email_queue");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Kind).HasMaxLength(16);
            entity.Property(e => e.ToAddress).HasMaxLength(320);
            entity.Property(e => e.Subject).HasMaxLength(256);
            entity.Property(e => e.State).HasMaxLength(16);
            entity.Property(e => e.LastError).HasMaxLength(512);

            // "How many went out in the last 24 hours", asked on every send.
            entity.HasIndex(e => new { e.State, e.SentAt });

            // "What goes next": account email first, then oldest first.
            entity.HasIndex(e => new { e.State, e.Kind, e.QueuedAt });
        });

        builder.Entity<WebhookDelivery>(entity =>
        {
            entity.ToTable("api_webhook_delivery");

            entity.HasKey(e => e.Id);

            entity.Property(e => e.EventId).HasMaxLength(64);
            entity.Property(e => e.EventType).HasMaxLength(128);
            entity.Property(e => e.Error).HasMaxLength(512);
            entity.Property(e => e.Outcome).HasMaxLength(16);

            // Deleting a webhook takes its log with it; the facts keep the record that it existed.
            entity.HasOne<Webhook>()
                .WithMany()
                .HasForeignKey(e => e.WebhookId)
                .OnDelete(DeleteBehavior.Cascade);

            // "The last fifty attempts for this webhook", newest first.
            entity.HasIndex(e => new { e.WebhookId, e.Id });
        });

        builder.Entity<ApiKey>(entity =>
        {
            entity.ToTable("api_key");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Name).HasMaxLength(64);
            entity.Property(e => e.Start).HasMaxLength(16);
            entity.Property(e => e.KeyHash).HasMaxLength(64);

            // Every request made with a key is a lookup by this hash, and two keys must never
            // share one.
            entity.HasIndex(e => e.KeyHash).IsUnique();
            entity.HasIndex(e => e.CreatedByUserId);
        });

        builder.Entity<Import>(entity =>
        {
            entity.ToTable("import");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Source).HasMaxLength(Import.MaxSourceLength);
            entity.Property(e => e.FileName).HasMaxLength(Import.MaxFileNameLength);
            // Rows that already exist ran before records could be mapped, so they wrote the
            // legacy Import source and the list should keep saying so. New rows always set it.
            entity.Property(e => e.SeenBy).HasDefaultValue(FactSource.Import);
            // True, not EF's false for a new bool: every import that already ran did skip what
            // Modbot already knew, and a row reading "off" would misreport what it did.
            entity.Property(e => e.Dedup).HasDefaultValue(true);
            entity.Property(e => e.StartedByName).HasMaxLength(64);
            entity.Property(e => e.Rejections).HasColumnType("jsonb");

            // The job's poll: the oldest queued import. Small table, but the poll runs every
            // few seconds for the life of the process.
            entity.HasIndex(e => new { e.Status, e.CreatedAt })
                .HasDatabaseName("ix_import_status");
        });

        builder.Entity<ImportRecord>(entity =>
        {
            entity.ToTable("import_record");

            // The idempotency rule itself (import design §6): one key per source label.
            entity.HasKey(e => new { e.Source, e.Key });

            entity.Property(e => e.Source).HasMaxLength(Import.MaxSourceLength);
            entity.Property(e => e.Key).HasMaxLength(ImportRecord.MaxKeyLength);
            entity.Property(e => e.SubjectId).HasColumnType("text");

            // Purge-user erases a person's rows here as well as their facts.
            entity.HasIndex(e => new { e.SubjectPlatform, e.SubjectId })
                .HasDatabaseName("ix_import_record_subject");
        });

        builder.Entity<McpClient>(entity =>
        {
            entity.ToTable("mcp_client");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Name).HasMaxLength(128);
            entity.Property(e => e.SecretHash).HasMaxLength(64);
            entity.Property(e => e.ClientUri).HasMaxLength(512);
            entity.Property(e => e.RedirectUris).HasColumnType("jsonb");
            entity.Property(e => e.MetadataUrl).HasMaxLength(2048);

            // An app that identifies itself by its published document is one row per address.
            entity.HasIndex(e => e.MetadataUrl).IsUnique();
        });

        builder.Entity<McpAuthorizationCode>(entity =>
        {
            entity.ToTable("mcp_authorization_code");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.CodeHash).HasMaxLength(64);
            entity.Property(e => e.RedirectUri).HasMaxLength(2048);
            entity.Property(e => e.CodeChallenge).HasMaxLength(128);
            entity.Property(e => e.Resource).HasMaxLength(2048);
            entity.Property(e => e.Scope).HasMaxLength(256);

            // The exchange looks a code up by its hash, once.
            entity.HasIndex(e => e.CodeHash).IsUnique();
        });

        builder.Entity<McpGrant>(entity =>
        {
            entity.ToTable("mcp_grant");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Scope).HasMaxLength(256);
            entity.Property(e => e.AccessTokenHash).HasMaxLength(64);
            entity.Property(e => e.RefreshTokenHash).HasMaxLength(64);

            entity.HasOne(e => e.Client)
                .WithMany()
                .HasForeignKey(e => e.ClientId)
                .OnDelete(DeleteBehavior.Cascade);

            // Every MCP request resolves a grant by its access token's hash; a refresh by the
            // other. Neither may be shared by two grants.
            entity.HasIndex(e => e.AccessTokenHash).IsUnique();
            entity.HasIndex(e => e.RefreshTokenHash).IsUnique();

            // The connections list is "this person's grants".
            entity.HasIndex(e => e.UserId);
        });

        builder.Entity<CompanionDeviceRecord>(entity =>
        {
            entity.ToTable("companion_device");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.TokenHash).HasMaxLength(128);
            entity.Property(e => e.CompanionVersion).HasMaxLength(32);
            entity.Property(e => e.Platform).HasMaxLength(32);

            // Every authenticated client request resolves a device by this hash, so it is the one
            // index that has to exist. Unique because two devices sharing a token would make
            // "revoke that install" ambiguous.
            entity.HasIndex(e => e.TokenHash).IsUnique();
        });

        builder.Entity<CompanionHealthRecord>(entity =>
        {
            entity.ToTable("companion_health");

            entity.HasKey(e => e.DeviceId);
            entity.Property(e => e.DeviceId).ValueGeneratedNever();

            entity.Property(e => e.LogReading).HasMaxLength(32);
            entity.Property(e => e.Clips).HasMaxLength(32);
            entity.Property(e => e.Microphone).HasMaxLength(32);
            entity.Property(e => e.Overlay).HasMaxLength(32);
            entity.Property(e => e.LiveLink).HasMaxLength(32);

            // A device is revoked, never deleted, so its health row outlives it until retention.
            entity.HasOne<CompanionDeviceRecord>().WithMany().HasForeignKey(e => e.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<CompanionErrorRecord>(entity =>
        {
            entity.ToTable("companion_error");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();

            entity.Property(e => e.Level).HasMaxLength(16);
            entity.Property(e => e.Area).HasMaxLength(32);
            entity.Property(e => e.What).HasMaxLength(120);
            entity.Property(e => e.Kind).HasMaxLength(64);

            // "This device's latest lines" and "lines older than 30 days" are the only two reads.
            entity.HasIndex(e => new { e.DeviceId, e.At });
            entity.HasIndex(e => e.At);

            entity.HasOne<CompanionDeviceRecord>().WithMany().HasForeignKey(e => e.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<CompanionPairingCodeRecord>(entity =>
        {
            entity.ToTable("companion_pairing_code");

            entity.HasKey(e => e.CodeHash);
            entity.Property(e => e.CodeHash).HasMaxLength(128);
        });

        builder.Entity<EvidenceBlob>(entity =>
        {
            entity.ToTable("modbot_evidence_blob");

            // Keyed on the hash because the store is content-addressed: the same bytes uploaded
            // twice are one object and one row, cited by two reports.
            entity.HasKey(e => e.Hash);
            entity.Property(e => e.Hash).HasMaxLength(64);

            entity.Property(e => e.ContentType).HasMaxLength(128);
            entity.Property(e => e.FileName).HasMaxLength(256);
            entity.Property(e => e.UploaderId).HasMaxLength(128);
            entity.Property(e => e.DestroyedBy).HasMaxLength(128);
            entity.Property(e => e.DestroyedReason).HasMaxLength(512);

            entity.Property(e => e.ClipWorldId).HasMaxLength(128);
            entity.Property(e => e.ClipInstanceId).HasMaxLength(256);
            entity.Property(e => e.ClipSavedById).HasMaxLength(128);
            entity.Property(e => e.ClipSavedByName).HasMaxLength(128);
        });

        builder.Entity<EvidenceClipText>(entity =>
        {
            entity.ToTable("modbot_evidence_clip_text");

            // One per clip, found by the clip's hash. Resending replaces the words.
            entity.HasKey(e => e.Hash);
            entity.Property(e => e.Hash).HasMaxLength(64);

            // The most the server takes, kept as a column limit too.
            entity.Property(e => e.Text).HasMaxLength(EvidenceClipText.MostCharacters);
        });

        builder.Entity<EvidenceAttachment>(entity =>
        {
            entity.ToTable("modbot_evidence_attachment");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Hash).HasMaxLength(64);
            entity.Property(e => e.CaseId).HasMaxLength(128);
            entity.Property(e => e.AttachedByName).HasMaxLength(64);
            entity.Property(e => e.FileName).HasMaxLength(256);
            entity.Property(e => e.TakenOffByName).HasMaxLength(64);

            // Rendering a case file is "every file this case file holds or held", and it must not
            // scan.
            entity.HasIndex(e => e.CaseId).HasDatabaseName("ix_evidence_attachment_case");

            // "Which case files hold this file" is asked before every destroy.
            entity.HasIndex(e => e.Hash).HasDatabaseName("ix_evidence_attachment_hash");

            // A case file holds a file once. Putting one back after it was taken off is a new row,
            // so the rule only covers the rows that are still on.
            entity.HasIndex(e => new { e.Hash, e.CaseId })
                .IsUnique()
                .HasDatabaseName("ux_evidence_attachment_on")
                .HasFilter("taken_off_at IS NULL");
        });

        builder.Entity<VRChatUser>(entity =>
        {
            entity.ToTable("vrchat_user");

            // Keyed on VRChat's own id, which is opaque text with no length assumption
            // (spec 3.1.1): legacy ids follow no structure at all.
            entity.HasKey(e => e.UserId);
            entity.Property(e => e.UserId).HasColumnType("text");

            // User-authored text, and VRChat's own caps on it have moved before. Unbounded text
            // rather than a guessed varchar that would one day reject a real profile.
            entity.Property(e => e.DisplayName).HasColumnType("text");
            entity.Property(e => e.DisplayNameSearchable).HasColumnType("text");
            entity.Property(e => e.Bio).HasColumnType("text");
            entity.Property(e => e.StatusDescription).HasColumnType("text");
            entity.Property(e => e.Pronouns).HasColumnType("text");
            entity.Property(e => e.IconUrl).HasColumnType("text");
            entity.Property(e => e.BannerUrl).HasColumnType("text");
            entity.Property(e => e.RepresentedGroupId).HasColumnType("text");
            entity.Property(e => e.RepresentedGroupName).HasColumnType("text");
            entity.Property(e => e.RepresentedGroupIconUrl).HasColumnType("text");
            entity.Property(e => e.Status).HasMaxLength(32);
            entity.Property(e => e.LastPlatform).HasMaxLength(128);
            entity.Property(e => e.AgeVerificationStatus).HasMaxLength(32);
            entity.Property(e => e.Is18PlusVerifiedSource).HasMaxLength(16);
            entity.Property(e => e.RefreshError).HasMaxLength(512);
            entity.Property(e => e.UserReadError).HasMaxLength(512);

            // The snake-case convention would write "is18_plus_verified"; the digit belongs to
            // the next word, not the previous one, and somebody grepping the schema for the flag
            // should find it by the name the design uses.
            entity.Property(e => e.Is18PlusVerified).HasColumnName("is_18_plus_verified");
            entity.Property(e => e.Is18PlusVerifiedAt).HasColumnName("is_18_plus_verified_at");
            entity.Property(e => e.Is18PlusVerifiedSource).HasColumnName("is_18_plus_verified_source");
            entity.Property(e => e.Is18PlusVerifiedByUserId).HasColumnName("is_18_plus_verified_by_user_id");

            // The refresh queue is ordered on these two (user profile sync design §3.2), and a
            // 150,000-row table asked "who is oldest" once a second must not scan.
            entity.HasIndex(e => e.LastRefreshedAt).HasDatabaseName("ix_vrchat_user_last_refreshed");
            entity.HasIndex(e => e.LastSeenAt).HasDatabaseName("ix_vrchat_user_last_seen");

            // The same question for the rarer read: who has not had their user object read for a
            // week. Asked once a minute over the whole table, so it must not scan either.
            entity.HasIndex(e => e.LastUserReadAt).HasDatabaseName("ix_vrchat_user_last_user_read");
        });

        builder.Entity<VRChatWorld>(entity =>
        {
            entity.ToTable("vrchat_world");

            // VRChat's id, opaque text with no length assumption (spec 3.1.1).
            entity.HasKey(e => e.WorldId);
            entity.Property(e => e.WorldId).HasColumnType("text");

            // Author-written, and VRChat's caps on these have moved before.
            entity.Property(e => e.Name).HasColumnType("text");
            entity.Property(e => e.Description).HasColumnType("text");
            entity.Property(e => e.AuthorId).HasColumnType("text");
            entity.Property(e => e.AuthorName).HasColumnType("text");
            entity.Property(e => e.ImageUrl).HasColumnType("text");
            entity.Property(e => e.ThumbnailImageUrl).HasColumnType("text");
            entity.Property(e => e.ReleaseStatus).HasMaxLength(32);
            entity.Property(e => e.RefreshError).HasMaxLength(512);

            // The sweep asks "which worlds still have no name", and once a group has settled
            // almost none do, so the index covers only those.
            entity.HasIndex(e => e.FirstSeenAt)
                .HasDatabaseName("ix_vrchat_world_unnamed")
                .HasFilter("last_refreshed_at IS NULL");
        });

        builder.Entity<InstanceHeadCount>(entity =>
        {
            entity.ToTable("instance_head_count");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).UseIdentityAlwaysColumn();
            entity.Property(e => e.Source).HasMaxLength(8);

            // Rows belong to their instance and go with it. Instances are never deleted in normal running,
            // but a test reset or an operator's clean-up must not be blocked by the history.
            entity.HasOne<VRChatInstance>()
                .WithMany()
                .HasForeignKey(e => e.InstanceId)
                .OnDelete(DeleteBehavior.Cascade);

            // "How full was this instance, and when", in order -- the question the Live page and the
            // instance popup ask.
            entity.HasIndex(e => new { e.InstanceId, e.CountedAt })
                .HasDatabaseName("ix_instance_head_count_instance");

            // "Every count taken between these two moments", whichever instance -- the Instances
            // page's activity line and its peaks. The table grows with every change in every open
            // instance forever, so that read must be an index range and never a scan.
            entity.HasIndex(e => e.CountedAt)
                .HasDatabaseName("ix_instance_head_count_time");
        });

        builder.Entity<WorldHeadCount>(entity =>
        {
            entity.ToTable("world_head_count");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).UseIdentityAlwaysColumn();

            // VRChat's ids are opaque text here, as everywhere else Modbot stores one.
            entity.Property(e => e.WorldId).HasColumnType("text");

            // Kept exactly as VRChat sent it; jsonb so a query can take it apart where it lies.
            entity.Property(e => e.Instances).HasColumnType("jsonb");

            // "Every read of this world while this instance was open" -- the popup's one question.
            entity.HasIndex(e => new { e.WorldId, e.CountedAt })
                .HasDatabaseName("ix_world_head_count_world");
        });

        builder.Entity<OtherInstanceName>(entity =>
        {
            entity.ToTable("other_instance_name");

            // The location as the world's list carried it: opaque text, the key a popup looks up by.
            entity.HasKey(e => e.Location);
            entity.Property(e => e.Location).HasColumnType("text");

            // Written by whoever opened the instance, and VRChat's caps on it have moved before.
            entity.Property(e => e.Name).HasColumnType("text");
        });

        builder.Entity<OtherGroupName>(entity =>
        {
            entity.ToTable("other_group_name");

            entity.HasKey(e => e.GroupId);
            entity.Property(e => e.GroupId).HasColumnType("text");
            entity.Property(e => e.Name).HasColumnType("text");
        });

        builder.Entity<GroupMemberCount>(entity =>
        {
            entity.ToTable("group_member_count");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).UseIdentityAlwaysColumn();

            // VRChat's ids are opaque text here, as everywhere else Modbot stores one.
            entity.Property(e => e.GroupId).HasColumnType("text");

            // Every read is "this group's readings between two times, in order", and the pruner's
            // delete is "everything before a time".
            entity.HasIndex(e => new { e.GroupId, e.CountedAt })
                .HasDatabaseName("ix_group_member_count_group_time");
        });

        builder.Entity<VRChatInstance>(entity =>
        {
            entity.ToTable("vrchat_instance");

            // Modbot's own id, because VRChat's instance numbers are reissued (see the entity).
            entity.HasKey(e => e.Id);

            entity.Property(e => e.Location).HasColumnType("text");
            entity.Property(e => e.WorldId).HasColumnType("text");
            entity.Property(e => e.VRChatInstanceId).HasColumnType("text");
            entity.Property(e => e.GroupId).HasColumnType("text");
            entity.Property(e => e.Type).HasMaxLength(32);
            entity.Property(e => e.GroupAccessType).HasMaxLength(32);
            entity.Property(e => e.Region).HasMaxLength(32);
            entity.Property(e => e.Name).HasColumnType("text");
            entity.Property(e => e.ClosedBy).HasMaxLength(16);
            entity.Property(e => e.HeadCountSource).HasMaxLength(8);

            // Discord ids are long numbers Modbot never does arithmetic on, so they are text --
            // the same choice the moderation log channel setting already makes.
            entity.Property(e => e.AnnouncementMessageId).HasColumnType("text");
            entity.Property(e => e.AnnouncementChannelId).HasColumnType("text");

            // The question asked on every single presence report, thousands of times an hour:
            // "is there an open instance at this location?" It must be an index seek, and because
            // open instances are a tiny fraction of all instances ever, the filter keeps it that way.
            entity.HasIndex(e => new { e.Location, e.LastSeenAt })
                .HasDatabaseName("ix_vrchat_instance_open")
                .HasFilter("closed_at IS NULL");

            // "Which instances did this world have, newest first" -- the world's own history page.
            entity.HasIndex(e => new { e.WorldId, e.OpenedAt })
                .HasDatabaseName("ix_vrchat_instance_world")
                .IsDescending(false, true);

            // "What has the group had open lately", and the sweep that closes instances the live
            // list stopped carrying.
            entity.HasIndex(e => new { e.GroupId, e.OpenedAt })
                .HasDatabaseName("ix_vrchat_instance_group")
                .IsDescending(false, true);

            // The announcer asks twice a minute "which instances need their message written or
            // brought up to date", and the answer is almost always none. The filter keeps that
            // question off every finished instance Modbot has ever seen.
            entity.HasIndex(e => e.AnnouncementUpdatedAt)
                .HasDatabaseName("ix_vrchat_instance_announcing")
                .HasFilter("announcement_finished = false");
        });

        builder.Entity<GroupMember>(entity =>
        {
            entity.ToTable("group_member");

            // Both halves of the key are VRChat ids: opaque text, no length (spec 3.1.1).
            entity.HasKey(e => new { e.GroupId, e.UserId });
            entity.Property(e => e.GroupId).HasColumnType("text");
            entity.Property(e => e.UserId).HasColumnType("text");
            entity.Property(e => e.MembershipId).HasColumnType("text");

            // VRChat's own words, kept as text rather than an enum: a value this build has not
            // seen is still a real membership.
            entity.Property(e => e.MembershipStatus).HasMaxLength(32);
            entity.Property(e => e.Visibility).HasMaxLength(32);
            entity.Property(e => e.ManagerNotes).HasColumnType("text");

            // The Members page: current members of the group, newest joiners first.
            entity.HasIndex(e => new { e.GroupId, e.LeftAt, e.JoinedAt })
                .HasDatabaseName("ix_group_member_current")
                .IsDescending(false, false, true);

            // The subject pane asks by person, whichever group.
            entity.HasIndex(e => e.UserId).HasDatabaseName("ix_group_member_user");

            // The role filter is a jsonb containment test, and GIN is what answers one.
            entity.HasIndex(e => e.Roles)
                .HasDatabaseName("ix_group_member_roles")
                .HasMethod("gin");

            // The end of every sweep asks "which rows still have a change waiting", and almost
            // none do, so the index covers only those.
            entity.HasIndex(e => e.GroupId)
                .HasDatabaseName("ix_group_member_waiting")
                .HasFilter("waiting_facts IS NOT NULL");
        });

        builder.Entity<GroupBan>(entity =>
        {
            entity.ToTable("group_ban");

            entity.HasKey(e => new { e.GroupId, e.UserId });
            entity.Property(e => e.GroupId).HasColumnType("text");
            entity.Property(e => e.UserId).HasColumnType("text");

            // The Bans page: bans that stand, newest first.
            entity.HasIndex(e => new { e.GroupId, e.LiftedAt, e.BannedAt })
                .HasDatabaseName("ix_group_ban_current")
                .IsDescending(false, false, true);

            entity.HasIndex(e => e.UserId).HasDatabaseName("ix_group_ban_user");

            entity.HasIndex(e => e.GroupId)
                .HasDatabaseName("ix_group_ban_waiting")
                .HasFilter("waiting_facts IS NOT NULL");
        });

        builder.Entity<GroupAutoInvite>(entity =>
        {
            entity.ToTable("group_auto_invite");

            // One row per person, updated in place: the question this table answers is "when did
            // Modbot last invite this person", and a row per attempt would make that a scan.
            entity.HasKey(e => e.UserId);
            entity.Property(e => e.UserId).HasColumnType("text");
            entity.Property(e => e.Problem).HasMaxLength(500);

            // "When did the last invite anywhere go out" is asked before every send, so the
            // pacing check is one index read rather than a table scan.
            entity.HasIndex(e => e.InvitedAt)
                .HasDatabaseName("ix_group_auto_invite_invited_at")
                .IsDescending(true);
        });

        builder.Entity<BanReason>(entity =>
        {
            entity.ToTable("ban_reason");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Label).HasMaxLength(64);
            entity.Property(e => e.Description).HasMaxLength(256);

            // The buttons are drawn in this order, every time a ban is written up.
            entity.HasIndex(e => e.SortOrder).HasDatabaseName("ix_ban_reason_order");
        });

        builder.Entity<ProfileField>(entity =>
        {
            entity.ToTable("member_profile_field");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Name).HasMaxLength(ProfileField.MaxNameLength);
            entity.HasIndex(e => e.SortOrder).HasDatabaseName("ix_member_profile_field_order");

            entity.HasMany(e => e.Options)
                .WithOne()
                .HasForeignKey(o => o.FieldId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ProfileOption>(entity =>
        {
            entity.ToTable("member_profile_option");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Label).HasMaxLength(ProfileField.MaxOptionLength);

            // Discord ids are opaque text with no length assumption (spec 3.1.1).
            entity.Property(e => e.DiscordRoleId).HasColumnType("text");
            entity.HasIndex(e => new { e.FieldId, e.SortOrder }).HasDatabaseName("ix_member_profile_option_field");
        });

        builder.Entity<MemberProfile>(entity =>
        {
            entity.ToTable("member_profile");

            entity.HasKey(e => e.DiscordUserId);
            entity.Property(e => e.DiscordUserId).HasColumnType("text");
        });

        builder.Entity<SpotlightWeek>(entity =>
        {
            entity.ToTable("spotlight_week");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            // Discord ids are opaque text with no length assumption (spec 3.1.1).
            entity.Property(e => e.DiscordUserId).HasColumnType("text");

            // A deleted draft leaves the week and the member in the history.
            entity.HasOne<Post>()
                .WithMany()
                .HasForeignKey(e => e.PostId)
                .OnDelete(DeleteBehavior.SetNull);

            // One spotlight a week, kept by the database whatever the code does.
            entity.HasIndex(e => e.Week).IsUnique().HasDatabaseName("ux_spotlight_week_week");

            // A purge clearing the member.
            entity.HasIndex(e => e.DiscordUserId).HasDatabaseName("ix_spotlight_week_user");
        });

        builder.Entity<ProfileValue>(entity =>
        {
            entity.ToTable("member_profile_value");

            entity.HasKey(e => new { e.FieldId, e.DiscordUserId });

            // Discord ids are opaque text with no length assumption (spec 3.1.1).
            entity.Property(e => e.DiscordUserId).HasColumnType("text");
            entity.Property(e => e.Text).HasMaxLength(ProfileField.MaxTextLength);

            entity.HasOne<ProfileField>()
                .WithMany()
                .HasForeignKey(e => e.FieldId)
                .OnDelete(DeleteBehavior.Cascade);

            // A removed option clears the answer and leaves the member's choice of who sees it.
            entity.HasOne<ProfileOption>()
                .WithMany()
                .HasForeignKey(e => e.OptionId)
                .OnDelete(DeleteBehavior.SetNull);

            // One member's whole profile, and a purge deleting by member.
            entity.HasIndex(e => e.DiscordUserId).HasDatabaseName("ix_member_profile_value_user");
        });

        builder.Entity<CaseFile>(entity =>
        {
            entity.ToTable("case_file");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            // VRChat ids are opaque text with no length assumption (spec 3.1.1). The audit entry
            // id is VRChat's too.
            entity.Property(e => e.UserId).HasColumnType("text");
            entity.Property(e => e.GroupId).HasColumnType("text");
            entity.Property(e => e.AuditEntryId).HasColumnType("text");

            entity.Property(e => e.AuthorUsername).HasMaxLength(64);
            entity.Property(e => e.UpdatedByUsername).HasMaxLength(64);
            entity.Property(e => e.WithdrawnByUsername).HasMaxLength(64);
            entity.Property(e => e.WithdrawnNote).HasMaxLength(2000);
            entity.Property(e => e.LiftedByUsername).HasMaxLength(64);

            // A moderator's own words, at whatever length they need. Bounded by the API, not by
            // a varchar that would one day cut a real write-up short.
            entity.Property(e => e.WrittenReason).HasColumnType("text");
            entity.Property(e => e.LiftNote).HasColumnType("text");

            // The subject pane and the ban list both ask "this person's case files, newest first".
            entity.HasIndex(e => new { e.UserId, e.CreatedAt })
                .HasDatabaseName("ix_case_file_user")
                .IsDescending(false, true);

            // "Which case file is about this ban" is how the audit-log rows find their badge and
            // how the unwritten list decides a ban is covered. Only rows that know their entry.
            entity.HasIndex(e => e.AuditEntryId)
                .HasDatabaseName("ix_case_file_audit_entry")
                .HasFilter("audit_entry_id IS NOT NULL");

            // The case file list, newest first.
            entity.HasIndex(e => e.CreatedAt)
                .HasDatabaseName("ix_case_file_created")
                .IsDescending();
        });

        builder.Entity<ModerationAction>(entity =>
        {
            entity.ToTable("moderation_action");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            // VRChat ids are opaque text with no length assumption (spec 3.1.1).
            entity.Property(e => e.UserId).HasColumnType("text");
            entity.Property(e => e.GroupId).HasColumnType("text");

            entity.Property(e => e.Action).HasMaxLength(16);
            entity.Property(e => e.Key).HasMaxLength(128);
            entity.Property(e => e.ModeratorUsername).HasMaxLength(64);
            entity.Property(e => e.Note).HasColumnType("text");
            entity.Property(e => e.FailureMessage).HasColumnType("text");

            // The whole double-action guard. The row is claimed on this index before anything is
            // sent to VRChat, so a second press of the same confirmation cannot get past it
            // (M4 §4.3) -- and a moderator who clicks twice gets the first press's answer.
            entity.HasIndex(e => e.Key)
                .HasDatabaseName("ux_moderation_action_key")
                .IsUnique();

            // "What has been done to this person", newest first, for the person's own page.
            entity.HasIndex(e => new { e.UserId, e.StartedAt })
                .HasDatabaseName("ix_moderation_action_user")
                .IsDescending(false, true);
        });

        builder.Entity<ModbotEvent>(entity =>
        {
            entity.ToTable("modbot_event");

            // Postgres requires the partition key in every unique constraint on a partitioned
            // table, so the key is (id, occurred_at) rather than id alone.
            entity.HasKey(e => new { e.Id, e.OccurredAt })
                .HasName("pk_modbot_event");

            // Serial rather than an identity column: the table is created by hand-written SQL
            // because EF cannot express declarative partitioning, and a plain sequence default
            // is the form that works on a partitioned parent everywhere.
            entity.Property(e => e.Id).UseSerialColumn();

            entity.Property(e => e.Data).HasColumnType("jsonb");

            // Hierarchical text rather than the smallint it was until 2026-09-13. The length cap
            // matches FactType.IsWellFormed, so a malformed value is refused by the writer before
            // the database has to have an opinion about it.
            entity.Property(e => e.Type).HasMaxLength(128);
            entity.Property(e => e.TypeRaw).HasMaxLength(256);

            // Ids are opaque (spec 3.1.1): text, never uuid, and no length assumption.
            entity.Property(e => e.SubjectId).HasColumnType("text");
            entity.Property(e => e.ActorId).HasColumnType("text");
            entity.Property(e => e.WorldId).HasColumnType("text");
            entity.Property(e => e.InstanceId).HasColumnType("text");

            entity.HasIndex(e => new { e.SubjectPlatform, e.SubjectId, e.OccurredAt })
                .HasDatabaseName("ix_modbot_event_subject")
                .IsDescending(false, false, true);

            // Actor-side questions -- "everything this moderator has done" -- which the
            // subject-side index cannot answer efficiently (spec 5.8.5).
            entity.HasIndex(e => new { e.ActorPlatform, e.ActorId, e.OccurredAt })
                .HasDatabaseName("ix_modbot_event_actor")
                .IsDescending(false, false, true);

            entity.HasIndex(e => new { e.Type, e.OccurredAt })
                .HasDatabaseName("ix_modbot_event_type")
                .IsDescending(false, true);

            // The deduplication range check (spec 5.7.1) runs on every client-reported fact, so
            // it gets its own index in the order the check narrows.
            entity.HasIndex(e => new { e.InstanceId, e.SubjectId, e.Type, e.OccurredAt })
                .HasDatabaseName("ix_modbot_event_dedup");

            entity.HasIndex(e => e.Data)
                .HasDatabaseName("ix_modbot_event_data")
                .HasMethod("gin");
        });

        builder.Entity<LinkedFact>(entity =>
        {
            entity.ToTable("modbot_linked_fact");

            // One fact belongs to at most one decision, so the follower's id is the whole key.
            // That is also the check that stops a second main stealing a follower it did not cause.
            entity.HasKey(e => e.FactId).HasName("pk_modbot_linked_fact");

            // The fact's own id, never one this table hands out.
            entity.Property(e => e.FactId).ValueGeneratedNever();

            // Deliberately no foreign key to modbot_event: it is partitioned, its rows are dropped
            // a partition at a time by retention, and a constraint would make that a per-row
            // cascade. The rows here are a cache and are pruned with the facts they describe.
            entity.HasIndex(e => new { e.MainFactId, e.MainOccurredAt })
                .HasDatabaseName("ix_modbot_linked_fact_main");

            entity.HasIndex(e => e.OccurredAt)
                .HasDatabaseName("ix_modbot_linked_fact_occurred");
        });

        builder.Entity<FactCause>(entity =>
        {
            entity.ToTable("modbot_fact_cause");

            // One row per fact, feature and rule: an action two rules asked for has two rows.
            entity.HasKey(e => new { e.FactId, e.OccurredAt, e.Feature, e.RuleId })
                .HasName("pk_modbot_fact_cause");

            // The fact's own id, never one this table hands out.
            entity.Property(e => e.FactId).ValueGeneratedNever();

            // Which entries one rule caused, newest first.
            entity.HasIndex(e => new { e.Feature, e.RuleId, e.OccurredAt })
                .HasDatabaseName("ix_modbot_fact_cause_rule")
                .IsDescending(false, false, true);

            // Which causes one fact has, naming the partition.
            entity.HasIndex(e => new { e.FactId, e.OccurredAt })
                .HasDatabaseName("ix_modbot_fact_cause_fact");

            // Which Modbot facts are already paired with an entry.
            entity.HasIndex(e => e.SourceFactId)
                .HasDatabaseName("ix_modbot_fact_cause_source");

            // Deliberately no foreign key to modbot_event, for the reason LinkedFact gives: the
            // fact log is partitioned and retention drops whole partitions, which a constraint
            // would turn into a per-row cascade. Pruned with the facts, by occurred_at.
        });

        builder.Entity<EventReport>(entity =>
        {
            entity.ToTable("modbot_event_report");

            // One row per client per fact, and the key says so: a client that retries a batch
            // reports the same thing twice, and two rows would read as two clients agreeing.
            entity.HasKey(e => new { e.FactId, e.DeviceId }).HasName("pk_modbot_event_report");

            // Pruned by occurred_at, the same bound retention drops partitions at.
            entity.HasIndex(e => e.OccurredAt)
                .HasDatabaseName("ix_modbot_event_report_occurred");

            // Deliberately no foreign key to modbot_event, for the reason LinkedFact gives: the
            // fact log is partitioned and retention drops whole partitions, which a constraint
            // would turn into a per-row cascade.
        });

        builder.Entity<DailyTotal>(entity =>
        {
            // Named for what it holds, in the database as well as in code -- renamed from
            // modbot_rollup_daily by the PlainNamesInSchema migration.
            entity.ToTable("modbot_daily_total");

            // Spec 5.4's key exactly, with the empty string standing in for "no dimension":
            // PostgreSQL does not allow NULL in a primary key column.
            entity.HasKey(e => new { e.Day, e.Metric, e.Dimension })
                .HasName("pk_modbot_daily_total");

            entity.Property(e => e.Metric).HasColumnType("text");
            entity.Property(e => e.Dimension).HasColumnType("text");

            // Unconstrained numeric: apportioning imprecise facts across days produces fractions,
            // and a fixed scale chosen now would quietly truncate a metric invented later.
            entity.Property(e => e.Value).HasColumnType("numeric");

            // "Everything for this metric over time" is the shape every chart asks for, and the
            // primary key leads with the day, so it cannot serve that query.
            entity.HasIndex(e => new { e.Metric, e.Day })
                .HasDatabaseName("ix_modbot_daily_total_metric");
        });

        builder.Entity<RateLimitBucket>(entity =>
        {
            entity.ToTable("rate_limit_bucket");

            // The name carries a VRChat id for resource buckets, so it is text with no length
            // assumption: ids are opaque and are never validated (spec 3.1.1).
            entity.HasKey(e => e.Name);
            entity.Property(e => e.Name).HasColumnType("text");
            entity.Property(e => e.EndpointClass).HasColumnType("text");
            entity.Property(e => e.ResourceId).HasColumnType("text");

            // "Which buckets are stopped right now" is the gate health query (spec 4.3.3), and it
            // runs on every dashboard load.
            entity.HasIndex(e => e.StoppedUntil)
                .HasDatabaseName("ix_rate_limit_bucket_stopped");
        });

        builder.Entity<VRChatSignInAttempt>(entity =>
        {
            entity.ToTable("vrchat_sign_in_attempt");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Operation).HasColumnType("text");

            // "How many in the last hour" is the only question ever asked of this table.
            entity.HasIndex(e => e.At).HasDatabaseName("ix_vrchat_sign_in_attempt_at");
        });

        builder.Entity<DailyTotalsState>(entity =>
        {
            // Same as modbot_daily_total: the C# name moved to plain words, the table did not.
            entity.ToTable("modbot_daily_totals_state", t =>
                t.HasCheckConstraint("ck_modbot_daily_totals_state_singleton", "id = 1"));

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
        });

        builder.Entity<RepeatOffender>(entity =>
        {
            entity.ToTable("modbot_repeat_offender");

            entity.HasKey(e => new { e.SubjectPlatform, e.SubjectId })
                .HasName("pk_modbot_repeat_offender");

            // Ids are opaque (spec 3.1.1): text, no length assumption.
            entity.Property(e => e.SubjectId).HasColumnType("text");
            entity.Property(e => e.LastActorId).HasColumnType("text");
            entity.Property(e => e.LastActionType).HasMaxLength(128);
            entity.Property(e => e.Status).HasMaxLength(32);

            // The snake-case convention would write "actions_last30days"; the digits are a word
            // of their own, as with is_18_plus_verified above.
            entity.Property(e => e.ActionsLast30Days).HasColumnName("actions_last_30_days");
            entity.Property(e => e.ActionsLast90Days).HasColumnName("actions_last_90_days");
            entity.Property(e => e.ModeratorsLast90Days).HasColumnName("moderators_last_90_days");

            // The list is read newest-last-action first, and the job refreshes rows whose
            // windowed counts are about to change; both must not scan.
            entity.HasIndex(e => e.LastActionAt)
                .HasDatabaseName("ix_modbot_repeat_offender_last_action")
                .IsDescending();
            entity.HasIndex(e => e.CountsChangeAt)
                .HasDatabaseName("ix_modbot_repeat_offender_counts_change");
        });

        builder.Entity<Review>(entity =>
        {
            entity.ToTable("modbot_review");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.ModeratorId).HasColumnType("text");
            entity.Property(e => e.About).HasColumnType("text");
            entity.Property(e => e.Signal).HasMaxLength(64);
            entity.Property(e => e.Summary).HasColumnType("text");
            entity.Property(e => e.ClosedByUsername).HasMaxLength(64);
            entity.Property(e => e.Note).HasMaxLength(2000);
            entity.Property(e => e.Outcome).HasMaxLength(16);

            // The idempotence rule in the database: at most one open review per moderator,
            // signal and thing. Two detection runs racing each other then cannot open two.
            entity.HasIndex(e => new { e.ModeratorPlatform, e.ModeratorId, e.Signal, e.About })
                .HasDatabaseName("ux_modbot_review_open")
                .IsUnique()
                .HasFilter("state = 1");

            // "Every open review" is the page and the nav badge; "reviews about this moderator"
            // is the detection run deciding whether a closed one already covers the evidence.
            entity.HasIndex(e => new { e.State, e.OpenedAt })
                .HasDatabaseName("ix_modbot_review_state");
            entity.HasIndex(e => new { e.ModeratorPlatform, e.ModeratorId, e.Signal, e.About, e.WindowEnd })
                .HasDatabaseName("ix_modbot_review_key");
        });

        builder.Entity<ModeratorBaseline>(entity =>
        {
            entity.ToTable("modbot_moderator_baseline");

            entity.HasKey(e => new { e.Platform, e.ModeratorId })
                .HasName("pk_modbot_moderator_baseline");

            entity.Property(e => e.ModeratorId).HasColumnType("text");
            entity.Property(e => e.Actions).HasColumnType("numeric");
            entity.Property(e => e.ActionsPerActiveDay).HasColumnType("numeric");
        });

        builder.Entity<ReviewRunState>(entity =>
        {
            entity.ToTable("modbot_review_run_state", t =>
                t.HasCheckConstraint("ck_modbot_review_run_state_singleton", "id = 1"));

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
        });

        builder.Entity<BackupRun>(entity =>
        {
            entity.ToTable("backup_run");

            entity.Property(e => e.Outcome).HasMaxLength(16);
            entity.Property(e => e.Place).HasMaxLength(16);
            entity.Property(e => e.FileName).HasMaxLength(200);
            entity.Property(e => e.CheckResult).HasMaxLength(300);
            entity.Property(e => e.RestoreTestResult).HasMaxLength(300);
            entity.Property(e => e.Error).HasMaxLength(512);
            entity.Property(e => e.MigrationId).HasMaxLength(150);
            entity.Property(e => e.AppVersion).HasMaxLength(64);

            // The Health page and the schedule both ask for the newest runs.
            entity.HasIndex(e => e.StartedAt).HasDatabaseName("ix_backup_run_started_at");
        });

        builder.Entity<BanLimitBan>(entity =>
        {
            entity.ToTable("ban_limit_ban");

            entity.Property(e => e.PersonKey).HasMaxLength(100);
            entity.Property(e => e.SourceKey).HasMaxLength(200);
            entity.Property(e => e.Source).HasMaxLength(16);

            // One ban counts once, whichever way it reaches the table.
            entity.HasIndex(e => e.SourceKey).IsUnique().HasDatabaseName("ux_ban_limit_ban_source_key");

            // The two windows ask for one person's newest bans.
            entity.HasIndex(e => new { e.PersonKey, e.At }).HasDatabaseName("ix_ban_limit_ban_person_at");
        });

        builder.Entity<BanLimitPerson>(entity =>
        {
            entity.ToTable("ban_limit_person");

            entity.HasKey(e => e.PersonKey);
            entity.Property(e => e.PersonKey).HasMaxLength(100);
            entity.Property(e => e.DisplayName).HasMaxLength(100);
            entity.Property(e => e.LockedWhy).HasMaxLength(8);
            entity.Property(e => e.MadeInVRChatAt).HasColumnName("made_in_vrchat_at");
        });

        builder.Entity<StorageDay>(entity =>
        {
            entity.ToTable("modbot_storage_day");

            // The day is the key, so recording a day a second time can only ever update it.
            entity.HasKey(e => e.Day).HasName("pk_modbot_storage_day");
        });

        builder.Entity<DiscordServer>(entity =>
        {
            entity.ToTable("discord_server");
            entity.HasKey(e => e.GuildId);

            // Discord's ids are opaque text here, as everywhere else Modbot stores one.
            entity.Property(e => e.GuildId).HasColumnType("text");
            entity.Property(e => e.Name).HasColumnType("text");
            entity.Property(e => e.AuditLogReadThrough).HasColumnType("text");
        });

        builder.Entity<DiscordChannel>(entity =>
        {
            entity.ToTable("discord_channel");
            entity.HasKey(e => e.ChannelId);
            entity.Property(e => e.ChannelId).HasColumnType("text");
            entity.Property(e => e.GuildId).HasColumnType("text");
            entity.Property(e => e.Name).HasColumnType("text");
            entity.Property(e => e.Type).HasMaxLength(16);
            entity.Property(e => e.CategoryId).HasColumnType("text");
            entity.Property(e => e.ViewOverwrites).HasColumnType("text");

            // The only question asked of it: every channel in this server.
            entity.HasIndex(e => e.GuildId).HasDatabaseName("ix_discord_channel_guild");
        });

        builder.Entity<DiscordRole>(entity =>
        {
            entity.ToTable("discord_role");
            entity.HasKey(e => e.RoleId);
            entity.Property(e => e.RoleId).HasColumnType("text");
            entity.Property(e => e.GuildId).HasColumnType("text");
            entity.Property(e => e.Name).HasColumnType("text");

            entity.HasIndex(e => e.GuildId).HasDatabaseName("ix_discord_role_guild");
        });

        builder.Entity<DiscordRolePair>(entity =>
        {
            entity.ToTable("discord_role_pair");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.VRChatRoleId).HasColumnType("text");
            entity.Property(e => e.DiscordRoleId).HasColumnType("text");
            entity.Property(e => e.Decides).HasMaxLength(16);
            entity.Property(e => e.Rank).HasMaxLength(DiscordRolePair.RankMaxLength);
            entity.Property(e => e.Problem).HasMaxLength(1000);

            // One pair per VRChat role and one per Discord role. Two pairs naming the same role
            // with different sides deciding would have the two passes undo each other forever,
            // which is exactly the flapping §3.1 exists to prevent -- so the database refuses it.
            entity.HasIndex(e => e.VRChatRoleId).IsUnique().HasDatabaseName("ux_discord_role_pair_vrchat");
            entity.HasIndex(e => e.DiscordRoleId).IsUnique().HasDatabaseName("ux_discord_role_pair_discord");
        });

        builder.Entity<DiscordStaffRole>(entity =>
        {
            entity.ToTable("discord_staff_role");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.DiscordRoleId).HasColumnType("text");
            entity.Property(e => e.DiscordRoleName).HasColumnType("text");
            entity.Property(e => e.Direction).HasMaxLength(16);
            entity.Property(e => e.Problem).HasMaxLength(1000);

            // One Discord role gives one Modbot role (staff roles from Discord design §2).
            entity.HasIndex(e => e.DiscordRoleId).IsUnique().HasDatabaseName("ux_discord_staff_role_discord");
            // Every row of a Modbot role, for the pass's grouping and the cascade when a role goes.
            entity.HasIndex(e => e.RoleId, "ix_discord_staff_role_role")
                .HasDatabaseName("ix_discord_staff_role_role");

            // A both-ways row is the only both-ways row for its Modbot role: giving the Modbot role
            // has to say which Discord role to give. A both-ways row beside a one-way row is
            // something an index cannot say; the save refuses it under an advisory lock, so two
            // saves at once cannot both pass the check.
            entity.HasIndex(e => e.RoleId, "ux_discord_staff_role_both_ways")
                .HasDatabaseName("ux_discord_staff_role_both_ways")
                .IsUnique()
                .HasFilter("direction = 'both'");

            // A Modbot role can only be deleted once nobody holds it; its mappings go with it.
            entity.HasOne(e => e.Role)
                .WithMany()
                .HasForeignKey(e => e.RoleId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<DiscordStaffRoleState>(entity =>
        {
            entity.ToTable("discord_staff_role_state");
            entity.HasKey(e => new { e.MappingId, e.UserId });
            entity.Property(e => e.DiscordUserId).HasColumnType("text");

            entity.HasOne<DiscordStaffRole>()
                .WithMany()
                .HasForeignKey(e => e.MappingId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne<ModbotUser>()
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<DiscordListRole>(entity =>
        {
            entity.ToTable("discord_list_role");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.DiscordRoleId).HasColumnType("text");
            entity.Property(e => e.Problem).HasMaxLength(1000);

            // One list per Discord role: two lists giving one role would take away what the other
            // gives, every minute (roles from lists design §4).
            entity.HasIndex(e => e.DiscordRoleId).IsUnique().HasDatabaseName("ux_discord_list_role_role");
            entity.HasIndex(e => e.ListId).HasDatabaseName("ix_discord_list_role_list");

            // Lists are only ever soft-deleted, and one a pairing uses cannot be deleted at all.
            entity.HasOne<SavedList>()
                .WithMany()
                .HasForeignKey(e => e.ListId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<DiscordListRoleGiven>(entity =>
        {
            entity.ToTable("discord_list_role_given");
            entity.HasKey(e => new { e.ListRoleId, e.DiscordUserId });

            entity.Property(e => e.DiscordUserId).HasColumnType("text");
            entity.Property(e => e.VRChatUserId).HasColumnName("vrchat_user_id").HasColumnType("text");

            // Removing a pairing forgets what it gave; the roles stay in Discord.
            entity.HasOne<DiscordListRole>()
                .WithMany()
                .HasForeignKey(e => e.ListRoleId)
                .OnDelete(DeleteBehavior.Cascade);

            // What an erase has to find again.
            entity.HasIndex(e => e.DiscordUserId).HasDatabaseName("ix_discord_list_role_given_discord");
            entity.HasIndex(e => e.VRChatUserId).HasDatabaseName("ix_discord_list_role_given_vrchat");
        });

        builder.Entity<CopiedAction>(entity =>
        {
            entity.ToTable("discord_copied_action");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Direction).HasMaxLength(16);
            entity.Property(e => e.Kind).HasMaxLength(16);
            entity.Property(e => e.SubjectId).HasColumnType("text");
            entity.Property(e => e.OtherSideId).HasColumnType("text");
            entity.Property(e => e.RoleId).HasColumnType("text");
            entity.Property(e => e.Error).HasMaxLength(1000);

            // The one question asked of this table on every incoming event: "did Modbot just do
            // this to this person, and has that copy not already been answered for?" Filtered, so
            // the index holds only the rows that can still excuse something -- which, on a settled
            // deployment, is almost none of them.
            entity.HasIndex(e => new { e.Direction, e.SubjectId, e.Kind, e.StartedAt })
                .HasDatabaseName("ix_discord_copied_action_waiting")
                .HasFilter("seen_back_at IS NULL");

            // The sync screen's list: what was copied lately, newest first.
            entity.HasIndex(e => e.StartedAt).HasDatabaseName("ix_discord_copied_action_started").IsDescending();
        });

        builder.Entity<DiscordSyncState>(entity =>
        {
            entity.ToTable("discord_sync_state", t =>
                t.HasCheckConstraint("ck_discord_sync_state_singleton", "id = 1"));

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.BansProblem).HasMaxLength(1000);
            entity.Property(e => e.RolesProblem).HasMaxLength(1000);
            entity.Property(e => e.StaffRolesProblem).HasMaxLength(1000);
            entity.Property(e => e.ListRolesProblem).HasMaxLength(1000);
        });

        builder.Entity<Insight>(entity =>
        {
            entity.ToTable("modbot_insight");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Kind).HasMaxLength(32);
            entity.Property(e => e.StartedBy).HasMaxLength(16);
            entity.Property(e => e.RequestedByUsername).HasMaxLength(64);
            entity.Property(e => e.Model).HasMaxLength(200);
            entity.Property(e => e.Provider).HasMaxLength(32);
            entity.Property(e => e.Figures).HasColumnType("jsonb");
            entity.Property(e => e.Text).HasColumnType("text");
            entity.Property(e => e.Error).HasMaxLength(1000);
            entity.Property(e => e.DiscordChannelId).HasMaxLength(32);
            entity.Property(e => e.DiscordError).HasMaxLength(1000);

            // "The latest of each kind" and "earlier ones" on the My Group page.
            entity.HasIndex(e => new { e.Kind, e.CreatedAt })
                .HasDatabaseName("ix_modbot_insight_kind_created")
                .IsDescending(false, true);

            // What the Discord poster still has to do. Small, because almost every row is done.
            entity.HasIndex(e => e.CreatedAt)
                .HasDatabaseName("ix_modbot_insight_discord_waiting")
                .HasFilter("discord_channel_id IS NOT NULL AND discord_posted_at IS NULL AND discord_error IS NULL AND text IS NOT NULL");
        });

        builder.Entity<InsightSettings>(entity =>
        {
            entity.ToTable("modbot_insight_settings", t =>
                t.HasCheckConstraint("ck_modbot_insight_settings_singleton", "id = 1"));

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.TimeZone).HasMaxLength(64);
            entity.Property(e => e.Model).HasMaxLength(200);
        });

        builder.Entity<InsightSchedule>(entity =>
        {
            entity.ToTable("modbot_insight_schedule");

            entity.HasKey(e => e.Kind).HasName("pk_modbot_insight_schedule");
            entity.Property(e => e.Kind).HasMaxLength(32);
            entity.Property(e => e.Every).HasMaxLength(8);
            entity.Property(e => e.DiscordChannelId).HasMaxLength(32);
        });

        builder.Entity<Alert>(entity =>
        {
            entity.ToTable("modbot_alert");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Watcher).HasMaxLength(32);
            entity.Property(e => e.Sensitivity).HasMaxLength(8);
            entity.Property(e => e.Figures).HasColumnType("jsonb");
            entity.Property(e => e.Link).HasMaxLength(200);
            entity.Property(e => e.Text).HasColumnType("text");
            entity.Property(e => e.Model).HasMaxLength(200);
            entity.Property(e => e.Provider).HasMaxLength(32);
            entity.Property(e => e.DismissedByUsername).HasMaxLength(64);
            entity.Property(e => e.DiscordChannelId).HasMaxLength(32);
            entity.Property(e => e.DiscordError).HasMaxLength(1000);
            entity.Property(e => e.SecondLocation).HasMaxLength(512);

            // One second-instance alert per instance, ever, even when two copies of Modbot share a database.
            entity.HasIndex(e => e.InstanceId)
                .IsUnique()
                .HasDatabaseName("ux_modbot_alert_instance")
                .HasFilter("instance_id IS NOT NULL");

            // The quiet time asks for the newest alert of one watcher; that is the only lookup that
            // needs an index. "The newest few, whatever the watcher" has no index of its own on
            // purpose: the quiet time keeps this table to a handful of rows a day.
            entity.HasIndex(e => new { e.Watcher, e.At })
                .HasDatabaseName("ix_modbot_alert_watcher_at")
                .IsDescending(false, true);

            // What the Discord poster still has to do. Small, because almost every row is done.
            entity.HasIndex(e => e.At)
                .HasDatabaseName("ix_modbot_alert_discord_waiting")
                .HasFilter("discord_channel_id IS NOT NULL AND discord_posted_at IS NULL AND discord_error IS NULL");
        });

        builder.Entity<AlertWatch>(entity =>
        {
            entity.ToTable("modbot_alert_watch");

            entity.HasKey(e => e.Watcher).HasName("pk_modbot_alert_watch");
            entity.Property(e => e.Watcher).HasMaxLength(32);
            entity.Property(e => e.Sensitivity).HasMaxLength(8);
        });

        builder.Entity<AlertSettings>(entity =>
        {
            entity.ToTable("modbot_alert_settings", t =>
                t.HasCheckConstraint("ck_modbot_alert_settings_singleton", "id = 1"));

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.DiscordChannelId).HasMaxLength(32);
        });

        builder.Entity<AiChatConversation>(entity =>
        {
            entity.ToTable("ai_chat_conversation");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Title).HasMaxLength(200);

            // Deleting an account deletes its conversations: nobody else may read them, so
            // keeping them would keep something nobody can open.
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.UserId, e.UpdatedAt });
        });

        builder.Entity<AiChatMessage>(entity =>
        {
            entity.ToTable("ai_chat_message");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).UseIdentityAlwaysColumn();
            entity.Property(e => e.Role).HasMaxLength(16);
            entity.Property(e => e.ToolCalls).HasColumnType("jsonb");
            entity.Property(e => e.Mentioned).HasColumnType("jsonb");
            entity.Property(e => e.ToolCallId).HasColumnType("text");
            entity.Property(e => e.ToolName).HasMaxLength(64);

            entity.HasOne(e => e.Conversation)
                .WithMany(c => c.Messages)
                .HasForeignKey(e => e.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);

            // The versions of one message are the messages sharing its parent, so reading a
            // conversation asks for them by parent.
            entity.HasIndex(e => new { e.ConversationId, e.ParentId });

            entity.HasIndex(e => new { e.ConversationId, e.Id });
        });

        builder.Entity<Settings>(entity =>
        {
            entity.Property(e => e.AiChatToolSwitches).HasColumnType("jsonb");
            entity.Property(e => e.AiMemberMonthlyMoney).HasPrecision(18, 6);
            entity.Property(e => e.ManagedGroupLanguages).HasColumnType("jsonb");
            entity.Property(e => e.ManagedGroupLinks).HasColumnType("jsonb");
            entity.Property(e => e.VRChatAccountRoleIds).HasColumnType("jsonb");
            entity.Property(e => e.VRChatAccountPermissions).HasColumnType("jsonb");

            // Written out rather than left to the CLR default, so a row that existed before this
            // feature reads as "everybody who gets past the checks that are not rules" rather
            // than as an empty column the rule reader has to guess at.
            entity.Property(e => e.GroupAutoInviteRules)
                .HasDefaultValue("{\"kind\":\"allOf\",\"rules\":[]}");

            entity.Property(e => e.GroupAutoInviteMinutesInInstance)
                .HasDefaultValue(Entities.Settings.MinimumAutoInviteMinutes);

            entity.Property(e => e.GroupAutoInviteAgainAfterDays).HasDefaultValue(30);

            // Twitch's "live" post: the built-in minimum time and the time between two, for the row
            // that exists already.
            entity.Property(e => e.TwitchPostAfterMinutes).HasDefaultValue(3);
            entity.Property(e => e.TwitchPostEveryHours).HasDefaultValue(6);

            // The roles of a supporter whose payment stopped come off three days after the paid month, as they did before this was a setting.
            entity.Property(e => e.KofiRolesOffDays).HasDefaultValue(SupporterLimits.DefaultRolesOffDays);
            entity.Property(e => e.PatreonRolesOffDays).HasDefaultValue(SupporterLimits.DefaultRolesOffDays);
            entity.Property(e => e.TwitchPostPlaces).HasDefaultValue("{}");

            // No ready-made report replies until staff write some, for the row that exists already.
            entity.Property(e => e.MemberReportReplies).HasDefaultValue("[]");

            // The weekly Bluesky line-up: off, Monday 12:00, for the row that exists already.
            entity.Property(e => e.BlueskyLineupDay).HasDefaultValue(1);
            entity.Property(e => e.BlueskyLineupHour).HasDefaultValue(12);
            entity.Property(e => e.BlueskyLineupTimeZone).HasMaxLength(64);
            entity.Property(e => e.KlipyKey).HasMaxLength(200);

            // The weekly spotlight: off, Monday 09:00, random, nothing ticked, for the row that exists already.
            entity.Property(e => e.SpotlightDay).HasDefaultValue(1);
            entity.Property(e => e.SpotlightHour).HasDefaultValue(9);
            entity.Property(e => e.SpotlightMode).HasMaxLength(8).HasDefaultValue(SpotlightModes.Random);
            entity.Property(e => e.SpotlightTimeZone).HasMaxLength(64);
            entity.Property(e => e.SpotlightPlaces).HasDefaultValue("{}");

            // Birthdays in Discord: off, 09:00, for the row that exists already.
            entity.Property(e => e.BirthdayChannelId).HasMaxLength(32);
            entity.Property(e => e.BirthdayHour).HasDefaultValue(9);
            entity.Property(e => e.BirthdayTimeZone).HasMaxLength(64);
            entity.Property(e => e.BirthdayMessage).HasMaxLength(BirthdayRules.MaxMessageLength);
            entity.Property(e => e.BirthdayRoleId).HasMaxLength(32);
            entity.Property(e => e.BirthdayProblem).HasMaxLength(300);

            // The 18+ check: no roles, no ticket deleted, until an operator says so.
            entity.Property(e => e.AgeCheckGiveRoleIds).HasColumnType("jsonb");
            entity.Property(e => e.AgeCheckRemoveRoleIds).HasColumnType("jsonb");
            entity.Property(e => e.AgeCheckGroupRoleId).HasMaxLength(64);
            entity.Property(e => e.AgeCheckTicketCategoryId).HasMaxLength(32);

            // Event recaps in Discord: off, for the row that exists already.
            entity.Property(e => e.EventRecapChannelId).HasMaxLength(32);
            entity.Property(e => e.EventRecapProblem).HasMaxLength(300);

            // The message log channel: off, for the row that exists already.
            entity.Property(e => e.DiscordMessageLogChannelId).HasMaxLength(32);

            // The events channel: none, for the row that exists already.
            entity.Property(e => e.EventsChannelId).HasMaxLength(32);

            // The monthly event summary: off, for the row that exists already.
            entity.Property(e => e.EventSummaryChannelId).HasMaxLength(32);
            entity.Property(e => e.EventSummaryProblem).HasMaxLength(300);

            // Member milestones: no posts and no role, the numbers below, for the row that exists already.
            entity.Property(e => e.MilestoneFirstAt).HasDefaultValue(1);
            entity.Property(e => e.MilestoneRegularAt).HasDefaultValue(5);
            entity.Property(e => e.MilestoneBackDays).HasDefaultValue(60);
            entity.Property(e => e.PointsPerEvent).HasDefaultValue(1);
            entity.Property(e => e.MilestoneChannelId).HasMaxLength(32);
            entity.Property(e => e.MilestoneRegularRoleId).HasMaxLength(32);
            entity.Property(e => e.MilestoneProblem).HasMaxLength(300);

            // "We're live" group posts: off, until an operator picks which instances.
            entity.Property(e => e.LivePostScope).HasMaxLength(8).HasDefaultValue(LivePostScopes.Off);

            // "automod" is one word on this screen and in its tables, so the columns say so too
            // rather than the "auto_mod" the naming convention would make of the property.
            entity.Property(e => e.AutoModEnabled).HasColumnName("automod_enabled");
            entity.Property(e => e.AutoModAiTools).HasColumnName("automod_ai_tools").HasColumnType("jsonb");
            entity.Property(e => e.AutoModProfileFactsReadThrough).HasColumnName("automod_profile_facts_read_through");
            entity.Property(e => e.AiAcknowledgedByUsername).HasMaxLength(64);
        });

        builder.Entity<ModerationTermList>(entity =>
        {
            entity.ToTable("automod_term_list");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Name).HasMaxLength(100);
            entity.Property(e => e.Source).HasMaxLength(16);
            entity.Property(e => e.Terms).HasColumnType("jsonb");
            entity.Property(e => e.ExcludedTerms).HasColumnType("jsonb");
            entity.Property(e => e.ActSetByUsername).HasMaxLength(64);
            entity.Property(e => e.HubId).HasMaxLength(100);
            entity.Property(e => e.HubVersion).HasMaxLength(32);
            entity.Property(e => e.HubAvailableVersion).HasMaxLength(32);
            entity.Property(e => e.HubAvailableTerms).HasColumnType("jsonb");
            entity.Property(e => e.HubAvailableChanges).HasColumnType("jsonb");
            entity.Property(e => e.HubError).HasMaxLength(500);
            entity.Property(e => e.TrialEndedByUsername).HasMaxLength(64);
            entity.Property(e => e.PausedReason).HasMaxLength(500);
            entity.Property(e => e.ChannelMode).HasMaxLength(16);
            entity.Property(e => e.Channels).HasColumnType("jsonb");
            entity.Property(e => e.ExemptRoles).HasColumnType("jsonb");
            entity.Property(e => e.ExemptGroupRoles).HasColumnType("jsonb");

            // A Hub list is subscribed once; a second subscription would flag everything twice.
            entity.HasIndex(e => e.HubId)
                .HasDatabaseName("ux_automod_term_list_hub_id")
                .IsUnique()
                .HasFilter("hub_id IS NOT NULL");
        });

        builder.Entity<ModerationTopic>(entity =>
        {
            entity.ToTable("ai_topic");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Name).HasMaxLength(100);
            entity.Property(e => e.Instructions).HasMaxLength(2000);
            entity.Property(e => e.Sensitivity).HasMaxLength(16);
            entity.Property(e => e.ActSetByUsername).HasMaxLength(64);
            entity.Property(e => e.TrialEndedByUsername).HasMaxLength(64);
            entity.Property(e => e.PausedReason).HasMaxLength(500);
            entity.Property(e => e.ChannelMode).HasMaxLength(16);
            entity.Property(e => e.Channels).HasColumnType("jsonb");
            entity.Property(e => e.ExemptRoles).HasColumnType("jsonb");
            entity.Property(e => e.ExemptGroupRoles).HasColumnType("jsonb");
        });

        builder.Entity<ModerationTestSample>(entity =>
        {
            entity.ToTable("automod_test_sample");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.RuleKind).HasMaxLength(16);
            entity.Property(e => e.Text).HasMaxLength(4000);
            entity.Property(e => e.Note).HasMaxLength(500);
            entity.Property(e => e.Target).HasMaxLength(32);

            // The whole set is read at once, to show it and to run it.
            entity.HasIndex(e => new { e.RuleId, e.CreatedAt })
                .HasDatabaseName("ix_automod_test_sample_rule");
        });

        builder.Entity<ModerationTestRun>(entity =>
        {
            entity.ToTable("automod_test_run");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.RuleKind).HasMaxLength(16);
            entity.Property(e => e.Model).HasMaxLength(200);
            entity.Property(e => e.AiSkipped).HasMaxLength(500);
            entity.Property(e => e.Results).HasColumnType("jsonb");
            entity.Property(e => e.RanByUsername).HasMaxLength(64);

            // "The newest run for this rule", asked by the acting gate and by the card.
            entity.HasIndex(e => new { e.RuleId, e.RanAt })
                .HasDatabaseName("ix_automod_test_run_rule");
        });

        builder.Entity<ModerationRuleVersion>(entity =>
        {
            entity.ToTable("automod_rule_version");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.RuleKind).HasMaxLength(16);
            entity.Property(e => e.Name).HasMaxLength(100);
            entity.Property(e => e.Text).HasMaxLength(8000);
            entity.Property(e => e.Snapshot).HasColumnType("jsonb");
            entity.Property(e => e.ChangedByUsername).HasMaxLength(64);

            // A flag names one rule and one version, and that pair is looked up to show its text.
            entity.HasIndex(e => new { e.RuleId, e.Version })
                .HasDatabaseName("ux_automod_rule_version")
                .IsUnique();
        });

        builder.Entity<ModerationFlag>(entity =>
        {
            entity.ToTable("automod_flag");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.RuleKind).HasMaxLength(16);
            entity.Property(e => e.RuleName).HasMaxLength(100);
            entity.Property(e => e.TermKey).HasMaxLength(200);
            entity.Property(e => e.Term).HasMaxLength(2000);
            entity.Property(e => e.Target).HasMaxLength(32);
            entity.Property(e => e.SubjectId).HasColumnType("text");
            entity.Property(e => e.SubjectName).HasMaxLength(200);
            entity.Property(e => e.ChannelId).HasColumnType("text");
            entity.Property(e => e.MessageId).HasColumnType("text");
            entity.Property(e => e.Matched).HasMaxLength(1000);
            entity.Property(e => e.Reason).HasMaxLength(2000);
            entity.Property(e => e.Language).HasMaxLength(8);
            entity.Property(e => e.ContextMessageIds).HasColumnType("jsonb");
            entity.Property(e => e.Picture).HasMaxLength(300);
            entity.Property(e => e.PictureUrl).HasMaxLength(2000);
            entity.Property(e => e.DismissedByUsername).HasMaxLength(64);
            entity.Property(e => e.ConfirmedByUsername).HasMaxLength(64);
            entity.Property(e => e.AiOpinion).HasMaxLength(16);
            entity.Property(e => e.AiOpinionReason).HasMaxLength(500);
            entity.Property(e => e.AiProposedAction).HasMaxLength(32);

            // The page: open flags, newest first.
            entity.HasIndex(e => new { e.State, e.FlaggedAt })
                .HasDatabaseName("ix_automod_flag_state");

            // "Has this rule and term already been flagged, or dismissed, for this person?" --
            // asked before every flag is written. Also the per-rule dismissal rate.
            entity.HasIndex(e => new { e.RuleId, e.TermKey, e.SubjectPlatform, e.SubjectId })
                .HasDatabaseName("ix_automod_flag_rule_person");

            // "Which rules have flags standing against these people?" -- asked for every roster
            // read and every page of the live stream (flagged rules design §4).
            entity.HasIndex(e => new { e.SubjectPlatform, e.SubjectId })
                .HasDatabaseName("ix_automod_flag_person");

            entity.HasIndex(e => e.MessageId)
                .HasDatabaseName("ix_ai_flag_message")
                .HasFilter("message_id IS NOT NULL");

            // "Which languages has this rule flagged, and how many of each were dismissed?" --
            // the breakdown M8 §4.4 asks for, on the rule's card and on the Flags page filter.
            entity.HasIndex(e => new { e.RuleId, e.Language })
                .HasDatabaseName("ix_ai_flag_language")
                .HasFilter("language IS NOT NULL");

            // "What has this rule done in the last hour, and in the last seven days?" -- asked
            // after every action to decide whether the rule has run away (design §13.2), and for
            // the trial counts on the rule's card.
            entity.HasIndex(e => new { e.RuleId, e.FlaggedAt })
                .HasDatabaseName("ix_ai_flag_rule_time");
        });

        builder.Entity<AiUsage>(entity =>
        {
            entity.ToTable("ai_usage");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Feature).HasMaxLength(32);
            entity.Property(e => e.Model).HasMaxLength(200);
            entity.Property(e => e.Provider).HasMaxLength(32);
            entity.Property(e => e.ReportedCost).HasPrecision(18, 8);

            // "How much has this feature used this month", asked before each request.
            entity.HasIndex(e => new { e.Feature, e.At })
                .HasDatabaseName("ix_ai_usage_feature_at");
        });

        builder.Entity<AiCall>(entity =>
        {
            entity.ToTable("ai_call");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Feature).HasMaxLength(32);
            entity.Property(e => e.ModelAsked).HasMaxLength(200);
            entity.Property(e => e.ModelAnswered).HasMaxLength(200);
            entity.Property(e => e.Provider).HasMaxLength(32);
            entity.Property(e => e.Outcome).HasMaxLength(16);
            entity.Property(e => e.Error).HasMaxLength(1000);
            entity.Property(e => e.Username).HasMaxLength(64);
            entity.Property(e => e.ReportedCost).HasPrecision(18, 8);

            // The call log, newest first, with its filters -- and the same index answers the
            // Health card's "how many errors in the last hour".
            entity.HasIndex(e => new { e.At, e.Feature, e.Outcome })
                .HasDatabaseName("ix_ai_call_at");
        });

        builder.Entity<AiFeatureLimit>(entity =>
        {
            entity.ToTable("ai_feature_limit");

            entity.HasKey(e => e.Feature).HasName("pk_ai_feature_limit");
            entity.Property(e => e.Feature).HasMaxLength(32);
        });

        builder.Entity<DiscordEventRoute>(entity =>
        {
            entity.ToTable("discord_event_route");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Name).HasMaxLength(100);
            entity.Property(e => e.ChannelId).HasColumnType("text");

            // Short lists read and written whole, like modbot_one_time_link.role_ids.
            entity.Property(e => e.EventTypes).HasColumnType("jsonb");
            entity.Property(e => e.SubjectIds).HasColumnType("jsonb");
            entity.Property(e => e.SubjectDiscordIds).HasColumnType("jsonb");
            entity.Property(e => e.ActorIds).HasColumnType("jsonb");
            entity.Property(e => e.ActorDiscordIds).HasColumnType("jsonb");
            entity.Property(e => e.SubjectVRChatRoleIds).HasColumnType("jsonb");
            entity.Property(e => e.ActorVRChatRoleIds).HasColumnType("jsonb");
            entity.Property(e => e.ActorModbotRoleIds).HasColumnType("jsonb");

            entity.Ignore(e => e.HasPeopleFilters);
        });

        builder.Entity<DiscordEventChannel>(entity =>
        {
            entity.ToTable("discord_event_channel");
            entity.HasKey(e => e.ChannelId);
            entity.Property(e => e.ChannelId).HasColumnType("text");
            entity.Property(e => e.LastError).HasColumnType("text");
            entity.Property(e => e.RepeatPostId).HasColumnType("text");
            entity.Property(e => e.RepeatType).HasColumnType("text");
            entity.Property(e => e.RepeatSubjectId).HasColumnType("text");
            entity.Property(e => e.RepeatActorId).HasColumnType("text");
            entity.Property(e => e.RepeatFields).HasColumnType("text");
        });

        builder.Entity<DiscordAccountLink>(entity =>
        {
            entity.ToTable("discord_account_link");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.DiscordUserId).HasColumnType("text");
            entity.Property(e => e.DiscordUsername).HasColumnType("text");
            entity.Property(e => e.VRChatUserId).HasColumnType("text").HasColumnName("vrchat_user_id");
            entity.Property(e => e.VRChatDisplayName).HasColumnType("text").HasColumnName("vrchat_display_name");
            entity.Property(e => e.StartedFrom).HasMaxLength(16);
            entity.Property(e => e.UnlinkedBy).HasMaxLength(16);
            entity.Property(e => e.LinkedRoleId).HasColumnType("text");
            entity.Property(e => e.EighteenPlusRoleId).HasColumnType("text");
            entity.Property(e => e.RoleError).HasColumnType("text");
            entity.Ignore(e => e.IsActive);

            // One active link per account on each side; ended rows are history and may repeat.
            entity.HasIndex(e => e.DiscordUserId)
                .IsUnique()
                .HasFilter("unlinked_at IS NULL")
                .HasDatabaseName("ux_discord_account_link_discord_active");

            entity.HasIndex(e => e.VRChatUserId)
                .IsUnique()
                .HasFilter("unlinked_at IS NULL")
                .HasDatabaseName("ux_discord_account_link_vrchat_active");
        });

        builder.Entity<DiscordGateEntry>(entity =>
        {
            entity.ToTable("discord_gate_entry");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.GuildId).HasColumnType("text");
            entity.Property(e => e.DiscordUserId).HasColumnType("text");
            entity.Property(e => e.DiscordUsername).HasColumnType("text");
            entity.Property(e => e.Outcome).HasMaxLength(32);
            entity.Property(e => e.Problem).HasColumnType("text");
            entity.Property(e => e.CaptchaTicketHash).HasMaxLength(64);

            // The captcha page finds its row by the ticket's hash alone.
            entity.HasIndex(e => e.CaptchaTicketHash)
                .IsUnique()
                .HasDatabaseName("ux_discord_gate_entry_captcha_ticket");

            // One open row per person; closed rows are history and may repeat.
            entity.HasIndex(e => new { e.GuildId, e.DiscordUserId })
                .IsUnique()
                .HasFilter("closed_at IS NULL")
                .HasDatabaseName("ux_discord_gate_entry_open");

            // The At the gate card and the pass both read the open rows, newest joiner first.
            entity.HasIndex(e => e.JoinedAt)
                .HasFilter("closed_at IS NULL")
                .HasDatabaseName("ix_discord_gate_entry_waiting");
        });

        builder.Entity<DiscordWelcomeStep>(entity =>
        {
            entity.ToTable("discord_welcome_step");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Kind).HasMaxLength(16);
            entity.Property(e => e.RoleId).HasColumnType("text");
            entity.Property(e => e.Text).HasMaxLength(DiscordWelcomeLimits.MostTextLength);
            entity.Property(e => e.Link).HasMaxLength(DiscordWelcomeLimits.MostLinkLength);

            // Both lists are read in order.
            entity.HasIndex(e => new { e.Kind, e.Position }).HasDatabaseName("ix_discord_welcome_step_order");
        });

        builder.Entity<DiscordRoleMenu>(entity =>
        {
            entity.ToTable("discord_role_menu");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Name).HasMaxLength(DiscordRoleMenuLimits.MostNameLength);
            entity.Property(e => e.ChannelId).HasColumnType("text");
            entity.Property(e => e.Text).HasMaxLength(DiscordRoleMenuLimits.MostTextLength);
            entity.Property(e => e.Style).HasMaxLength(16);
            entity.Property(e => e.MessageId).HasColumnType("text");

            // A press finds its menu by id; the list shows them in the order they were made.
            entity.HasMany(e => e.Roles)
                .WithOne()
                .HasForeignKey(r => r.MenuId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<DiscordRoleMenuRole>(entity =>
        {
            entity.ToTable("discord_role_menu_role");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.RoleId).HasColumnType("text");
            entity.Property(e => e.Label).HasMaxLength(DiscordRoleMenuLimits.MostLabelLength);
            entity.Property(e => e.Emoji).HasMaxLength(DiscordRoleMenuLimits.MostEmojiLength);

            entity.HasIndex(e => new { e.MenuId, e.Position }).HasDatabaseName("ix_discord_role_menu_role_order");
        });

        builder.Entity<EventAlertOption>(entity =>
        {
            entity.ToTable("event_alert_option");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Name).HasMaxLength(EventAlertLimits.MostNameLength);
            entity.Property(e => e.RoleId).HasColumnType("text");

            // A member's switch names the alert by its role; the page lists them in order.
            entity.HasIndex(e => e.RoleId).IsUnique().HasDatabaseName("ux_event_alert_option_role");
            entity.HasIndex(e => e.Position).HasDatabaseName("ix_event_alert_option_order");
        });

        builder.Entity<DiscordInviteLink>(entity =>
        {
            entity.ToTable("discord_invite");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Code).HasColumnType("text");
            entity.Property(e => e.Name).HasMaxLength(DiscordInviteLimits.MostNameLength);
            entity.Property(e => e.ChannelId).HasColumnType("text");
            entity.Property(e => e.InviterId).HasColumnType("text");

            // A join finds its invite by the code Discord reports, and a code is one invite.
            entity.HasIndex(e => e.Code).IsUnique().HasDatabaseName("ix_discord_invite_code");
        });

        builder.Entity<DiscordInviteJoin>(entity =>
        {
            entity.ToTable("discord_invite_join");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.UserId).HasColumnType("text");

            // The invite stays when its row is read for a name; joins are never lost with it.
            entity.HasOne<DiscordInviteLink>()
                .WithMany()
                .HasForeignKey(j => j.InviteId)
                .OnDelete(DeleteBehavior.SetNull);

            // The page reads joins by day.
            entity.HasIndex(e => e.JoinedAt).HasDatabaseName("ix_discord_invite_join_at");
            entity.HasIndex(e => e.InviteId).HasDatabaseName("ix_discord_invite_join_invite");
        });

        builder.Entity<Vote>(entity =>
        {
            entity.ToTable("vote");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Question).HasMaxLength(VoteLimits.MostQuestionLength);
            entity.Property(e => e.ChannelId).HasColumnType("text");
            entity.Property(e => e.MessageId).HasColumnType("text");
            entity.Property(e => e.RoleId).HasColumnType("text");
            entity.Property(e => e.Status).HasMaxLength(16);
            entity.Property(e => e.ShowCounts).HasDefaultValue(false);
            entity.Property(e => e.Anonymous).HasDefaultValue(true);

            // A press finds its vote by id; the page lists them newest first.
            entity.HasIndex(e => e.CreatedAt).HasDatabaseName("ix_vote_created");

            entity.HasMany(e => e.Options)
                .WithOne()
                .HasForeignKey(o => o.VoteId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<VoteOption>(entity =>
        {
            entity.ToTable("vote_option");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Label).HasMaxLength(VoteLimits.MostLabelLength);

            entity.HasIndex(e => new { e.VoteId, e.Position }).HasDatabaseName("ix_vote_option_order");
        });

        builder.Entity<VotePick>(entity =>
        {
            entity.ToTable("vote_pick");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.DiscordUserId).HasColumnType("text");

            // One pick for each person on a vote, which is also how a changed vote finds its row.
            entity.HasIndex(e => new { e.VoteId, e.DiscordUserId }).IsUnique().HasDatabaseName("ux_vote_pick_person");

            // Counting a vote's picks for each option.
            entity.HasIndex(e => new { e.VoteId, e.OptionId }).HasDatabaseName("ix_vote_pick_option");

            entity.HasOne<Vote>().WithMany().HasForeignKey(e => e.VoteId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<VoteOption>().WithMany().HasForeignKey(e => e.OptionId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<SupporterTier>(entity =>
        {
            entity.ToTable("supporter_tier");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Provider).HasMaxLength(16);
            entity.Property(e => e.Key).HasMaxLength(SupporterLimits.MostTierNameLength);
            entity.Property(e => e.Name).HasMaxLength(SupporterLimits.MostTierNameLength);
            entity.Property(e => e.DiscordRoleId).HasColumnType("text");
            entity.Property(e => e.VRChatRoleId).HasColumnType("text");

            // One tier per name on a site: the payment that names it finds it again.
            entity.HasIndex(e => new { e.Provider, e.Key }).IsUnique().HasDatabaseName("ux_supporter_tier_key");
        });

        builder.Entity<Supporter>(entity =>
        {
            entity.ToTable("supporter");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Provider).HasMaxLength(16);
            entity.Property(e => e.PayerId).HasMaxLength(80);
            entity.Property(e => e.Name).HasMaxLength(100);
            entity.Property(e => e.DiscordUserId).HasColumnType("text");
            entity.Property(e => e.State).HasMaxLength(16);
            entity.Property(e => e.GivenDiscordRoleId).HasColumnType("text");
            entity.Property(e => e.GivenDiscordUserId).HasColumnType("text");
            entity.Property(e => e.GivenVRChatRoleId).HasColumnType("text");
            entity.Property(e => e.GivenVRChatUserId).HasColumnType("text");
            entity.Property(e => e.Problem).HasMaxLength(300);
            entity.Property(e => e.PatreonMemberId).HasMaxLength(64);

            // A payment from the same person finds their row again.
            entity.HasIndex(e => new { e.Provider, e.PayerId }).IsUnique().HasDatabaseName("ux_supporter_payer");

            // The pass looks up a person's Discord account, and the purge erases by it. One account
            // belongs to one supporter, so two payments at once cannot both claim it.
            entity.HasIndex(e => new { e.Provider, e.DiscordUserId }).IsUnique().HasDatabaseName("ux_supporter_discord_user");

            // A tier with supporters on it is not deleted (the endpoint says so); if it ever goes, they lose the tier.
            entity.HasOne<SupporterTier>().WithMany().HasForeignKey(e => e.TierId).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<SupporterPayment>(entity =>
        {
            entity.ToTable("supporter_payment");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Provider).HasMaxLength(16);
            entity.Property(e => e.Code).HasMaxLength(100);

            // The same payment arriving twice is one payment: this is what makes a repeat harmless.
            entity.HasIndex(e => new { e.Provider, e.Code }).IsUnique().HasDatabaseName("ux_supporter_payment_code");
            entity.HasIndex(e => e.SupporterId).HasDatabaseName("ix_supporter_payment_supporter");

            entity.HasOne<Supporter>().WithMany().HasForeignKey(e => e.SupporterId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<SupporterCode>(entity =>
        {
            entity.ToTable("supporter_code");
            entity.HasKey(e => e.DiscordUserId);
            entity.Property(e => e.DiscordUserId).HasMaxLength(40);
            entity.Property(e => e.Code).HasMaxLength(8);

            // A code is found in a payment's message, so it names one account.
            entity.HasIndex(e => e.Code).IsUnique().HasDatabaseName("ux_supporter_code_code");
        });

        builder.Entity<DiscordSnapshot>(entity =>
        {
            entity.ToTable("discord_snapshot");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.TakenBy).HasMaxLength(100);
            entity.Property(e => e.Content).HasColumnType("jsonb");

            // The page lists them newest first.
            entity.HasIndex(e => e.TakenAt).HasDatabaseName("ix_discord_snapshot_taken");
        });

        builder.Entity<StaffTrial>(entity =>
        {
            entity.ToTable("staff_trial");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.BuddyNote).HasMaxLength(StaffTrialLimits.NoteLength);

            // One trial per account; a buddy's own page looks trials up by buddy.
            entity.HasIndex(e => e.AccountId).IsUnique().HasDatabaseName("ux_staff_trial_account");
            entity.HasIndex(e => e.BuddyId).HasDatabaseName("ix_staff_trial_buddy");

            entity.HasMany(e => e.Items).WithOne().HasForeignKey(i => i.TrialId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<StaffTrialItem>(entity =>
        {
            entity.ToTable("staff_trial_item");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Kind).HasMaxLength(16);
            entity.Property(e => e.Text).HasMaxLength(StaffTrialLimits.ItemTextLength);
            entity.Property(e => e.Answer).HasMaxLength(StaffTrialLimits.AnswerLength);
        });

        builder.Entity<DiscordTicketType>(entity =>
        {
            entity.ToTable("discord_ticket_type");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Name).HasMaxLength(DiscordTicketLimits.MostNameLength);
            entity.Property(e => e.StaffRoleId).HasColumnType("text");
            entity.Property(e => e.OpeningMessage).HasMaxLength(DiscordTicketLimits.MostOpeningLength);

            entity.HasIndex(e => e.Position).HasDatabaseName("ix_discord_ticket_type_order");
        });

        builder.Entity<DiscordTicket>(entity =>
        {
            entity.ToTable("discord_ticket");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.TypeName).HasMaxLength(DiscordTicketLimits.MostNameLength);
            entity.Property(e => e.DiscordUserId).HasColumnType("text");
            entity.Property(e => e.DiscordUserName).HasColumnType("text");
            entity.Property(e => e.ThreadId).HasColumnType("text");
            entity.Property(e => e.ChannelId).HasColumnType("text");
            entity.Property(e => e.State).HasMaxLength(16);
            entity.Property(e => e.ClosedByDiscordUserId).HasColumnType("text");

            // One open ticket of each type for each member. Two presses at once cannot both open one.
            entity.HasIndex(e => new { e.TypeId, e.DiscordUserId })
                .IsUnique()
                .HasFilter("state = 'open'")
                .HasDatabaseName("ux_discord_ticket_open");

            // A press inside a ticket finds its row by the thread.
            entity.HasIndex(e => e.ThreadId).HasDatabaseName("ix_discord_ticket_thread");
        });

        builder.Entity<DiscordWelcome>(entity =>
        {
            entity.ToTable("discord_welcome");

            // One row per member: the key is what lets only one of two racing events send.
            entity.HasKey(e => e.DiscordUserId);
            entity.Property(e => e.DiscordUserId).HasColumnType("text");
            entity.Property(e => e.State).HasMaxLength(16);
        });

        builder.Entity<DiscordLinkNudge>(entity =>
        {
            entity.ToTable("discord_link_nudge");

            // One row per member, ever: the key is what keeps a reminder from going out twice.
            entity.HasKey(e => e.DiscordUserId);
            entity.Property(e => e.DiscordUserId).HasColumnType("text");
            entity.Property(e => e.State).HasMaxLength(16);
        });

        builder.Entity<OutsideGroupUse>(entity =>
        {
            entity.ToTable("outside_group_use");

            // One row per group: the key is what lets the filter update it in place.
            entity.HasKey(e => e.GroupKey);
            entity.Property(e => e.GroupKey).HasColumnType("text");
        });

        builder.Entity<DiscordLinkCode>(entity =>
        {
            entity.ToTable("discord_link_code");
            entity.HasKey(e => e.DiscordUserId);
            entity.Property(e => e.DiscordUserId).HasColumnType("text");
            entity.Property(e => e.VRChatUserId).HasColumnType("text").HasColumnName("vrchat_user_id");
            entity.Property(e => e.Code).HasMaxLength(32);
            entity.Property(e => e.StartedFrom).HasMaxLength(16);
        });

        builder.Entity<StaffDiscordCode>(entity =>
        {
            entity.ToTable("staff_discord_code");

            // One code per account: asking again replaces it.
            entity.HasKey(e => e.UserId);
            entity.Property(e => e.UserId).ValueGeneratedNever();
            entity.Property(e => e.Code).HasMaxLength(16);

            // /verifyaccount finds a code by what was typed, and no two accounts may hold the same one.
            entity.HasIndex(e => e.Code).IsUnique();

            entity.HasOne<ModbotUser>()
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<StaffAvailability>(entity =>
        {
            entity.ToTable("staff_availability");

            // One row per person per hour of the week: the key is the unique index.
            entity.HasKey(e => new { e.UserId, e.Day, e.Hour });
            entity.Property(e => e.State).HasMaxLength(16);

            entity.HasOne<ModbotUser>()
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<StaffAvailabilityZone>(entity =>
        {
            entity.ToTable("staff_availability_zone");

            entity.HasKey(e => e.UserId);
            entity.Property(e => e.UserId).ValueGeneratedNever();
            entity.Property(e => e.TimeZone).HasMaxLength(StaffAvailabilityRules.MaxZoneLength);

            entity.HasOne<ModbotUser>()
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<DiscordMessage>(entity =>
        {
            // Created by hand-written SQL in the migration, like the fact log: EF cannot express
            // declarative partitioning. If you change the columns here, change them there too.
            entity.ToTable("discord_message");

            entity.HasKey(e => new { e.MessageId, e.SentAt }).HasName("pk_discord_message");

            entity.Property(e => e.MessageId).HasColumnType("text");
            entity.Property(e => e.GuildId).HasColumnType("text");
            entity.Property(e => e.ChannelId).HasColumnType("text");
            entity.Property(e => e.ThreadId).HasColumnType("text");
            entity.Property(e => e.AuthorId).HasColumnType("text");
            entity.Property(e => e.AuthorName).HasColumnType("text");
            entity.Property(e => e.Text).HasColumnType("text");
            entity.Property(e => e.Attachments).HasColumnType("jsonb");
            entity.Property(e => e.ReplyToId).HasColumnType("text");

            // An edit or a delete arrives with the message id and nothing else.
            entity.HasIndex(e => e.MessageId).HasDatabaseName("ix_discord_message_id");

            // "The newest message stored in this channel" -- where catching up starts -- and a
            // channel's messages in order.
            entity.HasIndex(e => new { e.ChannelId, e.SentAt })
                .HasDatabaseName("ix_discord_message_channel")
                .IsDescending(false, true);

            // The same question for a thread.
            entity.HasIndex(e => new { e.ThreadId, e.SentAt })
                .HasDatabaseName("ix_discord_message_thread")
                .IsDescending(false, true)
                .HasFilter("thread_id IS NOT NULL");

            // One person's messages: their profile, and purge-user.
            entity.HasIndex(e => new { e.AuthorId, e.SentAt })
                .HasDatabaseName("ix_discord_message_author")
                .IsDescending(false, true);

            // The daily totals ask which days messages stored since their last run fall on.
            entity.HasIndex(e => e.StoredAt).HasDatabaseName("ix_discord_message_stored");
        });

        builder.Entity<DiscordMessageEdit>(entity =>
        {
            entity.ToTable("discord_message_edit");

            entity.HasKey(e => new { e.Id, e.SentAt }).HasName("pk_discord_message_edit");
            entity.Property(e => e.Id).UseSerialColumn();

            entity.Property(e => e.MessageId).HasColumnType("text");
            entity.Property(e => e.Text).HasColumnType("text");

            entity.HasIndex(e => new { e.MessageId, e.ReplacedAt }).HasDatabaseName("ix_discord_message_edit_message");
        });

        builder.Entity<DiscordReadBack>(entity =>
        {
            entity.ToTable("discord_read_back");
            entity.HasKey(e => e.ChannelId);

            entity.Property(e => e.ChannelId).HasColumnType("text");
            entity.Property(e => e.GuildId).HasColumnType("text");
            entity.Property(e => e.ParentChannelId).HasColumnType("text");
            entity.Property(e => e.Name).HasColumnType("text");
            entity.Property(e => e.OldestReadId).HasColumnType("text");
            entity.Property(e => e.StoppedBecause).HasMaxLength(16);
            entity.Property(e => e.LastError).HasColumnType("text");

            entity.HasIndex(e => e.GuildId).HasDatabaseName("ix_discord_read_back_guild");
        });

        // One person's spend since a time, asked before each Chat turn when a limit applies to them.
        builder.Entity<AiUsage>(entity =>
            entity.HasIndex(e => new { e.UserId, e.At }).HasDatabaseName("ix_ai_usage_user_at"));

        builder.Entity<AiModelPrice>(entity =>
        {
            entity.ToTable("ai_model_price");

            entity.HasKey(e => e.Model);
            entity.Property(e => e.Model).HasMaxLength(200);
            entity.Property(e => e.InputPerMillion).HasPrecision(18, 6);
            entity.Property(e => e.CachedInputPerMillion).HasPrecision(18, 6);
            entity.Property(e => e.OutputPerMillion).HasPrecision(18, 6);
        });

        builder.Entity<AiFetchedPrice>(entity =>
        {
            entity.ToTable("ai_fetched_price");

            entity.HasKey(e => e.Model);
            entity.Property(e => e.Model).HasMaxLength(200);
            entity.Property(e => e.InputPerMillion).HasPrecision(18, 6);
            entity.Property(e => e.CachedInputPerMillion).HasPrecision(18, 6);
            entity.Property(e => e.OutputPerMillion).HasPrecision(18, 6);
        });

        builder.Entity<AiCatalogModel>(entity =>
        {
            entity.ToTable("ai_catalog_model");

            entity.HasKey(e => e.Model);
            entity.Property(e => e.Model).HasMaxLength(200);
            entity.Property(e => e.Name).HasMaxLength(300);
            entity.Property(e => e.Maker).HasMaxLength(200);
            entity.Property(e => e.InputModalities).HasColumnType("jsonb");
            entity.Property(e => e.OutputModalities).HasColumnType("jsonb");
            entity.Property(e => e.SupportedParameters).HasColumnType("jsonb");
            entity.Property(e => e.Prices).HasColumnType("jsonb");
            entity.Property(e => e.InputPerMillion).HasPrecision(18, 6);
            entity.Property(e => e.CachedInputPerMillion).HasPrecision(18, 6);
            entity.Property(e => e.OutputPerMillion).HasPrecision(18, 6);

            // The picker groups and filters by maker.
            entity.HasIndex(e => e.Maker).HasDatabaseName("ix_ai_catalog_model_maker");
        });

        builder.Entity<AiLimitReachedRecord>(entity =>
        {
            entity.ToTable("ai_limit_reached");

            entity.HasKey(e => new { e.Key, e.PeriodStart });
            entity.Property(e => e.Key).HasMaxLength(200);
        });

        builder.Entity<AiSpendLimit>(entity =>
        {
            entity.ToTable("ai_spend_limit");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.AppliesTo).HasMaxLength(16);
            entity.Property(e => e.Feature).HasMaxLength(32);
            entity.Property(e => e.PerDay).HasPrecision(18, 6);
            entity.Property(e => e.PerMonth).HasPrecision(18, 6);

            // A limit on a role or an account that no longer exists limits nobody.
            entity.HasOne(e => e.RoleRow)
                .WithMany()
                .HasForeignKey(e => e.RoleId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.UserRow)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<AiMemberAllowance>(entity =>
        {
            entity.ToTable("ai_member_allowance");

            entity.HasKey(e => e.UserId);
            entity.Property(e => e.UserId).ValueGeneratedNever();
            entity.Property(e => e.MonthlyMoney).HasPrecision(18, 6);

            // An allowance for an account that no longer exists limits nobody.
            entity.HasOne(e => e.UserRow)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<DiscordMember>(entity =>
        {
            entity.ToTable("discord_member");
            entity.HasKey(e => new { e.GuildId, e.UserId });

            entity.Property(e => e.GuildId).HasColumnType("text");
            entity.Property(e => e.UserId).HasColumnType("text");
            entity.Property(e => e.Username).HasColumnType("text");
            entity.Property(e => e.DisplayName).HasColumnType("text");
            entity.Property(e => e.Nickname).HasColumnType("text");
            entity.Property(e => e.GlobalName).HasColumnType("text");
            entity.Property(e => e.UsernameSearchable).HasColumnType("text");
            entity.Property(e => e.DisplayNameSearchable).HasColumnType("text");
            entity.Property(e => e.GlobalNameSearchable).HasColumnType("text");
            entity.Property(e => e.NicknameSearchable).HasColumnType("text");
            entity.Property(e => e.AvatarUrl).HasColumnType("text");
            entity.Property(e => e.Roles).HasColumnType("jsonb");
            entity.Property(e => e.VoiceChannelId).HasColumnType("text");

            // "Current members" -- the members list, the analytics headcount and who went quiet.
            entity.HasIndex(e => new { e.GuildId, e.LeftAt }).HasDatabaseName("ix_discord_member_current");

            // The has-role filter is a jsonb containment test, and GIN is what answers one.
            entity.HasIndex(e => e.Roles).HasDatabaseName("ix_discord_member_roles").HasMethod("gin");

            // Who is in voice now, asked on every sign-in.
            entity.HasIndex(e => e.GuildId)
                .HasDatabaseName("ix_discord_member_in_voice")
                .HasFilter("voice_channel_id IS NOT NULL");
        });

        builder.Entity<DiscordBan>(entity =>
        {
            entity.ToTable("discord_ban");
            entity.HasKey(e => new { e.GuildId, e.UserId });

            entity.Property(e => e.GuildId).HasColumnType("text");
            entity.Property(e => e.UserId).HasColumnType("text");
            entity.Property(e => e.Username).HasColumnType("text");
            entity.Property(e => e.DisplayName).HasColumnType("text");
            entity.Property(e => e.AvatarUrl).HasColumnType("text");
            entity.Property(e => e.Reason).HasColumnType("text");

            // The Bans page's Discord list: bans that stand, and those lifted.
            entity.HasIndex(e => new { e.GuildId, e.LiftedAt }).HasDatabaseName("ix_discord_ban_current");
        });

        // A cropped Discord cover (calendar design §15.4). A cover deleted under an event leaves
        // the event with none, never a dangling id.
        builder.Entity<CalendarCoverPicture>(entity =>
        {
            entity.ToTable("calendar_cover_picture");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.ContentType).HasMaxLength(32);
            entity.HasIndex(e => e.CreatedAt).HasDatabaseName("ix_calendar_cover_picture_created_at");
        });

        // A video kept for an event's Bluesky post until the post goes out. No foreign key: events,
        // templates and posts point at it by id, and the sweep deletes what nothing points at.
        builder.Entity<CalendarBlueskyVideo>(entity =>
        {
            entity.ToTable("calendar_bluesky_video");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.ContentType).HasMaxLength(32);
            entity.HasIndex(e => e.CreatedAt).HasDatabaseName("ix_calendar_bluesky_video_created_at");
        });

        // Pictures members posted in Discord for the group gallery. Each picture of a message is
        // stored once, however many times the message is seen.
        builder.Entity<GallerySubmission>(entity =>
        {
            entity.ToTable("gallery_submission");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.DiscordMessageId).HasMaxLength(32);
            entity.Property(e => e.DiscordChannelId).HasMaxLength(32);
            entity.Property(e => e.MessageUrl).HasMaxLength(200);
            entity.Property(e => e.AuthorDiscordId).HasMaxLength(32);
            entity.Property(e => e.AuthorName).HasMaxLength(100);
            entity.Property(e => e.FileName).HasMaxLength(255);
            entity.Property(e => e.ContentType).HasMaxLength(32);
            entity.Property(e => e.Status).HasMaxLength(16);
            entity.Property(e => e.VRChatFileId).HasMaxLength(64);
            entity.Property(e => e.GalleryId).HasMaxLength(64);
            entity.Property(e => e.VRChatImageId).HasMaxLength(64);

            entity.HasIndex(e => new { e.DiscordMessageId, e.AttachmentIndex })
                .IsUnique()
                .HasDatabaseName("ux_gallery_submission_message");

            // The queue: the ones waiting, oldest first.
            entity.HasIndex(e => new { e.Status, e.SubmittedAt }).HasDatabaseName("ix_gallery_submission_status");
            entity.HasIndex(e => e.AuthorDiscordId).HasDatabaseName("ix_gallery_submission_author");
        });

        // Birthdays members set: one row for each Discord account, a month and a day and no year.
        builder.Entity<MemberBirthday>(entity =>
        {
            entity.ToTable("member_birthday");
            entity.HasKey(e => e.DiscordUserId);
            entity.Property(e => e.DiscordUserId).HasMaxLength(32);
            entity.Property(e => e.RoleGivenId).HasMaxLength(32);

            // The day's pass looks up who has a birthday today.
            entity.HasIndex(e => new { e.Month, e.Day }).HasDatabaseName("ix_member_birthday_day");
        });

        // Member milestones: a row for each person and date they came to, and one row for each person.
        builder.Entity<EventAttendee>(entity =>
        {
            entity.ToTable("event_attendee");
            entity.HasKey(e => new { e.UserId, e.EventId, e.OccurrenceStartsAt });
            entity.Property(e => e.UserId).HasColumnType("text");

            // The moments look for people counted since the milestones were turned on.
            entity.HasIndex(e => e.CountedAt).HasDatabaseName("ix_event_attendee_counted_at");
        });

        builder.Entity<MemberMilestone>(entity =>
        {
            entity.ToTable("member_milestone");
            entity.HasKey(e => e.UserId);
            entity.Property(e => e.UserId).HasColumnType("text");
        });

        // Points for coming to events: one row for each award, one award for each person and date.
        builder.Entity<MemberPoint>(entity =>
        {
            entity.ToTable("member_point");
            entity.HasKey(e => new { e.UserId, e.EventId, e.OccurrenceStartsAt });
            entity.Property(e => e.UserId).HasColumnType("text");
            entity.Property(e => e.Reason).HasMaxLength(MemberPoint.MaxReasonLength);
        });

        // Posts (posts design §2.2). A picture deleted under a post leaves it with none, as an
        // event's cover does; a post deleted takes its destinations with it.
        builder.Entity<Post>(entity =>
        {
            entity.ToTable("post");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Title).HasMaxLength(Post.MaxTitleLength);
            entity.Property(e => e.Text).HasMaxLength(Post.MaxStoredTextLength);
            entity.Property(e => e.Status).HasMaxLength(16);
            entity.Property(e => e.TimeZone).HasMaxLength(64);
            entity.Property(e => e.Kind).HasMaxLength(16);
            entity.Property(e => e.ExternalKey).HasMaxLength(64);

            // Raised by every write, the sender's claim included (§3.4).
            entity.Property(e => e.Version).IsConcurrencyToken();

            entity.HasOne<CalendarCoverPicture>()
                .WithMany()
                .HasForeignKey(e => e.PictureId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasMany(e => e.Destinations)
                .WithOne()
                .HasForeignKey(d => d.PostId)
                .OnDelete(DeleteBehavior.Cascade);

            // What the sender looks for each pass, and the list's tabs.
            entity.HasIndex(e => new { e.Status, e.SendAt }).HasDatabaseName("ix_post_status_send_at");

            // The calendar never makes a second post of the same kind for an event or a date (§2.2).
            // Two partial indexes rather than NULLS NOT DISTINCT, which older PostgreSQL lacks.
            entity.HasIndex(e => new { e.EventId, e.Kind })
                .IsUnique()
                .HasFilter("kind IS NOT NULL AND date_starts_at IS NULL")
                .HasDatabaseName("ux_post_event_kind");
            entity.HasIndex(e => new { e.EventId, e.Kind, e.DateStartsAt })
                .IsUnique()
                .HasFilter("kind IS NOT NULL")
                .HasDatabaseName("ux_post_event_kind_date");

            // One post per outside thing a kind is about: one "live" post per Twitch stream id, kept
            // by the database whatever the code does (Twitch design, decision 2).
            entity.HasIndex(e => new { e.Kind, e.ExternalKey })
                .IsUnique()
                .HasFilter("external_key IS NOT NULL")
                .HasDatabaseName("ux_post_kind_external_key");
        });

        // Each time the channel was live on Twitch (Twitch design). An event deleted for good leaves
        // the stream with none; events are only ever soft-deleted, so this is the safety.
        builder.Entity<TwitchStream>(entity =>
        {
            entity.ToTable("twitch_stream");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasMaxLength(64).ValueGeneratedNever();
            entity.Property(e => e.Type).HasMaxLength(32);
            entity.Property(e => e.Title).HasMaxLength(TwitchStream.MaxTitleLength);
            entity.Property(e => e.Category).HasMaxLength(TwitchStream.MaxTitleLength);

            entity.HasOne<CalendarEvent>()
                .WithMany()
                .HasForeignKey(e => e.EventId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasIndex(e => e.StartedAt).HasDatabaseName("ix_twitch_stream_started_at");
            entity.HasIndex(e => e.EventId).HasDatabaseName("ix_twitch_stream_event_id");
        });

        builder.Entity<PostDestination>(entity =>
        {
            entity.ToTable("post_destination");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Network).HasMaxLength(16);
            entity.Property(e => e.Target).HasColumnType("text");
            entity.Property(e => e.Options).HasColumnType("jsonb");
            entity.Property(e => e.TitleOverride).HasMaxLength(Post.MaxTitleLength);
            entity.Property(e => e.TextOverride).HasMaxLength(Post.MaxStoredTextLength);
            entity.Property(e => e.State).HasMaxLength(16);
            entity.Property(e => e.ClientKey).HasColumnType("text");
            entity.Property(e => e.ExternalId).HasColumnType("text");
            entity.Property(e => e.Link).HasMaxLength(2048);
            entity.Property(e => e.SentTitle).HasColumnType("text");
            entity.Property(e => e.SentText).HasColumnType("text");
            entity.Property(e => e.Error).HasMaxLength(1024);
            entity.Property(e => e.MissingPermission).HasMaxLength(128);

            // The site's own copy of the post's picture (Bluesky's small copy of the picture): kept with
            // the other post pictures, and a picture deleted leaves the destination with none.
            entity.HasOne<CalendarCoverPicture>()
                .WithMany()
                .HasForeignKey(e => e.SitePictureId)
                .OnDelete(DeleteBehavior.SetNull);

            // One Discord channel per post in the first step (decision 16).
            entity.HasIndex(e => new { e.PostId, e.Network })
                .IsUnique()
                .HasDatabaseName("ux_post_destination_post_network");

            // What each site's sender picks up: waiting, checking, sending.
            entity.HasIndex(e => new { e.Network, e.State }).HasDatabaseName("ix_post_destination_network_state");
        });

        // Messages to everyone in one group instance. The instance is not a foreign key: an
        // instance row is never deleted while it matters, and the record of what was sent must
        // outlive it either way.
        builder.Entity<VRChatAnnouncement>(entity =>
        {
            entity.ToTable("vrchat_announcement");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Location).HasColumnType("text");
            entity.Property(e => e.GroupId).HasColumnType("text");
            entity.Property(e => e.Title).HasMaxLength(VRChatAnnouncement.MaxTitleLength);
            entity.Property(e => e.Message).HasMaxLength(VRChatAnnouncement.MaxMessageLength);
            entity.Property(e => e.State).HasMaxLength(16);
            entity.Property(e => e.TimeZone).HasMaxLength(64);
            entity.Property(e => e.Error).HasMaxLength(1024);
            entity.Property(e => e.MissingPermission).HasMaxLength(128);

            // Raised by every write, the sender's claim included.
            entity.Property(e => e.Version).IsConcurrencyToken();

            // What the sender looks for each pass.
            entity.HasIndex(e => new { e.State, e.SendAt }).HasDatabaseName("ix_vrchat_announcement_state_send_at");

            // The Live page's list for each instance.
            entity.HasIndex(e => new { e.InstanceId, e.CreatedAt }).HasDatabaseName("ix_vrchat_announcement_instance_created_at");
        });

        // A template (calendar templates plan). A picture or world list deleted under it leaves it
        // with none, as an event's do.
        builder.Entity<CalendarTemplate>(entity =>
        {
            entity.ToTable("calendar_template");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Name).HasMaxLength(CalendarTemplate.MaxNameLength);
            entity.Property(e => e.Fields).HasColumnType("jsonb");

            entity.HasOne<CalendarCoverPicture>()
                .WithMany()
                .HasForeignKey(e => e.CoverPictureId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne<WorldList>()
                .WithMany()
                .HasForeignKey(e => e.WorldListId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasIndex(e => e.Name).HasDatabaseName("ix_calendar_template_name");
        });

        builder.Entity<CalendarEvent>(entity =>
        {
            entity.ToTable("calendar_event");
            entity.Ignore(e => e.AutoLinks);
            entity.Ignore(e => e.BlueskyPictures);
            entity.Ignore(e => e.BlueskyVideo);
            entity.Ignore(e => e.BlueskyGif);
            entity.Property(e => e.BlueskyPictureIds).HasColumnType("jsonb");
            entity.Property(e => e.BlueskyPictureAlts).HasColumnType("jsonb");
            entity.Property(e => e.BlueskyWhoCanReply).HasColumnType("jsonb");
            entity.Property(e => e.BlueskyLanguages).HasColumnType("jsonb");
            entity.HasOne<CalendarCoverPicture>()
                .WithMany()
                .HasForeignKey(e => e.CoverPictureId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Title).HasMaxLength(CalendarEvent.MaxTitleLength);
            entity.Property(e => e.Description).HasMaxLength(CalendarEvent.MaxDescriptionLength);
            entity.Property(e => e.VRChatTitle).HasMaxLength(CalendarEvent.MaxTitleLength);
            entity.Property(e => e.VRChatDescription).HasMaxLength(CalendarEvent.MaxDescriptionLength);
            entity.Property(e => e.DiscordTitle).HasMaxLength(CalendarEvent.MaxTitleLength);
            entity.Property(e => e.DiscordDescription).HasMaxLength(CalendarEvent.MaxDescriptionLength);
            entity.Property(e => e.GoogleTitle).HasMaxLength(CalendarEvent.MaxTitleLength);
            entity.Property(e => e.GoogleDescription).HasMaxLength(CalendarEvent.MaxDescriptionLength);
            entity.Property(e => e.GoogleColour).HasMaxLength(Modbot.Core.Calendar.CalendarGoogleColours.MaxColourLength);
            entity.Property(e => e.GoogleShowAs)
                .HasMaxLength(Modbot.Core.Calendar.CalendarGoogleColours.MaxShowAsLength)
                .HasDefaultValue(Modbot.Core.Calendar.CalendarGoogleColours.Free);
            entity.Property(e => e.BlueskyTitle).HasMaxLength(CalendarEvent.MaxTitleLength);
            entity.Property(e => e.BlueskyDescription).HasMaxLength(CalendarEvent.MaxDescriptionLength);
            entity.Property(e => e.BlueskyVideoUrl).HasMaxLength(2048);
            entity.Property(e => e.BlueskyVideoAlt).HasMaxLength(2000);
            entity.Property(e => e.BlueskyGifUrl).HasMaxLength(2048);
            entity.Property(e => e.BlueskyGifAlt).HasMaxLength(2000);
            entity.Property(e => e.TimeZone).HasMaxLength(64);
            entity.Property(e => e.Repeat).HasMaxLength(16);
            entity.Property(e => e.RepeatDays).HasColumnType("jsonb");
            entity.Property(e => e.WorldId).HasColumnType("text");
            entity.Property(e => e.AccessType).HasMaxLength(16);
            entity.Property(e => e.Region).HasMaxLength(16);
            entity.Property(e => e.ImageUrl).HasMaxLength(2048);
            entity.Property(e => e.VRChatImageId).HasColumnType("text").HasColumnName("vrchat_image_id");
            entity.Property(e => e.PublishToVRChat).HasColumnName("publish_to_vrchat");
            entity.Property(e => e.Category).HasMaxLength(32);
            entity.Property(e => e.Languages).HasColumnType("jsonb");
            entity.Property(e => e.Platforms).HasColumnType("jsonb");
            entity.Property(e => e.Tags).HasColumnType("jsonb");
            entity.Property(e => e.Visibility).HasMaxLength(16);
            entity.Property(e => e.ChannelId).HasColumnType("text");
            entity.Property(e => e.MentionRoleId).HasColumnType("text");
            entity.Property(e => e.State).HasMaxLength(16);
            entity.Property(e => e.MadeOnVRChat).HasColumnName("made_on_vrchat");
            // Every event before 2026-10-02 repeated every day, week or month, never further apart.
            entity.Property(e => e.RepeatEvery).HasDefaultValue(1);
            entity.Property(e => e.VRChatHostEarlyJoinMinutes).HasColumnName("vrchat_host_early_join_minutes");
            entity.Property(e => e.VRChatGuestEarlyJoinMinutes).HasColumnName("vrchat_guest_early_join_minutes");
            entity.Property(e => e.VRChatCloseInstanceAfterEndMinutes).HasColumnName("vrchat_close_instance_after_end_minutes");
            entity.Property(e => e.VRChatRoleIds).HasColumnType("jsonb").HasColumnName("vrchat_role_ids");
            entity.Property(e => e.VRChatUsesInstanceOverflow).HasColumnName("vrchat_uses_instance_overflow");
            entity.Property(e => e.VRChatFeatured).HasColumnName("vrchat_featured");
            entity.Property(e => e.VRChatPictureId).HasColumnType("text").HasColumnName("vrchat_picture_id");
            entity.Property(e => e.InviteStaffUserIds).HasColumnType("jsonb");
            entity.Property(e => e.AnnounceFirstJoinInVRChat).HasColumnName("announce_first_join_in_vrchat");

            // The scheduler's question every pass: which events are still live.
            entity.HasIndex(e => e.State).HasDatabaseName("ix_calendar_event_state");

            // A deleted list leaves the events that once used it with their last world. The page
            // refuses to delete a list a draft or live event still uses.
            entity.HasOne<WorldList>()
                .WithMany()
                .HasForeignKey(e => e.WorldListId)
                .OnDelete(DeleteBehavior.SetNull);

            // Every place an event goes has to follow the dates changed on their own, so they come
            // with the event on every read rather than when somebody remembers to ask (§2.2).
            entity.HasMany(e => e.DateChanges)
                .WithOne()
                .HasForeignKey(c => c.EventId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.Navigation(e => e.DateChanges).AutoInclude();

            // Any number of Modbot's own categories. A category taken away leaves the events that
            // used it without it; an event deleted for good lets go of its categories.
            entity.HasMany(e => e.Categories)
                .WithMany()
                .UsingEntity(
                    "calendar_event_category",
                    toCategory => toCategory.HasOne(typeof(CalendarCategory)).WithMany().HasForeignKey("category_id").OnDelete(DeleteBehavior.Cascade),
                    toEvent => toEvent.HasOne(typeof(CalendarEvent)).WithMany().HasForeignKey("event_id").OnDelete(DeleteBehavior.Cascade),
                    join =>
                    {
                        join.ToTable("calendar_event_category");
                        join.HasKey("event_id", "category_id");
                        join.HasIndex("category_id").HasDatabaseName("ix_calendar_event_category_category_id");
                    });

            entity.Navigation(e => e.Categories).AutoInclude();
        });

        builder.Entity<CalendarCategory>(entity =>
        {
            entity.ToTable("calendar_category");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Name).HasMaxLength(CalendarCategory.MaxNameLength);
            entity.Property(e => e.BlueskyTag).HasMaxLength(CalendarCategory.MaxBlueskyTagLength);
        });

        builder.Entity<CalendarDateChange>(entity =>
        {
            entity.ToTable("calendar_date_change");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Title).HasMaxLength(CalendarEvent.MaxTitleLength);
            entity.Property(e => e.Description).HasMaxLength(CalendarEvent.MaxDescriptionLength);

            // The date's own values as JSON text; two values compare equal when they write out the same.
            entity.Property(e => e.OwnValues)
                .HasColumnType("jsonb")
                .HasConversion(
                    v => CalendarDateValues.Write(v),
                    s => CalendarDateValues.Read(s),
                    new ValueComparer<CalendarDateOwnValues?>(
                        (a, b) => CalendarDateValues.Write(a) == CalendarDateValues.Write(b),
                        v => (CalendarDateValues.Write(v) ?? string.Empty).GetHashCode(),
                        v => CalendarDateValues.Read(CalendarDateValues.Write(v))));
            entity.Property(e => e.VRChatId).HasColumnType("text").HasColumnName("vrchat_id");
            entity.Property(e => e.VRChatSentStartsAt).HasColumnName("vrchat_sent_starts_at");
            entity.Property(e => e.CancelPostChannelId).HasColumnType("text");
            entity.Property(e => e.CancelPostId).HasColumnType("text");
            entity.Property(e => e.VRChatSentFingerprint).HasMaxLength(64).HasColumnName("vrchat_sent_fingerprint");
            entity.Property(e => e.VRChatFailedFingerprint).HasMaxLength(64).HasColumnName("vrchat_failed_fingerprint");
            entity.Property(e => e.VRChatError).HasMaxLength(1024).HasColumnName("vrchat_error");
            entity.Property(e => e.VRChatErrorAt).HasColumnName("vrchat_error_at");
            entity.Property(e => e.GoogleSentFingerprint).HasMaxLength(64);
            entity.Property(e => e.GoogleFailedFingerprint).HasMaxLength(64);
            entity.Property(e => e.GoogleError).HasMaxLength(1024);

            // One change per date.
            entity.HasIndex(e => new { e.EventId, e.PlannedStartsAt })
                .IsUnique()
                .HasDatabaseName("ux_calendar_date_change_date");
        });

        builder.Entity<WorldList>(entity =>
        {
            entity.ToTable("world_list");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Name).HasMaxLength(WorldList.MaxNameLength);

            // The Seen list, made by the migration that adds it. Its worlds are not stored.
            entity.HasData(new WorldList
            {
                Id = WorldList.SeenId,
                Name = WorldList.SeenName,
                CreatedAt = new DateTimeOffset(2026, 10, 15, 0, 0, 0, TimeSpan.Zero),
                UpdatedAt = new DateTimeOffset(2026, 10, 15, 0, 0, 0, TimeSpan.Zero),
            });
        });

        builder.Entity<WorldListItem>(entity =>
        {
            entity.ToTable("world_list_item");
            entity.HasKey(e => new { e.ListId, e.WorldId });
            entity.Property(e => e.WorldId).HasColumnType("text");

            entity.HasOne<WorldList>()
                .WithMany()
                .HasForeignKey(e => e.ListId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<WorldListShuffle>(entity =>
        {
            entity.ToTable("world_list_shuffle");
            entity.HasKey(e => new { e.ListId, e.EventId });
            entity.Property(e => e.Order).HasColumnType("jsonb").HasColumnName("world_order");
            entity.Property(e => e.Played).HasColumnType("jsonb");
            entity.Property(e => e.LastPlayed).HasColumnType("text");

            entity.HasOne<WorldList>()
                .WithMany()
                .HasForeignKey(e => e.ListId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne<CalendarEvent>()
                .WithMany()
                .HasForeignKey(e => e.EventId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<WorldPick>(entity =>
        {
            entity.ToTable("world_pick");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Kind).HasMaxLength(16);
            entity.Property(e => e.WorldId).HasColumnType("text");

            // The lock on a date's world: one date pick standing per event and date, however many
            // passes, people and restarts race for it.
            entity.HasIndex(e => new { e.EventId, e.OccurrenceStartsAt })
                .HasDatabaseName("ux_world_pick_date")
                .IsUnique()
                .HasFilter("kind = 'date' AND put_back_at IS NULL");

            // The event popup's question: what has been picked for this date.
            entity.HasIndex(e => new { e.EventId, e.OccurrenceStartsAt, e.PickedAt })
                .HasDatabaseName("ix_world_pick_event_date");

            // No key to the list: a pick is history, and stays after its list is deleted.
            entity.HasOne<CalendarEvent>()
                .WithMany()
                .HasForeignKey(e => e.EventId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<CalendarEventPlace>(entity =>
        {
            entity.ToTable("calendar_event_place");
            entity.HasKey(e => new { e.EventId, e.Place });

            entity.Property(e => e.Place).HasMaxLength(16);
            entity.Property(e => e.State).HasMaxLength(16);
            entity.Property(e => e.ExternalId).HasColumnType("text");
            entity.Property(e => e.ChannelId).HasColumnType("text");
            entity.Property(e => e.GoogleCalendarId).HasColumnType("text");
            entity.Property(e => e.GoogleLink).HasColumnType("text");
            entity.Property(e => e.SentFingerprint).HasMaxLength(64);
            entity.Property(e => e.FailedFingerprint).HasMaxLength(64);
            entity.Property(e => e.Error).HasMaxLength(1024);
            entity.Property(e => e.MissingGroupPermission).HasMaxLength(64);
            entity.Property(e => e.VRChatUpdatedAt).HasColumnName("vrchat_updated_at");
            entity.Property(e => e.CreateSent).HasColumnType("jsonb");
            entity.Property(e => e.Problems).HasColumnType("jsonb");
            entity.Property(e => e.GoogleSeenTitle).HasColumnType("text");
            entity.Property(e => e.GoogleSeenRest).HasMaxLength(64);
            entity.Property(e => e.GoogleNote).HasMaxLength(256);

            entity.HasOne<CalendarEvent>()
                .WithMany()
                .HasForeignKey(e => e.EventId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<CalendarOldPost>(entity =>
        {
            entity.ToTable("calendar_old_post");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.ChannelId).HasColumnType("text");
            entity.Property(e => e.MessageId).HasColumnType("text");

            // The Discord loop's question every pass: which cards still up are due to come down.
            entity.HasIndex(e => e.EndsAt)
                .HasDatabaseName("ix_calendar_old_post_up")
                .HasFilter("removed_at IS NULL");

            entity.HasOne<CalendarEvent>()
                .WithMany()
                .HasForeignKey(e => e.EventId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // The entries on the Twitch schedule: one row per weekly day or single date, kept after the entry is
        // deleted from Twitch (removed_at). Written as lower case words ("single", "weekly").
        builder.Entity<CalendarTwitchEntryRow>(entity =>
        {
            entity.ToTable("calendar_twitch_entry");
            entity.HasKey(e => new { e.EventId, e.Slot });

            entity.Property(e => e.Slot).HasMaxLength(64);
            entity.Property(e => e.Kind)
                .HasMaxLength(16)
                .HasConversion(
                    v => v.ToString().ToLowerInvariant(),
                    s => Enum.Parse<Modbot.Core.Calendar.CalendarTwitchEntryKind>(s, true));
            entity.Property(e => e.TwitchId).HasColumnType("text");
            entity.Property(e => e.State).HasMaxLength(16);
            entity.Property(e => e.SentMarker).HasMaxLength(64);
            entity.Property(e => e.FailedMarker).HasMaxLength(64);
            entity.Property(e => e.Error).HasMaxLength(1024);

            // Delete Modbot's entries from Twitch asks every entry still there, across events.
            entity.HasIndex(e => e.UpdatedAt)
                .HasDatabaseName("ix_calendar_twitch_entry_up")
                .HasFilter("removed_at IS NULL");

            entity.HasOne<CalendarEvent>()
                .WithMany()
                .HasForeignKey(e => e.EventId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<CalendarRolePing>(entity =>
        {
            entity.ToTable("calendar_role_ping");
            entity.HasKey(e => new { e.EventId, e.StartsAt });

            entity.HasOne<CalendarEvent>()
                .WithMany()
                .HasForeignKey(e => e.EventId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<CalendarOpening>(entity =>
        {
            entity.ToTable("calendar_opening");

            // The key is the promise: one attempt per occurrence, however many restarts.
            entity.HasKey(e => new { e.EventId, e.OccurrenceStartsAt });

            entity.Property(e => e.Location).HasColumnType("text");
            entity.Property(e => e.Error).HasMaxLength(1024);
            entity.Property(e => e.FirstJoinDiscordPostError).HasMaxLength(1024);
            entity.Property(e => e.FirstJoinVRChatPostedAt).HasColumnName("first_join_vrchat_posted_at");
            entity.Property(e => e.FirstJoinVRChatPostError).HasMaxLength(1024).HasColumnName("first_join_vrchat_post_error");
            entity.Property(e => e.FirstJoinBlueskyPostError).HasMaxLength(1024);

            entity.HasOne<CalendarEvent>()
                .WithMany()
                .HasForeignKey(e => e.EventId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // One row per date: each side's count is written once, when the date starts.
        builder.Entity<CalendarInterest>(entity =>
        {
            entity.ToTable("calendar_interest");
            entity.HasKey(e => new { e.EventId, e.OccurrenceStartsAt });
            entity.Property(e => e.VRChatInterested).HasColumnName("vrchat_interested");
            entity.Property(e => e.VRChatTakenAt).HasColumnName("vrchat_taken_at");

            entity.HasOne<CalendarEvent>()
                .WithMany()
                .HasForeignKey(e => e.EventId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<EventInviteChoice>(entity =>
        {
            entity.ToTable("event_invite_choice");
            entity.HasKey(e => e.DiscordUserId);
            entity.Property(e => e.DiscordUserId).HasColumnType("text");
            entity.Property(e => e.VRChatUserId).HasColumnType("text").HasColumnName("vrchat_user_id");

            // A list gives a VRChat id as often as a Discord one.
            entity.HasIndex(e => e.VRChatUserId).HasDatabaseName("ix_event_invite_choice_vrchat_user_id");
        });

        builder.Entity<EventAlertSignup>(entity =>
        {
            entity.ToTable("event_alert_signup", t =>
                t.HasCheckConstraint("ck_event_alert_signup_one_target", "(category_id IS NULL) <> (event_id IS NULL)"));
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.DiscordUserId).HasColumnType("text");

            // One row per member per category and per member per event: signing up twice is one sign-up.
            entity.HasIndex(e => new { e.DiscordUserId, e.CategoryId })
                .IsUnique()
                .HasFilter("category_id IS NOT NULL")
                .HasDatabaseName("ux_event_alert_signup_category");
            entity.HasIndex(e => new { e.DiscordUserId, e.EventId })
                .IsUnique()
                .HasFilter("event_id IS NOT NULL")
                .HasDatabaseName("ux_event_alert_signup_event");

            // "Who is signed up for this category?" -- asked when a date is queued.
            entity.HasIndex(e => e.CategoryId).HasDatabaseName("ix_event_alert_signup_category_id");
            entity.HasIndex(e => e.EventId).HasDatabaseName("ix_event_alert_signup_event_id");

            entity.HasOne<CalendarCategory>()
                .WithMany()
                .HasForeignKey(e => e.CategoryId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne<CalendarEvent>()
                .WithMany()
                .HasForeignKey(e => e.EventId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<EventAlertMember>(entity =>
        {
            entity.ToTable("event_alert_member");
            entity.HasKey(e => e.DiscordUserId);
            entity.Property(e => e.DiscordUserId).HasColumnType("text");
            entity.Property(e => e.Way).HasMaxLength(8);
        });

        builder.Entity<EventAlert>(entity =>
        {
            entity.ToTable("event_alert");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            // One alert per date of an event: the promise that nobody is told twice.
            entity.HasIndex(e => new { e.EventId, e.OccurrenceStartsAt })
                .IsUnique()
                .HasDatabaseName("ux_event_alert_event_date");

            // The clean-up of old alerts, and "which are not finished?".
            entity.HasIndex(e => e.QueuedAt).HasDatabaseName("ix_event_alert_queued_at");

            entity.HasOne<CalendarEvent>()
                .WithMany()
                .HasForeignKey(e => e.EventId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<EventAlertDelivery>(entity =>
        {
            entity.ToTable("event_alert_delivery");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.DiscordUserId).HasColumnType("text");
            entity.Property(e => e.Way).HasMaxLength(8);
            entity.Property(e => e.State).HasMaxLength(16);

            // One delivery per member per alert.
            entity.HasIndex(e => new { e.AlertId, e.DiscordUserId })
                .IsUnique()
                .HasDatabaseName("ux_event_alert_delivery_alert_user");

            // "What is waiting?" -- asked every twenty seconds, over the waiting rows only.
            entity.HasIndex(e => e.UpdatedAt)
                .HasFilter("state = 'waiting'")
                .HasDatabaseName("ix_event_alert_delivery_waiting");

            // A purge finds a member's rows by their id.
            entity.HasIndex(e => e.DiscordUserId).HasDatabaseName("ix_event_alert_delivery_discord_user_id");

            entity.HasOne<EventAlert>()
                .WithMany()
                .HasForeignKey(e => e.AlertId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<EventReminder>(entity =>
        {
            entity.ToTable("event_reminder");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.DiscordUserId).HasColumnType("text");
            entity.Property(e => e.State).HasMaxLength(16);

            // At most one waiting reminder per member per date: the promise that nobody is told
            // twice about one date because they asked twice.
            entity.HasIndex(e => new { e.DiscordUserId, e.EventId, e.OccurrenceStartsAt })
                .IsUnique()
                .HasFilter("state = 'waiting'")
                .HasDatabaseName("ux_event_reminder_waiting");

            // "Which are due?" -- asked every twenty seconds, over the waiting rows only.
            entity.HasIndex(e => e.RemindAt)
                .HasFilter("state = 'waiting'")
                .HasDatabaseName("ix_event_reminder_due");

            // A member's own list, and the clean-up of old finished rows.
            entity.HasIndex(e => e.DiscordUserId).HasDatabaseName("ix_event_reminder_discord_user_id");
            entity.HasIndex(e => e.UpdatedAt).HasDatabaseName("ix_event_reminder_updated_at");

            entity.HasOne<CalendarEvent>()
                .WithMany()
                .HasForeignKey(e => e.EventId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<MemberReport>(entity =>
        {
            entity.ToTable("member_report");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.ReporterDiscordId).HasColumnType("text");
            entity.Property(e => e.ReporterName).HasColumnType("text");
            entity.Property(e => e.ReportedDiscordId).HasColumnType("text");
            entity.Property(e => e.ReportedName).HasColumnType("text");
            entity.Property(e => e.ReportedVRChatUserId).HasColumnName("reported_vrchat_user_id").HasColumnType("text");
            entity.Property(e => e.Text).HasColumnType("text");
            entity.Property(e => e.MessageId).HasColumnType("text");
            entity.Property(e => e.MessageChannelId).HasColumnType("text");
            entity.Property(e => e.MessageChannelName).HasColumnType("text");
            entity.Property(e => e.MessageText).HasColumnType("text");
            entity.Property(e => e.MessageAttachments).HasColumnType("jsonb");
            entity.Property(e => e.MessageUrl).HasColumnType("text");
            entity.Property(e => e.State).HasMaxLength(16);
            entity.Property(e => e.ClosedByUsername).HasMaxLength(64);
            entity.Property(e => e.CloseNote).HasMaxLength(MemberReport.MaxCloseNoteLength);
            entity.Property(e => e.ReporterMessageResult).HasMaxLength(300);

            // "You already reported this": one report per reporter per message, in the database so
            // two presses at once cannot make two. The message id goes when retention removes the
            // copy, which ends the promise with it.
            entity.HasIndex(e => new { e.ReporterDiscordId, e.MessageId })
                .IsUnique()
                .HasFilter("message_id IS NOT NULL")
                .HasDatabaseName("ux_member_report_message");

            // "The mods already have your report": at most one open report per reporter per person.
            entity.HasIndex(e => new { e.ReporterDiscordId, e.ReportedDiscordId })
                .IsUnique()
                .HasFilter("state = 'open'")
                .HasDatabaseName("ux_member_report_open");

            // The limits count a reporter's recent rows; the page lists by state and age.
            entity.HasIndex(e => new { e.ReporterDiscordId, e.CreatedAt })
                .HasDatabaseName("ix_member_report_reporter");
            entity.HasIndex(e => new { e.State, e.CreatedAt })
                .HasDatabaseName("ix_member_report_state");
            entity.HasIndex(e => e.ReportedDiscordId)
                .HasDatabaseName("ix_member_report_reported");

            // The clean-up asks for closed rows that still hold their words.
            entity.HasIndex(e => e.ClosedAt)
                .HasFilter("state = 'closed' AND text_removed_at IS NULL")
                .HasDatabaseName("ix_member_report_removable");
        });

        builder.Entity<VRChatFriend>(entity =>
        {
            entity.ToTable("vrchat_friend");
            entity.HasKey(e => e.UserId);
            entity.Property(e => e.UserId).HasColumnType("text");
            entity.Property(e => e.LearnedFrom).HasMaxLength(16);
        });

        builder.Entity<CalendarInvite>(entity =>
        {
            entity.ToTable("calendar_invite");
            entity.HasKey(e => e.Id);

            entity.Property(e => e.Role).HasMaxLength(16);
            entity.Property(e => e.PersonKey).HasColumnType("text");
            entity.Property(e => e.VRChatUserId).HasColumnType("text").HasColumnName("vrchat_user_id");
            entity.Property(e => e.DiscordUserId).HasColumnType("text");
            entity.Property(e => e.State).HasMaxLength(16);
            entity.Property(e => e.Problem).HasMaxLength(1024);

            // One row per person per occurrence: the promise that nobody is invited twice.
            entity.HasIndex(e => new { e.EventId, e.OccurrenceStartsAt, e.PersonKey })
                .IsUnique()
                .HasDatabaseName("ux_calendar_invite_person");

            // The senders' question every pass: what is still to send.
            entity.HasIndex(e => e.State).HasDatabaseName("ix_calendar_invite_state");

            // A purge's question.
            entity.HasIndex(e => e.VRChatUserId).HasDatabaseName("ix_calendar_invite_vrchat_user_id");
            entity.HasIndex(e => e.DiscordUserId).HasDatabaseName("ix_calendar_invite_discord_user_id");

            entity.HasOne<CalendarEvent>()
                .WithMany()
                .HasForeignKey(e => e.EventId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<CalendarFeed>(entity =>
        {
            entity.ToTable("calendar_feed", t =>
                t.HasCheckConstraint("ck_calendar_feed_singleton", "id = 1"));

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.TokenHash).HasMaxLength(64);
            entity.Property(e => e.TokenEncrypted).HasColumnType("text");
        });

        builder.Entity<Giveaway>(entity =>
        {
            entity.ToTable("giveaway");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Name).HasMaxLength(Giveaway.MaxNameLength);
            entity.Property(e => e.Prize).HasMaxLength(Giveaway.MaxPrizeLength);
            entity.Property(e => e.EntryWay).HasMaxLength(16);
            entity.Property(e => e.Emoji).HasMaxLength(64);
            entity.Property(e => e.Weighting).HasMaxLength(32);
            entity.Property(e => e.State).HasMaxLength(16);
            entity.Property(e => e.ChannelId).HasColumnType("text");
            entity.Property(e => e.SeedPromise).HasMaxLength(64);
            entity.Property(e => e.SeedEncrypted).HasColumnType("text");

            // The scheduler's question every pass: which giveaways are still being run.
            entity.HasIndex(e => e.State).HasDatabaseName("ix_giveaway_state");
        });

        builder.Entity<GiveawayPost>(entity =>
        {
            entity.ToTable("giveaway_post");
            entity.HasKey(e => e.GiveawayId);

            entity.Property(e => e.GiveawayId).ValueGeneratedNever();
            entity.Property(e => e.State).HasMaxLength(16);
            entity.Property(e => e.MessageId).HasColumnType("text");
            entity.Property(e => e.ChannelId).HasColumnType("text");
            entity.Property(e => e.SentFingerprint).HasMaxLength(64);
            entity.Property(e => e.FailedFingerprint).HasMaxLength(64);
            entity.Property(e => e.Error).HasMaxLength(1024);

            entity.HasOne<Giveaway>()
                .WithMany()
                .HasForeignKey(e => e.GiveawayId)
                .OnDelete(DeleteBehavior.Cascade);

            // "Which post is this reaction on" -- the only question a reaction can answer with.
            entity.HasIndex(e => e.MessageId).HasDatabaseName("ix_giveaway_post_message");
        });

        builder.Entity<GiveawayEntry>(entity =>
        {
            entity.ToTable("giveaway_entry");

            // One row per person per giveaway, however many times they react.
            entity.HasKey(e => new { e.GiveawayId, e.DiscordUserId });

            entity.Property(e => e.DiscordUserId).HasColumnType("text");
            entity.Property(e => e.KeptOut).HasMaxLength(32);

            entity.HasOne<Giveaway>()
                .WithMany()
                .HasForeignKey(e => e.GiveawayId)
                .OnDelete(DeleteBehavior.Cascade);

            // A purge erases one person's entries across every giveaway at once.
            entity.HasIndex(e => e.DiscordUserId).HasDatabaseName("ix_giveaway_entry_person");
        });

        builder.Entity<GiveawayDraw>(entity =>
        {
            entity.ToTable("giveaway_draw");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Seed).HasMaxLength(128);
            entity.Property(e => e.SeedPromise).HasMaxLength(64);
            entity.Property(e => e.Weighting).HasMaxLength(32);
            entity.Property(e => e.TotalWeight).HasColumnType("bigint");

            entity.HasOne<Giveaway>()
                .WithMany()
                .HasForeignKey(e => e.GiveawayId)
                .OnDelete(DeleteBehavior.Cascade);

            // The key is the promise: one draw per number, so a second attempt at the same number
            // cannot quietly replace the first.
            entity.HasIndex(e => new { e.GiveawayId, e.Number })
                .IsUnique()
                .HasDatabaseName("ux_giveaway_draw_number");
        });

        builder.Entity<GiveawayEntrant>(entity =>
        {
            entity.ToTable("giveaway_entrant");
            entity.HasKey(e => new { e.DrawId, e.Position });

            entity.Property(e => e.Key).HasColumnType("text");
            entity.Property(e => e.VRChatUserId).HasColumnType("text").HasColumnName("vrchat_user_id");
            entity.Property(e => e.DiscordUserId).HasColumnType("text");
            entity.Property(e => e.Name).HasMaxLength(256);
            entity.Property(e => e.KeptOut).HasMaxLength(32);
            entity.Property(e => e.Because).HasMaxLength(512);
            entity.Property(e => e.Measured).HasColumnType("numeric");

            entity.HasOne<GiveawayDraw>()
                .WithMany()
                .HasForeignKey(e => e.DrawId)
                .OnDelete(DeleteBehavior.Cascade);

            // "Has this person won before", and the rows a purge has to find again.
            entity.HasIndex(e => e.Key).HasDatabaseName("ix_giveaway_entrant_key");
        });

        builder.Entity<SavedList>(entity =>
        {
            entity.ToTable("saved_list");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Name).HasMaxLength(SavedList.MaxNameLength);
        });

        builder.Entity<Partner>(entity =>
        {
            entity.ToTable("partner");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Name).HasMaxLength(Partner.MaxNameLength);
            entity.Property(e => e.GroupId).HasMaxLength(Partner.MaxGroupIdLength);
            entity.Property(e => e.Status).HasMaxLength(16);
            entity.Property(e => e.Envoy).HasMaxLength(Partner.MaxEnvoyLength);
            entity.Property(e => e.LastCollabNote).HasMaxLength(Partner.MaxCollabNoteLength);
            entity.Property(e => e.Notes).HasMaxLength(Partner.MaxNotesLength);

            // The page lists the most recent collab first.
            entity.HasIndex(e => e.LastCollabOn).HasDatabaseName("ix_partner_last_collab");
        });

        builder.Entity<FeedbackItem>(entity =>
        {
            entity.ToTable("feedback");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.SenderName).HasMaxLength(64);
            entity.Property(e => e.Kind).HasMaxLength(16);
            entity.Property(e => e.Title).HasMaxLength(FeedbackItem.MaxTitleLength);
            entity.Property(e => e.Details).HasMaxLength(FeedbackItem.MaxDetailsLength);
            entity.Property(e => e.Status).HasMaxLength(16);
            entity.Property(e => e.StatusChangedBy).HasMaxLength(64);

            // The page lists the newest first, and filters by status.
            entity.HasIndex(e => new { e.Status, e.CreatedAt }).HasDatabaseName("ix_feedback_status");
        });

        builder.Entity<GlossaryTerm>(entity =>
        {
            entity.ToTable("glossary_term");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Name).HasMaxLength(GlossaryTerm.MaxNameLength);
            entity.Property(e => e.Meaning).HasMaxLength(GlossaryTerm.MaxMeaningLength);
        });

        builder.Entity<ServerRule>(entity =>
        {
            entity.ToTable("server_rule");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.Title).HasMaxLength(ServerRule.MaxTitleLength);
            entity.Property(e => e.Text).HasMaxLength(ServerRule.MaxTextLength);

            // The page and /rule list the rules in this order.
            entity.HasIndex(e => e.Position).HasDatabaseName("ix_server_rule_position");
        });

        builder.Entity<HealthWatch>(entity =>
        {
            entity.ToTable("modbot_health_watch");

            entity.HasKey(e => e.Check);

            // Named by hand because snake_case would give "check" and "on", both of which are
            // reserved words in PostgreSQL. EF quotes them and it works; hand-written SQL against
            // this table would not, and one day somebody writes some.
            entity.Property(e => e.Check).HasColumnName("check_name").HasMaxLength(32);
            entity.Property(e => e.On).HasColumnName("watched");

            entity.Property(e => e.Detail).HasMaxLength(512);
        });

        builder.Entity<HealthAlertSettings>(entity =>
        {
            entity.ToTable("modbot_health_alert_settings", t =>
                t.HasCheckConstraint("ck_modbot_health_alert_settings_singleton", "id = 1"));

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
        });

        builder.Entity<HealthAlertRecipient>(entity =>
        {
            entity.ToTable("modbot_health_alert_recipient");

            entity.HasKey(e => e.UserId);

            // Cascade: an account that is gone is not a recipient. Accounts are disabled rather
            // than deleted, and a disabled account is skipped when the mail goes out, so this only
            // fires in the rare case where a row really is removed.
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<NotificationRecord>(entity =>
        {
            entity.ToTable("notification");

            entity.HasKey(e => e.Id);

            entity.Property(e => e.Kind).HasMaxLength(128);
            entity.Property(e => e.Severity).HasMaxLength(16);
            entity.Property(e => e.SameAs).HasMaxLength(256);
            entity.Property(e => e.Title).HasMaxLength(256);
            entity.Property(e => e.Body).HasMaxLength(2000);
            entity.Property(e => e.Link).HasMaxLength(512);

            // The deduplication lookup: the newest row sharing a key. Every raise does exactly this
            // one query before it decides whether to write anything at all.
            entity.HasIndex(e => new { e.SameAs, e.LastAt }).HasDatabaseName("ix_notification_same_as");
        });

        builder.Entity<NotificationForPerson>(entity =>
        {
            entity.ToTable("notification_person");

            entity.HasKey(e => new { e.NotificationId, e.UserId });

            entity.HasOne(e => e.Notification)
                .WithMany(n => n.People)
                .HasForeignKey(e => e.NotificationId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            // What the banner at sign-in reads: this person's unseen criticals that reached nothing.
            entity.HasIndex(e => new { e.UserId, e.Waiting, e.SeenAt })
                .HasDatabaseName("ix_notification_person_waiting");
        });

        builder.Entity<NotificationSend>(entity =>
        {
            entity.ToTable("notification_send");

            entity.HasKey(e => e.Id);

            entity.Property(e => e.Channel).HasMaxLength(32);
            entity.Property(e => e.State).HasMaxLength(16);
            entity.Property(e => e.LastError).HasMaxLength(512);

            entity.HasOne(e => e.Notification)
                .WithMany()
                .HasForeignKey(e => e.NotificationId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.State, e.QueuedAt }).HasDatabaseName("ix_notification_send_state");
            entity.HasIndex(e => new { e.NotificationId, e.UserId }).HasDatabaseName("ix_notification_send_for");
        });

        builder.Entity<NotificationChoice>(entity =>
        {
            entity.ToTable("notification_choice");

            entity.HasKey(e => new { e.UserId, e.Channel });

            entity.Property(e => e.Channel).HasMaxLength(32);
            entity.Property(e => e.Level).HasMaxLength(16);

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<NotificationSettings>(entity =>
        {
            entity.ToTable("notification_settings", t =>
                t.HasCheckConstraint("ck_notification_settings_singleton", "id = 1"));

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
        });

        builder.Entity<PersonWatch>(entity =>
        {
            entity.ToTable("person_watch");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.SubjectId).HasColumnType("text");
            entity.Property(e => e.Reason).HasMaxLength(PersonWatch.MaxReasonLength);
            entity.Property(e => e.SetByUsername).HasMaxLength(64);
            entity.Property(e => e.EndedByUsername).HasMaxLength(64);

            // One standing watch per account, and "which of these people are watched?" -- asked on
            // every roster read and every page of the live stream, like the AutoMod flag index.
            entity.HasIndex(e => new { e.SubjectPlatform, e.SubjectId })
                .HasDatabaseName("ux_person_watch_standing")
                .HasFilter("ended_at IS NULL")
                .IsUnique();

            // A person's past watches, newest first, for their popup.
            entity.HasIndex(e => new { e.SubjectPlatform, e.SubjectId, e.SetAt })
                .HasDatabaseName("ix_person_watch_person")
                .IsDescending(false, false, true);
        });

        builder.Entity<ProblemAvatar>(entity =>
        {
            entity.ToTable("problem_avatar");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Name).HasMaxLength(ProblemAvatar.MaxNameLength);
            entity.Property(e => e.NameKey).HasMaxLength(ProblemAvatar.MaxNameLength);
            entity.Property(e => e.AddedByUsername).HasMaxLength(64);

            entity.Property(e => e.AvatarId).HasMaxLength(ProblemAvatar.MaxIdLength);

            // One entry per name, whatever its case: two marks of the same avatar are one. An entry
            // with no name has an empty key, and any number of those may exist.
            entity.HasIndex(e => e.NameKey).IsUnique().HasDatabaseName("ux_problem_avatar_name")
                .HasFilter("name_key <> ''");

            // One entry per id.
            entity.HasIndex(e => e.AvatarId).IsUnique().HasDatabaseName("ux_problem_avatar_avatar_id")
                .HasFilter("avatar_id IS NOT NULL");
        });

        builder.Entity<Appeal>(entity =>
        {
            entity.ToTable("appeal");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.UserId).HasColumnType("text");
            entity.Property(e => e.Note).HasMaxLength(Appeal.MaxNoteLength);
            entity.Property(e => e.LoggedByUsername).HasMaxLength(64);
            entity.Property(e => e.DecidedByUsername).HasMaxLength(64);

            // A person's appeals, newest first, for their profile.
            entity.HasIndex(e => new { e.UserId, e.ReceivedOn })
                .HasDatabaseName("ix_appeal_person")
                .IsDescending(false, true);

            // A year's appeals, for the list and the report.
            entity.HasIndex(e => e.ReceivedOn).HasDatabaseName("ix_appeal_received_on");
        });

        builder.Entity<ClipRequest>(entity =>
        {
            entity.ToTable("clip_request");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.SubjectId).HasColumnType("text");
            entity.Property(e => e.WorldId).HasColumnType("text");
            entity.Property(e => e.InstanceId).HasColumnType("text");
            entity.Property(e => e.BlobHash).HasMaxLength(64);
            entity.Property(e => e.Reason).HasMaxLength(ClipRequest.ReasonMaxLength);

            // One request per action: reading the same fact twice must not ask twice.
            entity.HasIndex(e => e.FactId).IsUnique().HasDatabaseName("ux_clip_request_fact");

            // "What is this device being asked?" -- read on every connect and every poll.
            entity.HasIndex(e => e.DeviceId)
                .HasDatabaseName("ix_clip_request_waiting")
                .HasFilter("status = 0");

            // A moderator's missed clips over a number of days, for the automatic roles.
            entity.HasIndex(e => new { e.ModeratorUserId, e.CreatedAt })
                .HasDatabaseName("ix_clip_request_moderator");
        });

        builder.Entity<AutomaticRole>(entity =>
        {
            entity.ToTable("automatic_role");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.Name).HasMaxLength(100);
            entity.Property(e => e.VRChatRoleId).HasColumnName("vrchat_role_id").HasColumnType("text");
            entity.Property(e => e.DiscordRoleId).HasColumnType("text");
            entity.Property(e => e.WhoDiscordRoleIds).HasColumnType("jsonb");
            entity.Property(e => e.WhoVRChatRoleIds).HasColumnName("who_vrchat_role_ids").HasColumnType("jsonb");
            entity.Property(e => e.MinimumLevelStaffRoleId).HasColumnType("text");
            entity.Property(e => e.TakeBackUserIds).HasColumnType("jsonb");
        });

        builder.Entity<AutomaticRoleGrant>(entity =>
        {
            entity.ToTable("automatic_role_grant");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.RoleId).HasColumnType("text");
            entity.Property(e => e.TakeReason).HasMaxLength(200);

            // The open grant for a person and a role: at most one, however many rules give the role.
            entity.HasIndex(e => new { e.ModbotUserId, e.Kind, e.RoleId })
                .IsUnique()
                .HasDatabaseName("ux_automatic_role_grant_open")
                .HasFilter("taken_at IS NULL");

            // The last time Modbot took a role from a person, read to wait before giving it back.
            entity.HasIndex(e => new { e.ModbotUserId, e.Kind, e.RoleId, e.TakenAt })
                .HasDatabaseName("ix_automatic_role_grant_taken");
        });

        builder.Entity<ClipRequestCursor>(entity =>
        {
            entity.ToTable("clip_request_cursor", t =>
                t.HasCheckConstraint("ck_clip_request_cursor_singleton", "id = 1"));

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
        });

        builder.Entity<HeadsUp>(entity =>
        {
            entity.ToTable("heads_up");

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();

            entity.Property(e => e.GroupId).HasColumnType("text");
            entity.Property(e => e.InstanceId).HasColumnType("text");
            entity.Property(e => e.WorldId).HasColumnType("text");
            entity.Property(e => e.SubjectId).HasColumnType("text");
            entity.Property(e => e.SubjectName).HasMaxLength(Modbot.Shared.HeadsUps.HeadsUpRules.MaxNameLength);
            entity.Property(e => e.Text).HasMaxLength(Modbot.Shared.HeadsUps.HeadsUpRules.MaxTextLength);
            entity.Property(e => e.Place).HasMaxLength(32);
            entity.Property(e => e.PlacedByName).HasMaxLength(64);
            entity.Property(e => e.ClearedByName).HasMaxLength(64);

            // "What stands in this instance?" -- asked on every roster read.
            entity.HasIndex(e => e.InstanceId)
                .HasDatabaseName("ix_heads_up_standing")
                .HasFilter("cleared_at IS NULL");
        });

        builder.Entity<LogEntry>(entity =>
        {
            entity.ToTable("modbot_log");

            entity.HasKey(e => e.Id);

            entity.Property(e => e.Level).HasMaxLength(Logging.Store.LogRow.MaxLevelLength);
            entity.Property(e => e.Source).HasMaxLength(Logging.Store.LogRow.MaxSourceLength);
            entity.Property(e => e.Area).HasMaxLength(Logging.Store.LogRow.MaxAreaLength);
            entity.Property(e => e.Properties).HasColumnType("jsonb");

            // The page reads newest first, and retention reads oldest first; one index answers both.
            entity.HasIndex(e => e.At)
                .HasDatabaseName("ix_modbot_log_at")
                .IsDescending(true);

            // "Show me the errors" is the first thing anybody does on a log page, and on a healthy
            // deployment errors are a thousandth of the rows.
            entity.HasIndex(e => new { e.Level, e.At })
                .HasDatabaseName("ix_modbot_log_level_at")
                .IsDescending(false, true);

            // "Everything this job wrote", which is how a sync problem is read.
            entity.HasIndex(e => new { e.Source, e.At })
                .HasDatabaseName("ix_modbot_log_source_at")
                .IsDescending(false, true);
        });

        base.OnModelCreating(builder);
    }
}
