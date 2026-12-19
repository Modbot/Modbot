namespace Modbot.Core.Data.Entities;

/// <summary>
/// What happened, as a hierarchical <c>platform.domain.action</c> string.
/// </summary>
/// <remarks>
/// <para>
/// Spec 5.3 and 5.9.2. <strong>These were a <c>smallint</c> enum until 2026-09-13.</strong> The enum
/// was smaller on disk and gave exhaustive <c>switch</c> checking, and it cost more than it bought.
/// </para>
/// <para>
/// The deciding failure was not inconvenience. VRChat types its own audit-log <c>eventType</c> as a
/// free-form string — <c>group.member.user.ban</c> — and Modbot translated those into numbers. An
/// event type with no number was <em>counted and not recorded</em>, and the cursor advanced past it.
/// VRChat's audit log has its own retention, so those entries were gone for good. §5.1's entire
/// argument is that history cannot be filled in later; the enum turned "Modbot does not understand this
/// yet" into "this never happened", which is the one outcome the fact log exists to prevent.
/// </para>
/// <para>
/// Around that sat the ordinary friction: <c>GroupInfoChanged</c> and
/// <c>InstancePresenceObserved</c> both had to be appended by hand before a producer could record
/// anything, one of them shipping for a while as a <c>(FactType)203</c> cast; evidence access had no
/// member at all and so was not recorded; and a whole vocabulary-check machinery (§4.3.4.2, since
/// withdrawn) existed to detect a mapping whose spelling is wrong. Strings remove the translation
/// step that created all of it.
/// </para>
/// <para>
/// <strong>Storage was never the real argument.</strong> Measured: a fact costs 326 bytes including
/// indexes, and the longest name here adds about 22 bytes to the column and again to each of the two
/// composite indexes it appears in — roughly 20%. For a typical group that is 240 MB a year becoming
/// 290 MB. At the largest scale Modbot targets it is about fifteen cents a month.
/// </para>
/// <para>
/// <strong>These are <c>const string</c>, deliberately.</strong> Every existing
/// <c>FactType.MemberBanned</c> expression still compiles, and constants still work in
/// <c>switch</c> patterns — so the move cost one rewritten method rather than three hundred edits.
/// Validation belongs at the write boundary (<c>FactWriter</c>), not in a wrapper type, because the
/// entire point is that a value Modbot has never seen is legitimate and must be storable.
/// </para>
/// <para>
/// <strong>Naming rules.</strong> Lowercase, dot-separated, most general segment first. The first
/// segment is the system the fact is about — <c>vrchat</c>, <c>discord</c>, <c>modbot</c> — which
/// makes retention classification a prefix test rather than a table somebody must remember to
/// update. Prefer the upstream system's own word for the action (<c>remove</c>, not <c>kick</c>,
/// because that is what VRChat calls it) so the mapping stays near-identity and a reader comparing
/// the two is not translating in their head.
/// </para>
/// <para>
/// <strong>Renaming one of these is a data migration</strong>, exactly as renumbering the enum was.
/// Adding one is not: an unrecognised value stores and reads back fine, which is the property this
/// change was made for.
/// </para>
/// </remarks>
public static class FactType
{
    // ── VRChat: membership and moderation ──────────────────────────────────────────────────
    public const string MemberJoined = "vrchat.group.member.join";
    public const string MemberLeft = "vrchat.group.member.leave";
    public const string MemberBanned = "vrchat.group.member.ban";
    public const string MemberUnbanned = "vrchat.group.member.unban";

    /// <summary>Removed from the group by a moderator — VRChat's own word for a kick.</summary>
    public const string MemberKicked = "vrchat.group.member.remove";

    public const string RoleGranted = "vrchat.group.role.assign";
    public const string RoleRevoked = "vrchat.group.role.unassign";
    public const string InviteCreated = "vrchat.group.invite.create";

    /// <summary>
    /// The managed group's own metadata changed. The subject is the <em>group</em>, one of the
    /// three fact types for which that is true.
    /// </summary>
    public const string GroupInfoChanged = "vrchat.group.update";

    /// <summary>
    /// The first full sweep of the member list: how many members there were, and when. The
    /// subject is the group.
    /// </summary>
    /// <remarks>
    /// One fact, not one join per member. Recording 4,700 "joined" facts on the first sweep would
    /// say 4,700 people joined on the day Modbot was installed, which is false and would put a
    /// spike in every chart forever (member and ban sync design §4).
    /// </remarks>
    public const string MembersSnapshot = "vrchat.group.members.snapshot";

    /// <summary>The first full sweep of the ban list. Same reasoning as <see cref="MembersSnapshot"/>.</summary>
    public const string BansSnapshot = "vrchat.group.bans.snapshot";

    // ── VRChat: everything else the group's audit log records ──────────────────────────────
    //
    // All of these are things somebody did in the group, so all are moderation history: kept
    // forever (retention is a prefix test, and vrchat.group.* is not a presence prefix) and shown
    // to anyone who may read the audit log. The subject is whatever VRChat put in targetId --
    // documented only as "typically a UserID, GroupID, GroupRoleID, or Location" -- carried
    // through untouched and never parsed (spec 3.1.1).

    /// <summary>A role's name, permissions or settings changed. The subject is probably the role.</summary>
    public const string RoleUpdated = "vrchat.group.role.update";

    public const string JoinRequestCreated = "vrchat.group.request.create";
    public const string JoinRequestRejected = "vrchat.group.request.reject";
    public const string JoinRequestBlocked = "vrchat.group.request.block";

    public const string GroupPostCreated = "vrchat.group.post.create";
    public const string GroupPostDeleted = "vrchat.group.post.delete";

    /// <summary>A group post was changed. VRChat's entry carries the changed title and text as old and new.</summary>
    public const string GroupPostUpdated = "vrchat.group.post.update";

    /// <summary>
    /// A group instance was opened, closed, changed or announced into. The subject is probably a
    /// location. <strong>Not</strong> <c>vrchat.instance.*</c>: that prefix is a client's presence
    /// report and ages out; these are group moderation and do not.
    /// </summary>
    public const string GroupInstanceCreated = "vrchat.group.instance.create";
    public const string GroupInstanceClosed = "vrchat.group.instance.close";
    public const string GroupInstanceUpdated = "vrchat.group.instance.update";
    public const string GroupInstanceAnnouncement = "vrchat.group.instance.announcement";

    /// <summary>
    /// Ejected from a group instance -- separate from <see cref="MemberKicked"/>, which is removal
    /// from the group. Folding them together would blend two different actions into one count.
    /// </summary>
    public const string GroupInstanceKick = "vrchat.group.instance.kick";
    public const string GroupInstanceWarn = "vrchat.group.instance.warn";

    public const string CalendarEventCreated = "vrchat.group.calendar-event.create";
    public const string CalendarEventDeleted = "vrchat.group.calendar-event.delete";
    public const string CalendarEventSeriesUpdated = "vrchat.group.calendar-event.series.update";
    public const string CalendarEventSeriesDeleted = "vrchat.group.calendar-event.series.delete";

    // ── VRChat: user profiles (user profile sync design) ───────────────────────────────────
    //
    // Written by the profile sync, which fetches one user at a time from users.read. The subject
    // is always the VRChat user; there is never an actor, because a profile says what a person
    // looks like and nothing about who changed it. Kept forever: a bio as it stood when a ban was
    // issued is exactly the kind of history that cannot be filled in later.

    /// <summary>
    /// The first time this user's profile was fetched. Carries a small baseline -- display name,
    /// age verification status, join date -- so the timeline has a starting point to diff from.
    /// </summary>
    public const string UserProfileFirstSeen = "vrchat.user.profile.first-seen";

    /// <summary>
    /// A refresh found something different from last time. The payload is
    /// <c>{changed: {field: {old, new}}}</c>, the same shape the audit-log mapper lifts under
    /// <c>changed</c>, so one reader of the timeline meets one diff shape.
    /// </summary>
    public const string UserProfileChanged = "vrchat.user.profile.changed";

    /// <summary>VRChat answered 404 for a user it used to know -- usually a deleted account.</summary>
    public const string UserProfileNotFound = "vrchat.user.profile.not-found";

    /// <summary>
    /// A refresh saw VRChat report the user as 18+ verified for the first time. Written once per
    /// user; the flag it sets is sticky and a later "hidden" writes nothing.
    /// </summary>
    public const string UserAgeVerified = "vrchat.user.age-verified";

    // ── Modbot: moderator overrides on a VRChat user's record ──────────────────────────────

    /// <summary>A moderator marked the user as 18+ verified by hand. The actor is the moderator.</summary>
    public const string UserAgeFlagSet = "modbot.user-profile.age-flag.set";

    /// <summary>
    /// A moderator cleared the 18+ flag. The only way it is ever cleared -- a sync cannot -- so
    /// this fact is the whole audit trail of that decision, and it always names who made it.
    /// </summary>
    public const string UserAgeFlagCleared = "modbot.user-profile.age-flag.cleared";

    // ── VRChat: presence ───────────────────────────────────────────────────────────────────
    public const string InstanceJoined = "vrchat.instance.join";
    public const string InstanceLeft = "vrchat.instance.leave";
    public const string AvatarChanged = "vrchat.avatar.change";

    /// <summary>
    /// This person was already here when the reporting client arrived — arrival time unknown and
    /// earlier.
    /// </summary>
    /// <remarks>
    /// Not a weaker <see cref="InstanceJoined"/> but a different claim. VRChat emits
    /// <c>OnPlayerJoined</c> for everyone already present whenever anybody enters, so recording
    /// those as arrivals invents a join for every occupant every time a moderator walks into a
    /// instance — silently, since nothing errors and the numbers are simply wrong. Carries
    /// <c>occurred_before</c> rather than a point in time.
    /// </remarks>
    public const string InstancePresenceObserved = "vrchat.instance.presence";

    /// <summary>
    /// A moderator's client reported that VRChat's log stopped while they were in this instance.
    /// The subject is the moderator; the time is the last line the log wrote.
    /// </summary>
    /// <remarks>
    /// Not a leave. Whether the moderator is still standing there is unknown -- VRChat may have
    /// crashed, or the machine slept -- only that their client can no longer see the instance. It ends
    /// that moderator's watch (<c>InstanceWatching</c>), so nobody they last saw stays listed as present.
    /// Sent once per stop, never as a repeating "still here". Presence class, by prefix.
    /// </remarks>
    public const string InstanceLogStopped = "vrchat.instance.log-stopped";

    /// <summary>
    /// One of several VRChat clients on a moderator's PC said it is in this instance. The subject is
    /// that client's own account; the time is when the app first saw it there.
    /// </summary>
    /// <remarks>
    /// Sent only while two or more VRChat clients run on one PC, once per visit. Two reports of one
    /// join are stored once, so a second client in the same instance could otherwise have no report
    /// of its own, and its watch would not outlast the first client leaving. Only the who-is-watching
    /// rule (<c>InstanceWatching</c>) acts on it: it is not an arrival, and no count, daily total or
    /// alert reads it. Presence class, by prefix.
    /// </remarks>
    public const string InstanceClientHere = "vrchat.instance.client_here";

    /// <summary>
    /// A moderator's client said VRChat's away value turned on: the headset came off, a SteamVR menu
    /// opened or End was pressed. The subject is the moderator; the time is when the client heard it.
    /// </summary>
    /// <remarks>
    /// Only the who-is-watching rule (<c>InstanceWatching</c>) and Ask for help's delivery act on it: after
    /// five minutes away a moderator stops counting as watching. It is not an arrival, and no count, daily
    /// total or alert reads it. Presence class, by prefix.
    /// </remarks>
    public const string InstanceAway = "vrchat.instance.away";

    /// <summary>The moderator came back after an <see cref="InstanceAway"/>. Handled the same way.</summary>
    public const string InstanceBack = "vrchat.instance.back";

    /// <summary>
    /// A moderator saved a clip on their own PC while they were in this instance. The subject is
    /// the moderator; the time is when they pressed Save. Payload: <c>clipHash</c> (the file's
    /// SHA-256), <c>clipBytes</c>, and their display name.
    /// </summary>
    /// <remarks>
    /// Never the clip. The companion sends this only when the moderator ticked the box for it, and
    /// only to the server whose group owns the instance (clips design spec §16). It is what lets a
    /// case file say "Clip saved on Alex's PC at 21:14" before anybody has uploaded anything, and
    /// what lets the server recognise the file when somebody does: a file whose SHA-256 matches is
    /// that clip. Presence class, by prefix, so it ages out with the rest of presence; once the clip
    /// is attached, where and when it was saved is kept with the file itself.
    /// </remarks>
    public const string InstanceClipSaved = "vrchat.instance.clip-saved";

    // ── Discord (M5) ───────────────────────────────────────────────────────────────────────
    //
    // Everything here has subject_platform = Discord and, where somebody did it, an actor on
    // Discord too. Moderation actions -- bans, kicks, timeouts, role changes, messages removed by a
    // moderator -- come from the server's audit log when the bot may read it, because only the audit
    // log says who did it, and carry its entry id as `auditEntryId`. Without that permission they
    // come from the gateway's own events, with no actor. Voice is presence and ages out with it;
    // the rest is membership and moderation history and is kept.

    public const string DiscordMemberJoined = "discord.member.join";
    public const string DiscordMemberLeft = "discord.member.leave";

    /// <summary>
    /// The first full read of the server's member list: how many members there were. The subject is
    /// the server. One fact rather than a join per member, for the reason <see cref="MembersSnapshot"/> gives.
    /// </summary>
    public const string DiscordMembersSnapshot = "discord.members.snapshot";

    public const string DiscordMemberBanned = "discord.member.ban";
    public const string DiscordMemberUnbanned = "discord.member.unban";
    public const string DiscordMemberKicked = "discord.member.kick";

    /// <summary>Timed out, or a timeout changed. Payload: <c>until</c>.</summary>
    public const string DiscordMemberTimedOut = "discord.member.timeout";

    /// <summary>A timeout taken off before it ran out.</summary>
    public const string DiscordMemberTimeoutRemoved = "discord.member.timeout.remove";

    /// <summary>Their server nickname changed. Payload: <c>old</c> and <c>new</c>.</summary>
    public const string DiscordMemberNicknameChanged = "discord.member.nickname";

    public const string DiscordVoiceJoined = "discord.voice.join";
    public const string DiscordVoiceLeft = "discord.voice.leave";

    /// <summary>Moved from one voice channel to another without leaving. Payload: <c>from</c> and <c>channelId</c>.</summary>
    public const string DiscordVoiceMoved = "discord.voice.move";

    public const string DiscordRoleGranted = "discord.role.assign";
    public const string DiscordRoleRevoked = "discord.role.unassign";

    // ── Discord account linking (Discord account linking design §9) ────────────────────────

    /// <summary>
    /// A Discord account and a VRChat account were proved to be the same person. Subject is the
    /// VRChat user, so it sits in their history; actor is the Discord account. Payload: Discord id
    /// and name, VRChat display name, which side they started from, the link it replaced.
    /// </summary>
    public const string DiscordLinkCreated = "discord.link.create";

    /// <summary>A link ended. Subject is the VRChat user. Payload: Discord id, and who ended it.</summary>
    public const string DiscordLinkRemoved = "discord.link.remove";

    /// <summary>Modbot gave a linked member a role. Subject is the Discord account; no actor.</summary>
    public const string DiscordLinkRoleGranted = "discord.link.role.grant";

    /// <summary>Modbot took away a role it had given. Subject is the Discord account; no actor.</summary>
    public const string DiscordLinkRoleRemoved = "discord.link.role.remove";

    /// <summary>
    /// A new member was sent the link prompt. Subject is the Discord account. Payload: <c>dm</c>,
    /// <c>channel</c> or <c>none</c>, and the error when there was one. Short retention: plumbing.
    /// </summary>
    public const string DiscordLinkPrompted = "discord.link.prompt";

    /// <summary>
    /// A new member was sent the smart welcome (smart welcome design §6). Subject is the Discord
    /// account. Payload: <c>via</c> (<c>dm</c>, <c>channel</c>, <c>both</c> or <c>none</c> when nothing
    /// could be delivered), <c>steps</c>, and <c>error</c> when something failed. Short retention:
    /// plumbing.
    /// </summary>
    public const string DiscordWelcomeSent = "discord.welcome.send";

    // ── The join gate (join gate design §7) ────────────────────────────────────────────────
    //
    // Subject is the Discord account at the gate. A person who let somebody in, removed them, held
    // new joiners or lifted the hold is the actor (a Modbot account); the automatic ones have none.

    /// <summary>They did the steps and Modbot gave them the member role. Payload: the role, the steps.</summary>
    public const string DiscordGatePassed = "discord.gate.pass";

    /// <summary>A moderator let them in from Modbot, or they got the member role in Discord. Payload: <c>by</c>.</summary>
    public const string DiscordGateLetIn = "discord.gate.let-in";

    /// <summary>Removed at the gate: for not finishing, or by a moderator. Payload: <c>by</c>, minutes counted.</summary>
    public const string DiscordGateRemoved = "discord.gate.remove";

    /// <summary>Discord refused to remove them at the gate, so the gate stopped trying. Payload: the error.</summary>
    public const string DiscordGateRemoveRefused = "discord.gate.remove-refused";

    /// <summary>Warned once, halfway to removal. Payload: <c>dm</c>, <c>channel</c> or <c>none</c>. Short retention.</summary>
    public const string DiscordGateWarned = "discord.gate.warn";

    /// <summary>New joiners are held at the gate. Subject is the server. Payload: <c>by</c> (<c>person</c> or <c>spike</c>).</summary>
    public const string DiscordGateHeld = "discord.gate.hold";

    /// <summary>The hold was lifted. Subject is the server.</summary>
    public const string DiscordGateHoldLifted = "discord.gate.hold-lift";

    /// <summary>The server's invites were paused through Discord. Subject is the server. Payload: until when.</summary>
    public const string DiscordGateInvitesPaused = "discord.gate.invites-pause";

    // ── Role and ban sync (M5 §3 and §4; Discord sync design) ──────────────────────────────
    //
    // Modbot changed somebody's standing on one platform because of something that happened on the
    // other. The subject is the person on the platform that was changed; there is no actor,
    // because nobody pressed anything at that moment -- the payload names the fact that caused it
    // and the person who did that. Kept at moderation retention: a copied ban is a ban, and "why
    // am I banned here when I did nothing here" has to stay answerable.

    /// <summary>A ban was copied to the other platform. Payload: which way, the cause, the reason sent.</summary>
    public const string CopiedBan = "modbot.copy.ban";

    /// <summary>An unban was copied to the other platform.</summary>
    public const string CopiedUnban = "modbot.copy.unban";

    /// <summary>A ban was copied into Discord as a removal from the server rather than a ban.</summary>
    public const string CopiedRemove = "modbot.copy.remove";

    /// <summary>A paired role was given, because the deciding side had it.</summary>
    public const string CopiedRoleGiven = "modbot.copy.role.give";

    /// <summary>A paired role was taken away, because the deciding side did not have it.</summary>
    public const string CopiedRoleTaken = "modbot.copy.role.take";

    /// <summary>
    /// A copy was refused by the platform it was sent to. Its own type, for the reason
    /// <see cref="ActionFailed"/> is: nothing that counts bans may ever count one that did not
    /// happen. Distinct from <see cref="SyncFailed"/>, which is a background sync job giving up.
    /// </summary>
    public const string CopyFailed = "modbot.copy.failed";

    /// <summary>
    /// A pair with nobody deciding found the two sides disagreeing, and changed nothing (M5 §3.1).
    /// Written once per person per pair until they agree again.
    /// </summary>
    public const string RolesDisagree = "modbot.copy.disagree";

    /// <summary>
    /// A moderator deleted somebody's messages. The subject is the author, the actor the moderator.
    /// Payload: <c>channelId</c> and <c>count</c>. The messages themselves stay stored, marked deleted.
    /// </summary>
    public const string DiscordMessagesRemoved = "discord.message.remove";

    /// <summary>A moderator deleted many messages at once. The subject is the channel. Payload: <c>count</c>.</summary>
    public const string DiscordMessagesBulkRemoved = "discord.message.bulk-remove";

    // Channels and roles changed in Discord, from the audit log. The subject is the channel or role;
    // the channel and role lists themselves are kept by the server index, not by these.
    public const string DiscordChannelCreated = "discord.channel.create";
    public const string DiscordChannelChanged = "discord.channel.update";
    public const string DiscordChannelDeleted = "discord.channel.delete";
    public const string DiscordRoleCreated = "discord.role.create";
    public const string DiscordRoleChanged = "discord.role.update";
    public const string DiscordRoleDeleted = "discord.role.delete";

    /// <summary>
    /// A Discord role gained a permission the permission watch tells staff about, or was made with
    /// one. The subject is the role. Payload: <c>name</c>, <c>permissions</c> (the names, as text),
    /// <c>action</c> (<c>removed</c> or <c>kept</c>) and, when removal was tried and refused, <c>error</c>.
    /// </summary>
    public const string DiscordRoleGainedPermission = "discord.permission.role";

    /// <summary>
    /// A Discord member, a bot among them, was given a role that carries a permission the permission
    /// watch tells staff about. The subject is the member. Payload: <c>displayName</c>, <c>roleId</c>,
    /// <c>roleName</c>, <c>permissions</c>, <c>action</c> (<c>removed</c> or <c>kept</c>) and, when removal
    /// was tried and refused, <c>error</c>.
    /// </summary>
    public const string DiscordMemberGainedPermission = "discord.permission.member";

    /// <summary>
    /// A member opened a ticket: a private thread with staff. The subject is the member. Payload:
    /// <c>ticketId</c>, <c>type</c> (the type's name), <c>threadId</c> and <c>channelId</c>.
    /// </summary>
    public const string DiscordTicketOpened = "discord.ticket.open";

    /// <summary>
    /// A ticket was closed. The subject is the member who opened it; the actor is who closed it.
    /// Payload: <c>ticketId</c>, <c>type</c>, <c>threadId</c>, <c>transcript</c> (<c>posted</c>, <c>none</c>
    /// when no channel is set) and <c>messages</c>, how many were in it.
    /// </summary>
    public const string DiscordTicketClosed = "discord.ticket.close";

    /// <summary>
    /// A ticket's thread was deleted by staff. The subject is the member who opened it; the actor is
    /// who deleted it. Payload: <c>ticketId</c>, <c>type</c> and <c>threadId</c>.
    /// </summary>
    public const string DiscordTicketDeleted = "discord.ticket.delete";

    // ── Modbot's Discord bot (foundation §9) ───────────────────────────────────────────────

    /// <summary>
    /// Somebody ran one of the bot's slash commands. Subject is the Discord user; actor is the
    /// Modbot account it is linked to, when there is one. Payload: the command, whether it was
    /// answered or refused, and the VRChat user it looked up if any. Kept forever, like evidence
    /// access: "who looked at whom" is an access record, not noise.
    /// </summary>
    public const string DiscordCommandRun = "modbot.discord.command";

    /// <summary>
    /// A member pressed "Ask to delete my data" under <c>/me</c> (Discord /me design §4). Subject is
    /// the Discord account that asked; no actor. Payload: the Discord username, the linked VRChat
    /// id and name when there is a link, and the review it opened. It deletes nothing: it is a
    /// request the staff answer from the Reviews page.
    /// </summary>
    public const string DataDeletionAsked = "modbot.member.delete-asked";

    /// <summary>
    /// The bot posted a batch of moderation events to the log channel. Subject is the channel.
    /// Payload: how many, and the first and last fact id. Presence class -- it is plumbing.
    /// </summary>
    public const string DiscordLogPosted = "modbot.discord.posted";

    // ── Member reports (Discord commands design §3.4) ──────────────────────────────────────
    //
    // A member told the mods about someone with /report or Report to mods. The subject is the
    // reported person on Discord. **Neither fact names the reporter or carries a word they wrote**:
    // the audit log is read by more people than the Reports page, and a purge of the reporter
    // leaves these standing (they are facts about the person reported, who is erased by their own
    // purge). `modbot.discord.command` is not written for these commands either, because its
    // subject would be the reporter.

    /// <summary>
    /// A member report was made. Subject is the reported Discord account; no actor. Payload: the
    /// report's id, and the channel id when it was made from a message. Nothing else.
    /// </summary>
    public const string MemberReportOpened = "modbot.report.open";

    /// <summary>
    /// A moderator closed a member report. Subject is the reported Discord account; the actor is
    /// the Modbot account. Payload: the report's id and the outcome. The close note is not here.
    /// </summary>
    public const string MemberReportClosed = "modbot.report.close";

    // ── Modbot's own audit entries (spec 5.9.2) ────────────────────────────────────────────

    // Staff accounts (accounts and access design §6). Every one is the "Auth" row of spec
    // 5.9.2: operational log, moderation retention. The subject is the account; the actor is
    // whoever did it. These three were modbot.auth.* until 2026-09-13; nothing had written them,
    // so the rename was not a data migration.
    public const string Login = "modbot.user.login";

    /// <summary>Records the username attempted and the caller's address. Never the password.</summary>
    public const string LoginFailed = "modbot.user.login.failed";

    public const string PasswordChanged = "modbot.user.password.change";

    /// <summary>Payload carries the old and new names.</summary>
    public const string UsernameChanged = "modbot.user.username.change";

    /// <summary>
    /// Email set. Payload says which fields changed, not the values. Until 2026-10-01 the field
    /// could also be the typed-in Discord user id; proving one is <see cref="DiscordConnected"/>.
    /// </summary>
    public const string ContactChanged = "modbot.user.contact.change";

    /// <summary>The person proved which VRChat account is theirs (design §4.3).</summary>
    public const string VRChatLinked = "modbot.user.vrchat.link";

    /// <summary>
    /// The person proved which Discord account is theirs by signing in to Discord (design §4.6).
    /// Payload carries the id, the username Discord gave, and the id it replaced, if any.
    /// </summary>
    public const string DiscordConnected = "modbot.user.discord.link";

    /// <summary>
    /// The Discord account came off the account: the person removed it, or somebody else proved
    /// it was theirs and it had only been typed in here (payload <c>why</c>).
    /// </summary>
    public const string DiscordDisconnected = "modbot.user.discord.unlink";

    public const string UserCreated = "modbot.user.create";
    public const string UserInvited = "modbot.user.invite.create";
    public const string UserInviteUsed = "modbot.user.invite.use";
    public const string UserInviteRevoked = "modbot.user.invite.revoke";
    public const string UserDisabled = "modbot.user.disable";
    public const string UserEnabled = "modbot.user.enable";

    /// <summary>
    /// The account was deleted: emptied of everything identifying it and left under a
    /// <c>deleted_user_…</c> name. Payload carries the name it went by and the name it was left
    /// under, because the fact is the last place either one is written down.
    /// </summary>
    public const string UserDeleted = "modbot.user.delete";

    public const string UserRolesChanged = "modbot.user.roles.change";

    /// <summary>
    /// A new staff member's trial began, with a buddy. The subject is the account on trial. Payload:
    /// <c>buddy</c> (the buddy's username) and <c>buddyId</c>.
    /// </summary>
    public const string StaffTrialStarted = "modbot.user.trial.start";

    /// <summary>A trial's buddy was changed. The subject is the account on trial. Payload: <c>buddy</c> and <c>buddyId</c>.</summary>
    public const string StaffTrialBuddyChanged = "modbot.user.trial.buddy";

    /// <summary>A line on a trial's checklist was signed off or taken back. The subject is the account on trial. Payload: <c>item</c> and <c>action</c> (<c>signed-off</c> or <c>taken-back</c>).</summary>
    public const string StaffTrialSignedOff = "modbot.user.trial.signoff";

    /// <summary>A trial and its checklist were taken off an account. The subject is the account. Payload: <c>buddy</c>.</summary>
    public const string StaffTrialRemoved = "modbot.user.trial.remove";

    /// <summary>A trial was closed, so it no longer counts as running; the checklist stays. The subject is the account on trial. Payload: <c>buddy</c>.</summary>
    public const string StaffTrialClosed = "modbot.user.trial.close";
    public const string ResetLinkCreated = "modbot.user.password.reset.create";
    public const string ResetLinkUsed = "modbot.user.password.reset.use";
    public const string SignedOutEverywhere = "modbot.user.sign-out-everywhere";

    /// <summary>
    /// The person ticked the box asking Modbot Cloud for news about new features and updates while
    /// making their account (server info and account email design §5).
    /// </summary>
    /// <remarks>
    /// Recorded because "who agreed to be mailed, and when" is a question somebody will be asked.
    /// The payload carries no address: the account already holds it, and the audit log is read by
    /// more people than the account page is.
    /// </remarks>
    public const string UpdatesSubscribed = "modbot.user.updates.subscribe";

    public const string RoleCreated = "modbot.role.create";
    public const string RoleChanged = "modbot.role.change";
    public const string RoleDeleted = "modbot.role.delete";

    // Staff roles from Discord (design 2026-10-02 §7). A mapping saved, changed or removed; and the
    // pass stopping itself because it would take roles from too many accounts at once. The role
    // changes the pass makes are ordinary UserRolesChanged facts with no actor.
    public const string StaffRoleMapped = "modbot.role.discord.map";
    public const string StaffRoleUnmapped = "modbot.role.discord.unmap";
    public const string StaffRolesHeld = "modbot.role.discord.held";
    public const string StaffRolesApplied = "modbot.role.discord.apply";
    public const string StaffRolesNoMemberUpdates = "modbot.role.discord.no-member-updates";

    /// <summary>
    /// Somebody put a Discord role's or channel's permissions back from a server snapshot. The subject is
    /// the snapshot. Payload: <c>kind</c> (<c>role</c> or <c>channel</c>), <c>targetId</c>, <c>name</c>,
    /// <c>changes</c> (what was changed, one sentence each), <c>applied</c> and, when Discord stopped it
    /// part-way, <c>error</c>.
    /// </summary>
    public const string DiscordSnapshotRestored = "modbot.discord.snapshot.restore";

    public const string ApiKeyCreated = "modbot.apikey.create";
    public const string ApiKeyRevoked = "modbot.apikey.revoke";

    // MCP connections (MCP server design). The subject is the connection's id on the Modbot
    // platform; the actor is the person who signed in through the AI app, or who ended it. The
    // payload names the app, never a token.
    public const string McpConnected = "modbot.mcp.connect";
    public const string McpDisconnected = "modbot.mcp.disconnect";

    // Webhooks (API keys design §6.8). The subject is the webhook's id on the Modbot platform. The
    // payload names the webhook and its address, never the secret.
    public const string WebhookCreated = "modbot.webhook.create";
    public const string WebhookChanged = "modbot.webhook.change";
    public const string WebhookSecretChanged = "modbot.webhook.secret.change";
    public const string WebhookDeleted = "modbot.webhook.delete";

    /// <summary>Modbot turned a webhook off by itself: failing for a day, or its owner disabled. No actor.</summary>
    public const string WebhookDisabled = "modbot.webhook.disable";
    public const string SettingsChanged = "modbot.settings.change";

    // Outside access (the risk warning). No subject; the actor is the account that accepted or
    // took back. The payload names the warning's version and the features it covers or turned off.
    /// <summary>The owner accepted the warning, so features that open Modbot to the internet may be turned on.</summary>
    public const string OutsideAccessAccepted = "modbot.outside-access.accept";

    /// <summary>The owner took the acceptance back, and every feature it covered was turned off.</summary>
    public const string OutsideAccessWithdrawn = "modbot.outside-access.withdraw";

    // Ban limits. The subject is the person key (see BanLimitPeople), so the lock and the unlock of
    // one person sit together. Changes to the limits themselves are an ordinary SettingsChanged.
    /// <summary>
    /// Somebody passed the ban limit and Modbot refuses their bans. No actor. Payload: the person's
    /// name, how many they banned, in which window, and when it ends by itself.
    /// </summary>
    public const string BanLimitLocked = "modbot.ban-limit.lock";

    /// <summary>Somebody else with settings access lifted the lock. The actor is who did it.</summary>
    public const string BanLimitUnlocked = "modbot.ban-limit.unlock";

    /// <summary>
    /// Somebody banned in VRChat past the limit and Modbot took their VRChat roles that can ban, or
    /// tried to. No actor. Payload: the person's name, the roles taken, and what was refused or left alone.
    /// </summary>
    public const string BanLimitRolesRemoved = "modbot.ban-limit.roles";

    // ── Auto-invites (auto-invites design §9.1) ────────────────────────────────────────────
    //
    // The subject is the person invited, on the VRChat platform, so it lands in their history
    // beside everything else about them. No actor: Modbot did this on its own, as AutoMod's
    // actions and the calendar's opener do. VRChat's own audit log records the invite too, as
    // `vrchat.group.invite.create`, and cannot say why it was sent; this is the half that can
    // (§5.9.1). Moderation retention, which is what an unprefixed `modbot.group.` type falls to.

    /// <summary>
    /// Modbot invited somebody to the group on its own and VRChat accepted. Payload: the rules
    /// they passed, how long they had been in the instance, and the instance.
    /// </summary>
    public const string GroupAutoInvited = "modbot.group.auto-invite";

    /// <summary>
    /// The invite did not go out: VRChat refused it, or the gate declined to send. Payload
    /// carries what went wrong. Not a claim that anybody was invited.
    /// </summary>
    public const string GroupAutoInviteFailed = "modbot.group.auto-invite.failed";

    // ── The group's own page, changed from Modbot ──────────────────────────────────────────
    //
    // The subject is the managed group, on the VRChat platform; the actor is the Modbot account
    // that pressed Save, Post or Delete. VRChat's own audit log records the same change as
    // `vrchat.group.update` or `vrchat.group.post.*` under Modbot's VRChat account and cannot say
    // which person asked for it; these are the half that can (§5.9.1). Written only once VRChat
    // has accepted. Moderation retention, which is what an unprefixed `modbot.group.` type falls to.

    /// <summary>
    /// Somebody changed the group's profile. Payload: <c>changed</c>, each field with its
    /// <c>old</c> and <c>new</c> value.
    /// </summary>
    public const string GroupProfileChanged = "modbot.group.profile.change";

    /// <summary>
    /// Somebody posted in the group. Payload: the post's id, title, text, audience and whether
    /// members were notified.
    /// </summary>
    public const string GroupPostPosted = "modbot.group.post.create";

    /// <summary>Somebody changed a post. Payload: the post's id and what it says now.</summary>
    public const string GroupPostChanged = "modbot.group.post.change";

    /// <summary>
    /// Somebody deleted a post. Payload: the post's id and its title as the page showed it.
    /// </summary>
    public const string GroupPostRemoved = "modbot.group.post.delete";

    /// <summary>
    /// Somebody created a group role. Payload: the role's id, name, description and permissions.
    /// </summary>
    public const string GroupRoleMade = "modbot.group.role.create";

    /// <summary>
    /// Somebody changed a group role. Payload: the role's id and name, and <c>changed</c>, each
    /// field with its <c>old</c> and <c>new</c> value.
    /// </summary>
    public const string GroupRoleEdited = "modbot.group.role.change";

    /// <summary>Somebody deleted a group role. Payload: the role's id and its name.</summary>
    public const string GroupRoleRemoved = "modbot.group.role.delete";

    /// <summary>
    /// Somebody cancelled the group's invite to a person. The subject is that person, not the
    /// group, so it shows on their history. Payload: the group's id.
    /// </summary>
    public const string GroupInviteCancelled = "modbot.group.invite.cancel";

    /// <summary>
    /// Somebody invited a person to the group from Modbot (API conventions design §8), and VRChat
    /// accepted. The subject is that person, so it shows on their history. Payload: the group's id
    /// and their name, when the caller gave one. An invite Modbot sent on its own is
    /// <see cref="GroupAutoInvited"/> instead.
    /// </summary>
    public const string GroupInviteSent = "modbot.group.invite.create";

    /// <summary>
    /// Somebody gave a member one of the group's roles from Modbot, and VRChat accepted. The subject
    /// is the member. Payload: the group's id, and the role's id and name as Modbot last read it.
    /// </summary>
    public const string GroupRoleGiven = "modbot.group.role.give";

    /// <summary>Somebody took one of the group's roles away from a member. As <see cref="GroupRoleGiven"/>.</summary>
    public const string GroupRoleTaken = "modbot.group.role.take";

    /// <summary>
    /// Somebody removed an image from one of the group's galleries. Payload: the gallery's id and
    /// name, the image's id and who submitted it.
    /// </summary>
    public const string GroupGalleryImageRemoved = "modbot.group.gallery.image.delete";

    /// <summary>
    /// Somebody approved a picture a member posted in Discord, and Modbot added it to one of the
    /// group's galleries. Payload: the gallery's id and name, the new image's id, and who posted the
    /// picture in Discord (their id and name).
    /// </summary>
    public const string GroupGalleryImageAdded = "modbot.group.gallery.image.add";

    // ── Messages to everyone in a group instance ───────────────────────────────────────────
    //
    // The subject is the managed group, as on the group page's own writes. The actor is the Modbot
    // account that pressed Send, Schedule or Cancel; a scheduled one sent at its time has none and
    // carries who scheduled it in `scheduledBy`. Payload: the announcement's id, Modbot's instance
    // id, the location it went to, the title and message. VRChat's own audit log records an
    // accepted one as `vrchat.group.instance.announcement` under Modbot's account. Moderation
    // retention, as every unprefixed `modbot.group.` type.

    /// <summary>Somebody scheduled an announcement. Payload adds <c>sendAt</c> and <c>timeZone</c>.</summary>
    public const string GroupAnnouncementScheduled = "modbot.group.announcement.schedule";

    /// <summary>Somebody called off a scheduled announcement before it went.</summary>
    public const string GroupAnnouncementCancelled = "modbot.group.announcement.cancel";

    /// <summary>VRChat accepted an announcement.</summary>
    public const string GroupAnnouncementSent = "modbot.group.announcement.send";

    /// <summary>
    /// An announcement did not go out. Payload adds <c>state</c> (<c>refused</c> or <c>failed</c>),
    /// VRChat's <c>status</c> when it answered, its words or Modbot's in <c>error</c>, and the
    /// group permission it said was missing.
    /// </summary>
    public const string GroupAnnouncementFailed = "modbot.group.announcement.fail";

    /// <summary>
    /// A group instance ended and no moderator closed it by hand. Written by Modbot, never by VRChat:
    /// VRChat writes <see cref="GroupInstanceClosed"/> only for a close by hand, so an instance that
    /// emptied out and dropped off the group's list has no entry of its own. The subject is the
    /// instance's location, the same as VRChat's create and close entries, and the time is when Modbot
    /// saw the instance leave the list. Never worded "closed".
    /// </summary>
    /// <remarks>
    /// Written only after the audit log has been read past the instance's end (and the minutes a
    /// close entry may be dated after it, and the instance may come back), so a close by hand that
    /// VRChat reports late is never labelled this. A payload <c>catchUp</c> of true marks one for an
    /// instance that ended before Modbot began writing these: the Discord log does not post those.
    /// </remarks>
    public const string InstanceEndedOnItsOwn = "modbot.instance.end";

    // ── Modbot's own calendar (calendar design §8). The subject is the event's id. ──────────
    //
    // "Planned event" in the names, because the CalendarEvent* names above are VRChat's own
    // audit-log entries about its calendar -- a different record from a different source.
    public const string PlannedEventCreated = "modbot.calendar.event.create";
    public const string PlannedEventChanged = "modbot.calendar.event.change";
    public const string PlannedEventCancelled = "modbot.calendar.event.cancel";
    public const string PlannedEventDeleted = "modbot.calendar.event.delete";

    /// <summary>One date of a repeating event was cancelled on its own (calendar design §2.2).</summary>
    public const string PlannedDateCancelled = "modbot.calendar.date.cancel";

    /// <summary>One date of a repeating event was moved, or given its own title or description; carries before and after.</summary>
    public const string PlannedDateChanged = "modbot.calendar.date.change";

    /// <summary>An occurrence opened. Written by the scheduler; no actor.</summary>
    public const string PlannedEventOpened = "modbot.calendar.event.open";

    /// <summary>The last occurrence ended. Written by the scheduler; no actor.</summary>
    public const string PlannedEventFinished = "modbot.calendar.event.finish";

    public const string PlannedEventInstanceOpened = "modbot.calendar.instance.open";
    public const string PlannedEventInstanceFailed = "modbot.calendar.instance.fail";
    public const string PlannedEventPublishFailed = "modbot.calendar.publish.fail";

    /// <summary>
    /// A place now has the event: VRChat's calendar, the Discord event, the channel post or the
    /// cancel post. Written when the place's state turns to published, not on every edit after
    /// that, so the calendar page redraws when "Waiting" becomes "Published" (added 2026-10-01).
    /// </summary>
    public const string PlannedEventPublished = "modbot.calendar.publish.done";

    /// <summary>A place no longer has the event: taken off after a cancel, a delete or unticking.</summary>
    public const string PlannedEventTakenDown = "modbot.calendar.publish.remove";

    /// <summary>
    /// Somebody uploaded a picture to VRChat for an event's VRChat calendar entry (added 2026-10-01).
    /// Carries the <c>fileId</c> VRChat gave it, the event's id and title when the event was already
    /// saved, and the picture's size and type. The subject is the event's id; for an event not saved
    /// yet it is the file id, and the event's create fact names the same id as its
    /// <c>vrchatImageId</c>.
    /// </summary>
    public const string PlannedEventPictureUploaded = "modbot.calendar.picture.upload";
    // Invites to an event's instance (calendar auto-invite design §8). The subject is the person --
    // the VRChat id, else the Discord id -- so a purge erases them with everything else about that
    // person. No actor: Modbot sent them on its own. Payload: the event's id and title, how
    // (`via`: vrchat or discord), why they were on the list (`role`), and on a failure the words
    // VRChat or Discord gave. Never a name.

    /// <summary>A VRChat invite or a Discord direct message for an event went out.</summary>
    public const string PlannedEventInviteSent = "modbot.calendar.invite.send";

    /// <summary>Neither a VRChat invite nor a direct message got through.</summary>
    public const string PlannedEventInviteFailed = "modbot.calendar.invite.fail";

    // Asking for event invites, or stopping them (calendar auto-invite design §2.1). A member does it
    // with /me: the subject is their Discord account and the source Discord. A staff account does it
    // on its account page: the subject and the actor are that account. Payload: how it was changed
    // (`via`: me or account). A member's carries no name; a staff account's carries its username,
    // as every account fact does.

    /// <summary>Somebody asked for event invites.</summary>
    public const string EventInvitesWanted = "modbot.calendar.invites.on";

    /// <summary>Somebody stopped event invites.</summary>
    public const string EventInvitesStopped = "modbot.calendar.invites.off";

    public const string CalendarFeedRegenerated = "modbot.calendar.feed.regenerate";

    /// <summary>
    /// An event date's alert is done: every member signed up for it has been sent it, skipped or
    /// failed (event alerts design §8). The subject is the event's id. Payload: the title, the date,
    /// and how many went by direct message, by ping, how many direct messages were closed, how many
    /// failed and how many were skipped. Names no member, so a purge has nothing to find in it.
    /// </summary>
    public const string EventAlertSent = "modbot.calendar.alert.send";

    /// <summary>
    /// A world was picked from a world list for an event (world lists design §7): for a date
    /// (<c>kind</c> <c>date</c>), or as the next game during it (<c>game</c>). No actor when Modbot
    /// picked a date by itself.
    /// </summary>
    public const string CalendarWorldPicked = "modbot.calendar.world.pick";

    // ── World lists (world lists design §7). The subject is the list's id. ──────────────────
    //
    // A list of worlds and the players each is for: nothing about a member, so a purge has nothing
    // to find in these.

    public const string WorldListCreated = "modbot.world-list.create";
    public const string WorldListChanged = "modbot.world-list.change";
    public const string WorldListDeleted = "modbot.world-list.delete";

    // ── Calendar categories (the ones admins make in Modbot). The subject is the category's id. ──
    //
    // A name and who made it: nothing about a member, so a purge has nothing to find in these.

    public const string CalendarCategoryCreated = "modbot.calendar-category.create";
    public const string CalendarCategoryChanged = "modbot.calendar-category.change";
    public const string CalendarCategoryDeleted = "modbot.calendar-category.delete";

    // ── Calendar templates (calendar templates plan). The subject is the template's id. ────────

    public const string CalendarTemplateCreated = "modbot.calendar-template.create";
    public const string CalendarTemplateChanged = "modbot.calendar-template.change";
    public const string CalendarTemplateDeleted = "modbot.calendar-template.delete";

    // ── Giveaways (giveaways design §8) ────────────────────────────────────────────────────
    //
    // The subject is the giveaway's id on the Modbot platform, except for entering and
    // withdrawing, whose subject is the person on Discord -- so a purge finds them and erases
    // them with everything else about that person (giveaways design §6.3).
    //
    // Moderation retention, not presence: a draw is a decision about who got something, and "who
    // entered" is what makes a disputed result answerable months later.

    public const string GiveawayCreated = "modbot.giveaway.create";
    public const string GiveawayChanged = "modbot.giveaway.change";

    /// <summary>Entries opened. Written by the organiser or by the scheduler when the time came.</summary>
    public const string GiveawayOpened = "modbot.giveaway.open";

    /// <summary>Entries closed.</summary>
    public const string GiveawayClosed = "modbot.giveaway.close";

    /// <summary>Somebody reacted to enter. The subject is the person on Discord.</summary>
    public const string GiveawayEntered = "modbot.giveaway.enter";

    /// <summary>Somebody took their reaction off. The subject is the person on Discord.</summary>
    public const string GiveawayWithdrawn = "modbot.giveaway.withdraw";

    /// <summary>A draw was made. Carries its number, seed, promise, entrant count and winners.</summary>
    public const string GiveawayDrawn = "modbot.giveaway.draw";

    public const string GiveawayCancelled = "modbot.giveaway.cancel";
    public const string GiveawayDeleted = "modbot.giveaway.delete";

    /// <summary>The winners were named in the Discord channel.</summary>
    public const string GiveawayWinnerAnnounced = "modbot.giveaway.winner.announce";

    /// <summary>The Discord post could not be written.</summary>
    public const string GiveawayPublishFailed = "modbot.giveaway.publish.fail";

    // ── Saved lists (lists design §7) ──────────────────────────────────────────────────────
    //
    // The subject is the list's id on the Modbot platform. Moderation retention, kept forever by
    // default: "who took a copy of this list of people, and when" is the question an export leaves
    // behind, and it has to be answerable long after the file has gone wherever it went.

    public const string ListCreated = "modbot.list.create";
    public const string ListChanged = "modbot.list.change";
    public const string ListDeleted = "modbot.list.delete";

    /// <summary>
    /// Somebody downloaded the people in a list. Carries the list's name, the file's format, how
    /// many people were in it and which columns -- never the people themselves.
    /// </summary>
    public const string ListExported = "modbot.list.export";

    // ── Partners (partner tracker). The subject is the partner's id on the Modbot platform. ──
    //
    // Staff-typed names of other groups, their contacts and notes: nothing keyed to a Modbot-known
    // member, so a purge has nothing to find in these.

    public const string PartnerCreated = "modbot.partner.create";
    public const string PartnerChanged = "modbot.partner.change";
    public const string PartnerDeleted = "modbot.partner.delete";

    // ── Feedback (feedback design §8). The subject is the feedback's id on the Modbot platform. ──
    //
    // What staff told the admins. The facts carry the kind and the status, never the title or the
    // details: those live in the feedback table, where the admins read them.

    public const string FeedbackSent = "modbot.feedback.send";
    public const string FeedbackStatusChanged = "modbot.feedback.status";

    // ── Terms and rules (batch 3, /term and /rule). The subject is the term's or the rule's id. ──
    //
    // The words staff typed for the Terms and rules page: nothing keyed to a member, so a purge has
    // nothing to find in these. The data names the title and what was done (added, changed, deleted,
    // or for a rule also moved), never the meaning or the text.

    public const string TermChanged = "modbot.term.change";
    public const string RuleChanged = "modbot.rule.change";

    // ── Posts (posts design §5) ────────────────────────────────────────────────────────────
    //
    // The subject is the post's id on the Modbot platform. A person who wrote, changed, cancelled,
    // edited or deleted a post is the actor; a send has none, because Modbot sent it at its time,
    // and carries who scheduled it in `scheduledBy`. Nothing about a member is in any of them: a
    // post is the group's own words. Moderation retention, kept: it is the record of what went out
    // in public in the group's name.

    /// <summary>A post was written. Payload: title, text, destinations and their options, <c>sendAt</c>, status, event.</summary>
    public const string PostCreated = "modbot.post.create";

    /// <summary>A post was changed before it went. Payload: <c>changed</c>, each field with its <c>old</c> and <c>new</c> value.</summary>
    public const string PostChanged = "modbot.post.change";

    /// <summary>A post was cancelled before it went, or a draft deleted (<c>deleted</c>: true).</summary>
    public const string PostCancelled = "modbot.post.cancel";

    /// <summary>A post went out on a site. No actor. Payload: network, link, external id, the text sent, <c>scheduledBy</c>.</summary>
    public const string PostSent = "modbot.post.send";

    /// <summary>A post did not go out on a site. No actor. Payload: network and the site's words.</summary>
    public const string PostFailed = "modbot.post.fail";

    /// <summary>A post was edited on a site after it went. Payload: network, the text before and after.</summary>
    public const string PostEdited = "modbot.post.edit";

    /// <summary>A post was deleted on a site after it went. Payload: network and who asked.</summary>
    public const string PostRemoved = "modbot.post.remove";

    /// <summary>
    /// Modbot pinned a post on the group's Bluesky profile (Pin the next event). No actor. The subject is
    /// the post. Payload: title, network, link, external id.
    /// </summary>
    public const string PostPinned = "modbot.post.pin";

    /// <summary>
    /// Modbot took its pinned post off the group's Bluesky profile because the date ended and no later
    /// one has a post. A later date's post taking the pin over writes only <c>PostPinned</c>. No actor.
    /// Payload: title, network, link, external id, reason.
    /// </summary>
    public const string PostUnpinned = "modbot.post.unpin";

    /// <summary>
    /// A post's picture was uploaded to VRChat, on the account Modbot signs in as, for a VRChat group
    /// post (posts design §3.6). The subject is the picture Modbot keeps, not a post: one may not be
    /// saved yet. Payload: the VRChat file id, the size and the type.
    /// </summary>
    public const string PostPictureUploaded = "modbot.post.picture.upload";

    // ── Bluesky replies, mentions and quotes (posts design §4.2f) ─────────────────────────
    //
    // Somebody else's public post on Bluesky that answers, names or quotes the group's account. No
    // actor: the author is not a Modbot account and is not a VRChat or Discord person. The subject is
    // the author's post, by its address on Bluesky. Moderation retention, which is what an unprefixed
    // `modbot.` type falls to: it is what the public said to the group, and a moderator reads it
    // with the rest of the log. Payload of all three: `handle`, `displayName`, `text`, `link` (the
    // post on bsky.app), `did`.

    /// <summary>A reply to a post of the group's account. Payload adds <c>postId</c> and <c>title</c> when the post answered is one Modbot sent.</summary>
    public const string BlueskyReply = "modbot.bluesky.reply";

    /// <summary>A post that mentions the group's account.</summary>
    public const string BlueskyMention = "modbot.bluesky.mention";

    /// <summary>A post that quotes a post of the group's account.</summary>
    public const string BlueskyQuote = "modbot.bluesky.quote";

    // ── Twitch (Twitch design) ─────────────────────────────────────────────────────────────
    //
    // The subject is the Twitch stream's id on the Modbot platform. The poll writes the first three,
    // with no actor; a person who links a stream to an event writes the last. Nothing about a viewer
    // is in any of them: the count is Twitch's public one. Operational retention. The Live and Now
    // pages redraw on these (`modbot.twitch.`), for whoever may see live instances.

    /// <summary>The poll found the channel live. Payload: title, category, <c>startedAt</c>, viewers, <c>eventId</c>.</summary>
    public const string TwitchOnline = "modbot.twitch.online";

    /// <summary>The channel is still live and its title, category or viewer count moved. Payload: title, category, viewers.</summary>
    public const string TwitchUpdated = "modbot.twitch.update";

    /// <summary>The poll found the channel no longer live. Payload: title, <c>startedAt</c>, <c>peakViewers</c>.</summary>
    public const string TwitchOffline = "modbot.twitch.offline";

    /// <summary>A person linked a stream to a calendar event, or cleared the link. Payload: <c>eventId</c> before and after.</summary>
    public const string TwitchLinked = "modbot.twitch.link";

    // ── Discord roles from saved lists (roles from lists design §7) ────────────────────────
    //
    // Modbot gave or took a Discord role because somebody joined or left a list paired with it.
    // The subject is the Discord account; there is no actor, because nobody pressed anything at
    // that moment. The payload names the list and the role by id and name, and the linked VRChat
    // account when there is one -- never a display name. Moderation retention: a role change is
    // membership history.

    /// <summary>Given a Discord role because they are in the list paired with it.</summary>
    public const string ListRoleGiven = "modbot.list.role.give";

    /// <summary>A Discord role this pairing gave was taken away, because they are no longer in the list.</summary>
    public const string ListRoleTaken = "modbot.list.role.take";

    // ── Supporter roles ────────────────────────────────────────────────────────────────────
    //
    // Modbot gave or took a Discord role or a VRChat group role because of a supporter's tier. The
    // subject is the supporter's Discord account (the VRChat account's id, on the VRChat platform,
    // for a role taken from an account whose Discord link came off); there is no actor, because
    // nobody pressed anything at that moment. The payload names the platform, the role by id and,
    // for a Discord role, its stored name, the tier, and the VRChat account for a VRChat role --
    // never a display name. Written only after the call succeeded. Moderation retention: a role
    // change is membership history.

    /// <summary>Given the Discord or VRChat group role of their supporter tier.</summary>
    public const string SupporterRoleGiven = "modbot.supporter.role.give";

    /// <summary>The Discord or VRChat group role Modbot gave a supporter was taken away, because the payment did not come or the tier changed.</summary>
    public const string SupporterRoleTaken = "modbot.supporter.role.take";

    // ── Automatic roles ────────────────────────────────────────────────────────────────────
    //
    // Modbot gave or took a VRChat or Discord role because an automatic role rule said so. The
    // subject is the Modbot account of the moderator; there is no actor, because nobody pressed
    // anything at that moment. The payload names the rule, the role, which platform it is on and,
    // for a take, the plain reason ("Clips turned off", "Daily ban cap reached"). Moderation
    // retention: a role change is membership history.

    /// <summary>Given a role because every condition of an automatic role rule holds.</summary>
    public const string AutomaticRoleGiven = "modbot.automatic.role.give";

    /// <summary>A role was taken away because a condition of the automatic role rule stopped holding.</summary>
    public const string AutomaticRoleTaken = "modbot.automatic.role.take";

    // ── Discord role menus ─────────────────────────────────────────────────────────────────
    //
    // Modbot gave or took a Discord role because the member pressed it on a role menu. The subject
    // is the Discord account that pressed; there is no other actor. The payload names the menu and
    // the role by id and name. Moderation retention: a role change is membership history.

    /// <summary>Given a Discord role because they picked it on a role menu.</summary>
    public const string RoleMenuRoleGiven = "modbot.rolemenu.role.give";

    /// <summary>A Discord role was taken away because they picked it again, or picked another on a pick-one menu.</summary>
    public const string RoleMenuRoleTaken = "modbot.rolemenu.role.take";

    /// <summary>
    /// A pairing stopped because a pass would take its role from too many people at once, and waits
    /// for somebody to press Apply. Subject is the pairing's id on the Modbot platform. Payload: the
    /// list and role names and how many it would take. Said once when it stops.
    /// </summary>
    public const string ListRoleStopped = "modbot.list.role.stop";

    // ── Reviews of a moderator's pattern (spec 5.8.5, accountability signals design) ───────
    //
    // The subject is the moderator being reviewed, on the VRChat platform, because the review is
    // about their VRChat actions and shows in their history. Moderation retention: "this was
    // reviewed and found fine" is itself history (spec 5.8.5).

    /// <summary>
    /// Detection found a pattern worth a human look and opened a review. No actor: Modbot
    /// opened it. The payload carries the signal, the summary sentence and the evidence.
    /// </summary>
    public const string ReviewOpened = "modbot.review.opened";

    /// <summary>A person closed a review, with a note. The actor is the Modbot account.</summary>
    public const string ReviewClosed = "modbot.review.closed";

    // ── Case files (spec 5.8.3, ban case files design) ─────────────────────────────────────
    //
    // The subject is the person who was banned, on the VRChat platform, so the case file shows in
    // their history next to the ban itself. The actor is always the Modbot account that did it
    // (spec 5.9.1: attribution lives here and nowhere else). Every one carries the case file id
    // and enough of the content that the edit history can be read back from the log alone.

    /// <summary>A moderator wrote up a ban. Payload: reasons, the written reason, and when the snapshot was taken.</summary>
    public const string ReportCreated = "modbot.report.created";

    /// <summary>The reasons or the written reason changed. Payload: before and after.</summary>
    public const string ReportUpdated = "modbot.report.updated";

    /// <summary>The case file was marked withdrawn, with a note. The row stays.</summary>
    public const string ReportWithdrawn = "modbot.report.withdrawn";

    /// <summary>
    /// The profile snapshot was taken again after a fresher profile arrived. Payload carries the
    /// snapshot it replaced in full, so the first capture is never lost.
    /// </summary>
    public const string ReportSnapshotRecaptured = "modbot.report.snapshot.recaptured";

    /// <summary>The ban reason list changed: a reason added, reworded, switched off or reordered.</summary>
    public const string BanReasonsChanged = "modbot.ban-reasons.change";

    // ── Moderation done from Modbot (M4 §2, §4.1) ──────────────────────────────────────────
    //
    // These are the record that a moderator pressed a button here, and are deliberately separate
    // from the `vrchat.group.member.*` facts the audit-log sync writes. VRChat attributes
    // everything Modbot does to Modbot's own account, so its audit log says "Modbot banned X" and
    // cannot say who decided to; that is what these carry (§5.9.1). Both facts end up in the
    // person's history, and they are two different statements: one that Modbot asked, one that
    // VRChat did it.
    //
    // The subject is the person acted on, on the VRChat platform. The actor is the Modbot account
    // of the moderator who pressed the button. Payload: the action, the reasons picked from the
    // group's list, the note, and the key that made the confirmation single-use.
    //
    // Only written once VRChat has accepted (M4 §4.1). A refusal is `ActionFailed` instead, which
    // is not a claim that anything happened.

    /// <summary>A moderator kicked somebody out of the group from Modbot, and VRChat accepted.</summary>
    public const string ActionKick = "modbot.action.kick";

    /// <summary>A moderator banned somebody from the group from Modbot, and VRChat accepted.</summary>
    public const string ActionBan = "modbot.action.ban";

    /// <summary>A moderator lifted a ban from Modbot, and VRChat accepted.</summary>
    public const string ActionUnban = "modbot.action.unban";

    /// <summary>
    /// A moderator asked for an action and it did not happen: VRChat refused it, a bucket was cold
    /// stopped, or the request never left. Payload carries what VRChat said.
    /// </summary>
    /// <remarks>
    /// Its own type rather than a flag on the others, so that no query for "who was banned" can
    /// ever count an attempt that failed. A moderation tool that silently fails to ban somebody is
    /// worse than one that cannot ban at all (M4 §1), and the log has to be able to show that.
    /// </remarks>
    public const string ActionFailed = "modbot.action.failed";

    /// <summary>
    /// Somebody banned a person from the Discord server through Modbot, and Discord accepted (API
    /// conventions design §8). The subject is the Discord account. Payload: the reason, the server
    /// and how many days of messages Discord was asked to delete. Discord's own
    /// <see cref="DiscordMemberBanned"/> arrives beside it, naming only the bot.
    /// </summary>
    public const string ActionDiscordBan = "modbot.action.discord.ban";

    /// <summary>Somebody lifted a Discord ban through Modbot. As <see cref="ActionDiscordBan"/>.</summary>
    public const string ActionDiscordUnban = "modbot.action.discord.unban";

    /// <summary>Somebody removed a person from the Discord server through Modbot. As <see cref="ActionDiscordBan"/>.</summary>
    public const string ActionDiscordKick = "modbot.action.discord.kick";

    /// <summary>
    /// Somebody timed a member of the Discord server out through Modbot. Payload: the reason, the
    /// minutes and <c>until</c>.
    /// </summary>
    public const string ActionDiscordTimeOut = "modbot.action.discord.timeout";

    /// <summary>A moderator let somebody into the group from Modbot, and VRChat accepted.</summary>
    /// <remarks>
    /// Separate from <see cref="JoinRequestCreated"/> and the rest of the <c>vrchat.group.request.*</c>
    /// family for the reason the three above are separate from the member facts: VRChat's own log
    /// says Modbot's account answered the request and cannot say which moderator decided to.
    /// </remarks>
    public const string ActionJoinRequestApproved = "modbot.action.request.approve";

    /// <summary>A moderator turned a join request down from Modbot, and VRChat accepted.</summary>
    public const string ActionJoinRequestRejected = "modbot.action.request.reject";

    // ── Evidence (evidence design §6, §14.1) ───────────────────────────────────────────────
    //
    // Every one of these is about a case file, not about the person the case file is about: the
    // subject is the case file's id, on the Modbot platform. That is deliberate. A purge erases the
    // facts whose subject is the person and keeps the case file and its evidence (§15), so a fact
    // about the person would vanish while the file it names stayed, and "who opened this video"
    // would be the first thing a purge took. The payload names the case file, the file (its hash and
    // the name it was attached under) and, for the person's id, `userId`.

    /// <summary>Evidence was put on a case file.</summary>
    public const string EvidenceAttached = "modbot.evidence.attach";

    /// <summary>
    /// Evidence was taken off a case file. The bytes were not touched, and it can be put back by
    /// attaching the same file again.
    /// </summary>
    public const string EvidenceDetached = "modbot.evidence.detach";

    /// <summary>
    /// Somebody looked at a piece of evidence on a case file's page.
    /// </summary>
    /// <remarks>
    /// Evidence may be video of the person a ban was applied to, so who looked at it is part of the
    /// accountability record rather than incidental. A page shows a file every time it is opened
    /// and a video asks for its bytes in pieces, so this is written at most once per person per
    /// file every ten minutes: a record of who looked, not of how many times the page reloaded.
    /// Downloading is <see cref="EvidenceDownloaded"/>, written every time. Kept forever: the point
    /// of recording a look is that it is still answerable long afterwards.
    /// </remarks>
    public const string EvidenceViewed = "modbot.evidence.view";

    /// <summary>
    /// Somebody downloaded a piece of evidence. Written for every download.
    /// </summary>
    /// <remarks>
    /// A download is a copy that leaves Modbot, so unlike a look it is never thinned out. Where the
    /// store hands the browser a link, this records that a link was handed out: the fetch itself
    /// never reaches Modbot.
    /// </remarks>
    public const string EvidenceDownloaded = "modbot.evidence.download";

    /// <summary>
    /// The bytes were destroyed; the record that they existed was not.
    /// </summary>
    /// <remarks>
    /// "This case had a video and an administrator destroyed it on this date" has to stay
    /// answerable forever — a case file that looks like it never had evidence is indistinguishable
    /// from one nobody documented.
    /// </remarks>
    public const string EvidenceDestroyed = "modbot.evidence.destroy";

    // ── AutoMod (AutoMod design §7; AI moderation design §7) ───────────────────────────────
    //
    // A flag and a dismissal are about the person who wrote the text, on the platform they wrote
    // it on. The action facts have no actor, because nobody pressed a button at that moment; the
    // operator who set the rule to act is named in the data (M8 §2). A rule change is about the
    // Modbot account that made it. All are kept: "who switched this rule to delete messages" is
    // history.
    //
    // The strings keep the "ai-moderation" prefix AutoMod had when it was part of AI: every stored
    // fact, every Discord route and every live-page filter already matches on it, and renaming a
    // stored type across the partitioned event table buys nothing a reader needs.

    public const string AutoModFlag = "modbot.ai-moderation.flag";

    public const string AutoModFlagDismissed = "modbot.ai-moderation.flag.dismiss";

    /// <summary>A moderator closed the flag's review as right (AI moderation design §19).</summary>
    public const string AutoModFlagConfirmed = "modbot.ai-moderation.flag.confirm";

    public const string AutoModMessageDeleted = "modbot.ai-moderation.message-delete";

    public const string AutoModTimeout = "modbot.ai-moderation.timeout";

    /// <summary>A rule banned the person from the managed VRChat group (AutoMod design §5).</summary>
    public const string AutoModGroupBan = "modbot.ai-moderation.group-ban";

    /// <summary>A rule removed the person from the managed VRChat group (AutoMod design §5).</summary>
    public const string AutoModGroupRemove = "modbot.ai-moderation.group-remove";

    public const string AutoModRuleChanged = "modbot.ai-moderation.rule.change";

    /// <summary>
    /// A rule paused itself because it acted far more in an hour than it usually does
    /// (AI moderation design §13.2). No actor: Modbot did it, and an operator has to resume it.
    /// </summary>
    public const string AutoModRulePaused = "modbot.ai-moderation.rule.pause";

    /// <summary>
    /// An operator confirmed what member text is sent to the AI provider (M8 §4.5). Written once,
    /// the first time AI is switched on, and kept: it is the record of who made that decision.
    /// </summary>
    public const string AiAcknowledged = "modbot.ai.acknowledge";

    // ── Modbot operational events ──────────────────────────────────────────────────────────
    public const string SyncFailed = "modbot.sync.failed";
    public const string RateLimitColdStop = "modbot.ratelimit.coldstop";
    public const string WafBlocked = "modbot.waf.blocked";
    public const string MigrationApplied = "modbot.migration.applied";
    public const string RetentionPruned = "modbot.retention.pruned";
    public const string PartitionCreated = "modbot.partition.created";

    /// <summary>
    /// An AI spend limit was reached (AI chat design §10.7). Recorded once per limit per UTC day or
    /// month, the first time a call is stopped by it. Subject is the limit. Payload: which limit, the
    /// period, the amount and what had been spent.
    /// </summary>
    public const string AiLimitReached = "modbot.ai.limit.reached";

    /// <summary>
    /// Something Modbot watches ran far outside this deployment's own normal (AI insights design
    /// §8). Subject is the watcher. Payload: the figure, the window, what normal looks like, and
    /// where in Modbot to look. Never a person: an alert is counts, not a report about anyone.
    /// </summary>
    public const string InsightAlert = "modbot.insight.alert";

    /// <summary>
    /// A moderator pressed Open second instance on an alert and VRChat made the instance. Subject is
    /// the alert; the actor is the moderator. Payload: the world and the new location, and the instance
    /// that was full. World and instance are set to the new instance.
    /// </summary>
    public const string SecondInstanceOpened = "modbot.instance.second.open";

    /// <summary>
    /// Somebody asked about a person on the Chat page and the tools read that person's record (AI
    /// chat design §13). Subject is the person who was looked at; the actor is the moderator who
    /// asked. One per question, however many tools ran; the question itself is never stored here.
    /// Payload: everyone the same question looked at, and which tools read them.
    /// </summary>
    public const string ChatLookup = "modbot.chat.lookup";

    /// <summary>
    /// Every fact about one subject was erased on request (spec 5.5). It deliberately names no
    /// user.
    /// </summary>
    public const string UserPurged = "modbot.user.purged";

    /// <summary>
    /// A written note about a person (import design §3.3, notes design §3). Subject is the person;
    /// the actor is whoever wrote it. Payload: the note's text under <c>text</c>, and the same text
    /// as <c>description</c> so every reader of a timeline already knows where to find it.
    /// </summary>
    /// <remarks>
    /// The importer wrote these before Modbot could, and it still does. A note written here and a
    /// note carried in from another system are the same fact, which is what lets one list show both
    /// without knowing which is which.
    /// </remarks>
    public const string NoteAdded = "modbot.note.add";

    /// <summary>
    /// A note was taken back: it stops being shown as one of this person's notes, and both facts
    /// stay in the log (notes design §3.2).
    /// </summary>
    /// <remarks>
    /// Not a deletion, and not an edit. The fact log is append-only (M4 §10), so the way to undo
    /// something here is the way a ban is undone — another fact that says so. Subject is the person
    /// the note was about, so the take-back sits beside the note in their timeline; the actor is
    /// whoever took it back. Payload: <c>noteFactId</c>, and the note's text again, so the log
    /// still answers "what did it say" from one entry.
    /// </remarks>
    public const string NoteTakenBack = "modbot.note.take-back";

    /// <summary>
    /// A moderator started watching a person (watching a person design §3). Subject is the
    /// watched account; the actor is whoever started it. Payload: <c>watchId</c>, <c>reason</c>
    /// (also as <c>description</c>), and <c>endsAt</c> and <c>followUpAt</c> when they were set.
    /// </summary>
    public const string WatchStarted = "modbot.watch.add";

    /// <summary>
    /// A watch ended: somebody stopped it, or the day it was set to end passed. Subject is the
    /// watched account. The actor is whoever stopped it, and there is none when it ran out on its
    /// own, which <c>ended</c> = <c>"expired"</c> also says. Payload: <c>watchId</c> and the
    /// watch's <c>reason</c> again, so one entry still answers what the watch was for.
    /// </summary>
    public const string WatchEnded = "modbot.watch.end";

    /// <summary>
    /// Somebody followed up on a watched person whose check-back day had come, which clears it.
    /// Subject is the watched account; the actor is whoever did. Payload: <c>watchId</c>,
    /// <c>reason</c>, and <c>followUpAt</c>, the day that was due.
    /// </summary>
    public const string WatchFollowedUp = "modbot.watch.followed-up";

    /// <summary>
    /// Staff logged an appeal against a ban. Subject is the VRChat account that appealed; the actor
    /// is whoever logged it. Payload: <c>appealId</c>, <c>receivedOn</c> (a date), <c>caseFileId</c>
    /// when one was linked, and <c>description</c>, the note or "Appeal received".
    /// </summary>
    public const string AppealLogged = "modbot.appeal.add";

    /// <summary>
    /// An appeal was upheld or turned down. Subject is the account that appealed; the actor is
    /// whoever decided. Payload: <c>appealId</c>, <c>outcome</c> (<c>upheld</c> or
    /// <c>turned-down</c>), and <c>description</c>. Upholding does not unban anybody: a ban is lifted
    /// by its own <c>modbot.action.unban</c>.
    /// </summary>
    public const string AppealDecided = "modbot.appeal.decide";

    /// <summary>
    /// An import of old data finished (import design §4.4). Subject is the import id; the actor
    /// is the account that uploaded the file. Payload: the source label, the file name, the
    /// status and the four counts. One per import, never one per record.
    /// </summary>
    public const string ImportDone = "modbot.import.done";

    /// <summary>
    /// Something happened that Modbot does not yet have a name for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The reason this whole type is strings. An upstream event with no mapping is recorded under
    /// this type with the source's own wording preserved in <c>ModbotEvent.TypeRaw</c>, instead of
    /// being dropped. Modbot's understanding of it can be added later; the event itself cannot be
    /// fetched again, because VRChat's audit log ages out.
    /// </para>
    /// <para>
    /// Moderation retention, like every unprefixed default — an event nobody has classified is
    /// exactly the one not to delete on a guess.
    /// </para>
    /// </remarks>
    public const string Unrecognised = "modbot.unrecognised";

    /// <summary>
    /// Every type declared here, read from the constants so it cannot drift from them.
    /// </summary>
    /// <remarks>
    /// Deliberately <em>not</em> the set of types that can exist in the log — an unrecognised
    /// upstream event is stored under <see cref="Unrecognised"/> and is as real as any of these.
    /// This is the list Modbot has names and labels for.
    /// </remarks>
    public static IReadOnlyList<string> All { get; } = typeof(FactType)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(f => f is { IsLiteral: true, IsInitOnly: false } && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToArray();

    /// <summary>
    /// Whether a value is a well-formed fact type: lowercase, dot-separated, no empty segments.
    /// </summary>
    /// <remarks>
    /// Deliberately does <strong>not</strong> check the value against a list. An unknown type is
    /// legitimate and storable; a malformed one is a bug in whatever produced it, and catching it
    /// at the write boundary keeps <c>"Banned"</c>, <c>"vrchat..ban"</c> and <c>"VRChat.Ban"</c>
    /// out of a log that is meant to be queryable by prefix for years.
    /// </remarks>
    public static bool IsWellFormed(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128) return false;

        var segments = value.Split('.');
        if (segments.Length < 2) return false;

        foreach (var segment in segments)
        {
            if (segment.Length == 0) return false;

            foreach (var c in segment)
            {
                if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_'))
                    return false;
            }
        }

        return true;
    }
}
