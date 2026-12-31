namespace Modbot.Core.Data.Entities;

/// <summary>
/// What a <see cref="ModbotUser"/> is allowed to do, as a bitfield.
/// </summary>
/// <remarks>
/// <para>
/// Foundation spec section 7.3. A bitfield rather than a roles table because the deployment is
/// single-tenant and single-group (§2.4): there is no tenancy to scope a role to, and a staff list
/// of a dozen people does not need a join.
/// </para>
/// <para>
/// <strong>These values are persisted. Never renumber one.</strong> Changing a flag's bit silently
/// re-grants or revokes that permission on every existing account, and nothing errors.
/// <c>ModbotPermissionsTests</c> pins the assignments.
/// </para>
/// <para>
/// Flags for milestones not yet built are allocated here deliberately, for the same reason: a bit
/// claimed later would have to avoid every bit already written into the database, and that is
/// easier to get right once, now, than under pressure later.
/// </para>
/// </remarks>
[Flags]
public enum ModbotPermissions : long
{
    None = 0,

    // --- Reading ---
    ViewMembers = 1L << 0,
    ViewProfile = 1L << 1,
    ViewAnalytics = 1L << 2,

    /// <summary>Moderation history: bans, kicks, role changes (spec 5.9.4).</summary>
    ViewAuditLog = 1L << 3,

    /// <summary>
    /// Modbot's own operational record: sync failures, settings changes, API keys. Separate from
    /// <see cref="ViewAuditLog"/> because a moderator who should see bans does not automatically
    /// need to see that the owner reconfigured SMTP (spec 5.9.4).
    /// </summary>
    ViewOperationalLog = 1L << 4,

    // --- Administration ---
    ManageSettings = 1L << 5,
    ManageUsers = 1L << 6,
    ManageApiKeys = 1L << 7,

    // --- Moderation actions (M4, spec 8.3). Reserved now so the bits stay stable. ---
    Kick = 1L << 8,
    Ban = 1L << 9,
    Unban = 1L << 10,
    /// <summary>
    /// Retired. It never did anything and is no longer on the role screens. The bit stays so
    /// stored values keep their meaning; it is never given a new use. Roles that still hold it
    /// are unaffected, and nothing reads it.
    /// </summary>
    Warn = 1L << 11,
    BulkAction = 1L << 12,

    /// <summary>
    /// Deliberately separate from the action flags: the people being reviewed should not be the
    /// people closing the reviews (M4 spec 8.3).
    /// </summary>
    ReviewTickets = 1L << 13,

    EditClassifications = 1L << 14,

    // --- Evidence (evidence design §14) ---

    /// <summary>
    /// Open the evidence attached to a case file — the screenshots and video themselves.
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="ViewAuditLog"/>, and more restrictive on purpose. The audit log
    /// says a ban happened and who did it; the evidence may be video of the person it happened
    /// to. A moderator who should see that a decision was made does not automatically need to
    /// watch the recording of it, and every access is itself recorded.
    /// </remarks>
    ViewEvidence = 1L << 15,

    /// <summary>Attach evidence to a case file.</summary>
    /// <remarks>
    /// Held by whoever files ban reports. Uploading is the act that puts somebody else's image on
    /// this deployment's disk, so it is granted rather than implied.
    /// </remarks>
    UploadEvidence = 1L << 16,

    /// <summary>
    /// Destroy the bytes of a piece of evidence, keeping the record that it existed.
    /// </summary>
    /// <remarks>
    /// The narrowest of the three and the only irreversible one. The store has no versioning and
    /// no undelete — a destroy is final — and the reason it exists at all is a lawful erasure
    /// request rather than routine tidying. What survives is "this case had a video and an
    /// administrator destroyed it on this date", because a case file that looks like it never had
    /// evidence is indistinguishable from one nobody ever documented.
    /// </remarks>
    DestroyEvidence = 1L << 17,

    // --- VRChat user records (user profile sync design §4) ---

    /// <summary>
    /// Set or clear the "18+ verified" flag on a VRChat user's record by hand.
    /// </summary>
    /// <remarks>
    /// Its own flag rather than part of <see cref="ManageUsers"/> (which is about Modbot's own
    /// accounts) or <see cref="EditClassifications"/>. The flag is sticky: a sync sets it and
    /// nothing automatic ever clears it, so clearing is a deliberate human decision about a
    /// person's record, recorded as a fact naming who made it. That deserves to be granted on
    /// purpose rather than arriving bundled with something else.
    /// </remarks>
    EditAgeVerification = 1L << 18,

    // --- Roles (accounts and access design §3) ---

    /// <summary>
    /// Create, edit and delete roles. Separate from <see cref="ManageUsers"/> because handing
    /// somebody a role is a smaller decision than deciding what the role means.
    /// </summary>
    /// <remarks>Bit 18 belongs to the user-profile work (<c>EditAgeVerification</c>), hence 19.</remarks>
    ManageRoles = 1L << 19,

    // --- Live (M3 section 7.4) ---

    /// <summary>
    /// See the group's open instances right now, their head counts, which moderators are in each
    /// and who is there.
    /// </summary>
    /// <remarks>
    /// Its own flag rather than part of <see cref="ViewAnalytics"/>. Analytics are totals after the
    /// fact; this is where people are standing at this moment, which is a narrower thing to hand
    /// out. Not added to the built-in Moderator or Viewer roles by this change: an operator grants
    /// it on purpose, and Administrator already holds it.
    /// </remarks>
    ViewLiveInstances = 1L << 20,

    // --- AI (AI chat design §4) ---

    /// <summary>
    /// Ask questions on the Chat page. Every tool the model can use runs with this person's own
    /// permissions, so this grants a way of asking, never anything more to see.
    /// </summary>
    /// <remarks>
    /// Not added to the built-in Moderator or Viewer roles: using Chat sends group data to the
    /// provider the operator chose, so it is granted on purpose. Administrator already holds it.
    /// </remarks>
    UseAiChat = 1L << 21,

    // --- Discord account linking (Discord account linking design §11) ---

    /// <summary>
    /// End somebody else's link between their Discord and VRChat accounts.
    /// </summary>
    /// <remarks>
    /// Its own flag rather than part of <see cref="ManageUsers"/>, which is about Modbot's own
    /// accounts, or <see cref="ManageSettings"/>. Ending a link takes away the roles Modbot gave the
    /// member, which is a moderation decision about that member. Seeing a link needs
    /// <see cref="ViewProfile"/> only. Not added to the built-in roles. Bit 21 belongs to
    /// <see cref="UseAiChat"/>, hence 22.

    /// </remarks>
    ManageDiscordLinks = 1L << 22,

    /// <summary>
    /// Not stopped by AI spend limits set on this account or on any of its roles.
    /// </summary>
    /// <remarks>
    /// The limit for everyone together still applies. That one is the operator's ceiling on the
    /// bill, and a permission that could spend past it would make it a suggestion (AI chat design
    /// §10). Not in the built-in Moderator or Viewer roles; Administrator holds it.
    /// </remarks>
    UseAiPastLimits = 1L << 23,

    // --- Discord messages (M5 spec §5.1) ---

    /// <summary>
    /// Read the Discord messages Modbot has stored, deleted ones included, and a channel's messages
    /// live from Discord through the API.
    /// </summary>
    /// <remarks>
    /// Its own flag rather than part of <see cref="ViewProfile"/> or <see cref="ViewAnalytics"/>.
    /// Analytics only count messages, and a profile is what Modbot recorded about somebody; this is
    /// everything the person wrote, including what they deleted. A moderator who should see that
    /// somebody was timed out does not automatically need to read their conversations. Not added to
    /// the built-in roles. Bit 23 belongs to <see cref="UseAiPastLimits"/>, hence 24.
    /// </remarks>
    ReadDiscordMessages = 1L << 24,

    // --- Calendar (calendar design §7) ---

    /// <summary>See the calendar page: every event, where it is published and how that went.</summary>
    ViewCalendar = 1L << 25,

    /// <summary>
    /// Create, edit, cancel and delete events, and see and replace the calendar feed link.
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="ViewCalendar"/> because an event can open an instance by itself and
    /// posts to VRChat and Discord in the group's name. Not added to the built-in roles.
    /// </remarks>
    ManageCalendar = 1L << 26,

    // --- The VRChat proxy (VRChat proxy design) ---

    /// <summary>
    /// Send requests to VRChat's own API through Modbot, as the service account, at
    /// <c>/api/proxy/vrchat/…</c>.
    /// </summary>
    /// <remarks>
    /// Its own flag rather than part of <see cref="ManageSettings"/> or <see cref="Ban"/>: a
    /// proxied request can reach any VRChat endpoint the service account can, read or write,
    /// which is more than any one Modbot permission grants. Not added to the built-in roles;
    /// Administrator already holds it. The proxy's own switch, off by default, gates the route
    /// for everyone.
    /// </remarks>
    UseVRChatProxy = 1L << 27,

    // --- Giveaways (giveaways design §7) ---

    /// <summary>See the Giveaways page: the rules, the entrants, the draws and their seeds.</summary>
    /// <remarks>
    /// Its own flag rather than part of <see cref="ViewMembers"/> or <see cref="ViewAnalytics"/>.
    /// An entrant list is a list of named people with a number beside each saying how much time
    /// they spend here, which is a narrower thing to hand out than either. Not added to the
    /// built-in roles.
    /// </remarks>
    ViewGiveaways = 1L << 28,

    /// <summary>Create, edit, open, close, draw and cancel giveaways.</summary>
    /// <remarks>
    /// Separate from <see cref="ViewGiveaways"/> for the same reason the calendar's pair is
    /// separate: a giveaway posts in the group's name, and drawing one decides who gets something.
    /// Not added to the built-in roles.
    /// </remarks>
    RunGiveaways = 1L << 29,

    // --- Importing old data (import design §4) ---

    /// <summary>
    /// Upload a file of another platform's records and have Modbot write each one into the fact
    /// log, and see past imports.
    /// </summary>
    /// <remarks>
    /// Its own flag rather than part of <see cref="ManageSettings"/>, which is what it used to
    /// ride on. Changing a setting changes what Modbot does next; an import writes history that
    /// did not happen inside Modbot at all — bans, warnings and notes dated years ago, about
    /// named people, in the same log a moderator reads to decide what somebody has done before.
    /// Nothing else Modbot offers can put a claim about a person's past into that log in bulk,
    /// and the operator who should be able to change the retention window is not automatically
    /// the person who should be able to do that. Not added to the built-in roles.
    /// </remarks>
    ImportOldData = 1L << 30,

    // --- Notes (notes design §4) ----------------------------------------------------------

    /// <summary>
    /// Write a note about a person, and take one back.
    /// </summary>
    /// <remarks>
    /// Its own flag rather than part of <see cref="Warn"/>, <see cref="Kick"/> or
    /// <see cref="EditClassifications"/>. A note is not a warning and does nothing in VRChat; it
    /// puts one moderator's words about a named person into the log every other moderator reads
    /// before deciding what to do about them, and it stays there. That is the same power
    /// <see cref="ImportOldData"/> was given a flag of its own for, and the volunteer who should
    /// be able to write one is not automatically the one who should be able to ban.
    /// <para>
    /// Reading notes is not this flag: a note is a fact, and <see cref="ViewAuditLog"/> already
    /// decides who may read the facts it is stored as. Not added to the built-in roles.
    /// </para>
    /// </remarks>
    WriteNotes = 1L << 31,
    // --- Join requests (join requests design §6) ---
    //
    // Bits 32 and 33. Bit 31 was spoken for by work in flight when these were added, and a bit
    // claimed twice is the one mistake this enum cannot recover from.

    /// <summary>
    /// See the people waiting to be let into the group, and who each of them is.
    /// </summary>
    /// <remarks>
    /// Its own flag rather than part of <see cref="ViewMembers"/>. The member list is who is
    /// already in; this is a queue of people asking, read live from VRChat, and every read of it
    /// spends VRChat request budget that the member list does not. Not added to the built-in
    /// roles; Administrator already holds it.
    /// </remarks>
    ViewJoinRequests = 1L << 32,

    /// <summary>Approve or reject a join request.</summary>
    /// <remarks>
    /// Separate from <see cref="ViewJoinRequests"/> the way <see cref="ManageCalendar"/> is
    /// separate from <see cref="ViewCalendar"/>: approving one puts a stranger inside the group.
    /// Deliberately not folded into <see cref="Kick"/> or <see cref="Ban"/> either — deciding who
    /// gets in is a different job from removing somebody who is already in, and plenty of groups
    /// hand the first out more freely than the second.
    /// </remarks>
    AnswerJoinRequests = 1L << 33,
    // --- Role and ban sync (Discord sync design §8) ---
    //
    // Bits 31 to 34 belong to work landing alongside this; these two are 35 and 36.

    /// <summary>
    /// Pair VRChat group roles with Discord roles, say which side decides each pair, give Discord
    /// roles from saved lists, and switch each direction of ban sync on and off. Includes seeing
    /// what a sync would do.
    /// </summary>
    /// <remarks>
    /// Its own flag rather than part of <see cref="ManageSettings"/>. Everything else under
    /// settings changes what Modbot does to its own data; this decides that a ban in one place
    /// becomes a ban in another, which is a moderation policy rather than a configuration detail.
    /// Not added to the built-in roles.
    /// </remarks>
    ManageDiscordSync = 1L << 35,

    /// <summary>
    /// Run a sync now, including copying the bans and roles that are already different, and let a
    /// list that stopped carry on taking its Discord role from many people at once.
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="ManageDiscordSync"/> because the first run against an established
    /// server can ban or move hundreds of people in one press. Setting the pairs up and seeing
    /// what would happen is one decision; making it happen is another, and the person who should
    /// be able to do the first is not automatically the person who should be able to do the
    /// second. Not added to the built-in roles.
    /// </remarks>
    RunDiscordSync = 1L << 36,

    // --- Auto-invites (auto-invites design §9) ---
    //
    // Bit 37. Bits 31 to 34 were spoken for by work in flight when the two above were added, so
    // this carries on from 36 rather than filling a gap that may not be one.

    /// <summary>
    /// Switch auto-invites on and off, and set the rules, the minutes and how long before
    /// somebody may be invited again.
    /// </summary>
    /// <remarks>
    /// Its own flag rather than part of <see cref="ManageSettings"/>, for the reason
    /// <see cref="AnswerJoinRequests"/> is its own flag: everything else under settings changes
    /// what Modbot does to its own data, and this decides who ends up inside the group. It is
    /// also strictly larger than answering one join request, because it answers all of them in
    /// advance and without anybody looking. Not added to the built-in roles; Administrator
    /// already holds it.
    /// </remarks>
    ManageAutoInvites = 1L << 37,

    // --- The group's own VRChat page (the VRChat page's Overview, Posts and Settings tabs) ---
    //
    // Bits 38 and 39. Bit 34 has never been assigned, but the notes above say it was spoken for
    // once, so these carry on from 37 rather than filling it.

    /// <summary>
    /// Change the group's page on VRChat: name, description, rules, languages, links and who can
    /// join. Every change is sent to VRChat as Modbot's account and written to the audit log with
    /// who made it.
    /// </summary>
    EditGroupProfile = 1L << 38,

    /// <summary>Post in the group on VRChat, change a post, and delete one.</summary>
    ManageGroupPosts = 1L << 39,

    // --- The VRChat page's Roles, Invites and Gallery tabs. Bits 40 to 42. ---

    /// <summary>
    /// Create, change and delete the group's roles on VRChat: their names, descriptions and
    /// permissions. Every change is written to the audit log with who made it.
    /// </summary>
    ManageGroupRoles = 1L << 40,

    /// <summary>See the invites the group has sent on VRChat, and cancel one.</summary>
    ManageGroupInvites = 1L << 41,

    /// <summary>Add Discord pictures to one of the group's galleries on VRChat, decline them, and remove an image.</summary>
    ManageGroupGallery = 1L << 42,

    // --- The companion. Bit 43. ---

    /// <summary>
    /// Pair a companion to this account, and keep the ones already paired working.
    /// </summary>
    /// <remarks>
    /// Checked when a pairing code is made and again on every request a paired companion makes, so
    /// taking it away from somebody's roles stops their companions at the next request. Until it
    /// existed any signed-in account could pair, including one holding no permission at all, and
    /// the device it got could read who is flagged in every instance. The migration that added it
    /// gave it to the built-in Moderator role and to every role held by somebody with a working
    /// companion at the time, so nothing already paired stopped on update. Administrator already
    /// holds it.
    /// </remarks>
    PairCompanion = 1L << 43,

    // --- Saved lists (lists design §6). Bit 44. ---

    /// <summary>
    /// Make, change and delete saved lists.
    /// </summary>
    /// <remarks>
    /// Seeing a list and who is in it needs <see cref="ViewMembers"/> and <see cref="ViewProfile"/>
    /// together (See members and See profiles), because a list shows nobody a person with both
    /// could not already find. Changing one is its own flag: a list
    /// a giveaway or auto-invites names decides who they reach, so changing such a list also needs
    /// <see cref="RunGiveaways"/> or <see cref="ManageAutoInvites"/>, which the endpoint checks.
    /// Not in the built-in Moderator or Viewer roles; Administrator holds it.
    /// </remarks>
    ManageLists = 1L << 44,

    /// <summary>
    /// Make, change, move and delete Discord channels and categories, and set who can see and use
    /// them, from Modbot. Its own flag: it changes the server's layout and who sees what, which
    /// no other flag covers. Not in the built-in Moderator or Viewer roles; Administrator holds it.
    /// </summary>
    ManageDiscordChannels = 1L << 45,

    // Only 46 is still kept (for opening and closing group instances); 45 is Manage Discord channels above.

    /// <summary>
    /// Remove somebody from the Discord server from Modbot (API conventions design §8). Its own
    /// flag, apart from <see cref="Kick"/>: acting on one platform is not permission to act on the
    /// other, and Discord keeps its own permissions apart the same way.
    /// </summary>
    DiscordKick = 1L << 47,

    /// <summary>Ban somebody from the Discord server from Modbot. Apart from <see cref="Ban"/>, as above.</summary>
    DiscordBan = 1L << 48,

    /// <summary>Lift a Discord ban from Modbot. Apart from <see cref="DiscordBan"/>, as Unban is from Ban.</summary>
    DiscordUnban = 1L << 49,

    /// <summary>Time a member of the Discord server out from Modbot.</summary>
    DiscordTimeOut = 1L << 50,

    /// <summary>
    /// Let somebody in at the Discord join gate, remove them there, hold new joiners, lift the hold
    /// and pause the server's invites (join gate design §11). Its own flag: deciding who gets into
    /// the server is not the same as removing one person from it. Not in the built-in Moderator or
    /// Viewer roles; Administrator holds it.
    /// </summary>
    ManageJoinGate = 1L << 51,

    // --- Posts and the Marketing tab (posts design §4.1). Bits 52 and 53. ---

    /// <summary>See the Marketing tab: every post, where it goes, and how each site took it.</summary>
    /// <remarks>
    /// Its own flag rather than part of <see cref="ViewCalendar"/>: a post reaches beyond the
    /// calendar, and the Marketing tab lists posts nobody tied to an event. Not in the built-in
    /// roles; Administrator holds it.
    /// </remarks>
    ViewPosts = 1L << 52,

    /// <summary>
    /// Write, schedule, edit, cancel and send posts, try a failed one again, and edit or delete one
    /// on the site it went to.
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="ViewPosts"/> for the reason the calendar's pair is separate: a post
    /// goes out in the group's name, in public. Not <see cref="ManageGroupPosts"/>, which stays the
    /// VRChat page's Posts tab (decision 17), and not <see cref="ManageCalendar"/>: ticking a post on
    /// an event will need both. Not in the built-in roles; Administrator holds it.
    /// </remarks>
    ManagePosts = 1L << 53,

    // --- Instance announcements. Bit 54. ---

    /// <summary>
    /// Send a message to everyone in one of the group's open instances, now or at a time, and call
    /// off one that has not gone yet.
    /// </summary>
    /// <remarks>
    /// Its own flag rather than part of <see cref="ManagePosts"/> or <see cref="ManageGroupPosts"/>:
    /// a post is read by whoever opens it, and this pops up in front of every person standing in
    /// the instance, in the group's name. Seeing the instances and the announcements needs
    /// <see cref="ViewLiveInstances"/>. Not in the built-in roles; Administrator holds it.
    /// </remarks>
    AnnounceInInstances = 1L << 54,

    // --- Availability (availability design §3). Bits 55 and 56. ---

    /// <summary>
    /// Fill in your own weekly times: which hours of the week you are free, and in which time zone.
    /// </summary>
    /// <remarks>
    /// Its own flag rather than part of <see cref="ViewAvailability"/>: a person who gives their
    /// times is not automatically a person who may see everyone else's, and the other way round.
    /// Holding this also puts the person on the team's list, so it is granted on purpose. Not in
    /// the built-in roles; Administrator holds it.
    /// </remarks>
    EnterAvailability = 1L << 55,

    /// <summary>
    /// See when the team is free: the heatmap, the best times and who is in each hour.
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="EnterAvailability"/> because a team's weekly habits are about named
    /// people. Not in the built-in roles; Administrator holds it.
    /// </remarks>
    ViewAvailability = 1L << 56,

    // --- Member reports (Discord commands design §3.4). Bits 57 and 58. ---

    /// <summary>
    /// See the Reports page: what members told the mods with <c>/report</c> or Report to mods, who
    /// reported, and the message they quoted.
    /// </summary>
    /// <remarks>
    /// Its own flag rather than part of <see cref="ReviewTickets"/>, which moderators deliberately do
    /// not hold: a report is a member's question to the mods, and moderators are the ones who answer
    /// it. A report about a staff account is the exception and is shown only to people who also hold
    /// <see cref="ReviewTickets"/> (M4 design §8.3). In the built-in Moderator role; Administrator
    /// holds it.
    /// </remarks>
    ViewReports = 1L << 57,

    /// <summary>Close a report, with a note saying what was done.</summary>
    /// <remarks>
    /// Separate from <see cref="ViewReports"/> for the reason the calendar's pair is separate. In the
    /// built-in Moderator role; Administrator holds it.
    /// </remarks>
    HandleReports = 1L << 58,

    // --- Calendar templates (calendar templates plan, step 2). Bit 59. ---

    /// <summary>Make, change and delete calendar event templates.</summary>
    /// <remarks>
    /// Separate from <see cref="ManageCalendar"/>: anyone who holds that may read the templates and
    /// make an event from one, but a template decides what a whole run of events will say, in the
    /// group's name, so changing one is its own decision. Not in the built-in roles; Administrator
    /// holds it.
    /// </remarks>
    ManageTemplates = 1L << 59,

    // --- Partners (partner tracker). Bit 60. ---

    /// <summary>
    /// See the Partners page and keep it: add a partner group, change what is known about it, and
    /// delete it.
    /// </summary>
    /// <remarks>
    /// One flag for seeing and changing, not a pair: the page is staff-only (decided 2026-10-13), and
    /// its contacts and notes are about people in other groups, so nobody gets to read it without
    /// being trusted to keep it. Not in the built-in roles; Administrator holds it.
    /// </remarks>
    ManagePartners = 1L << 60,

    // --- Feedback (feedback design §4). Bits 61 and 34. ---
    //
    // Bit 62 is Administrator and bit 63 is the sign bit, so the second flag takes bit 34: it has
    // never been assigned (the join requests and sync notes above skipped it) and no branch claims it.

    /// <summary>
    /// Send feedback to the admins: speak or type a bug, an idea or a change from the companion, or
    /// have AI chat file one for you.
    /// </summary>
    /// <remarks>
    /// Its own flag rather than part of <see cref="UseAiChat"/>: the button works with AI off, and
    /// everyone on the staff may use it. In the built-in Moderator role (added by the migration that
    /// made the table, as <see cref="PairCompanion"/> was); Administrator holds it. Reading what was
    /// sent is <see cref="ReviewFeedback"/>.
    /// </remarks>
    SendFeedback = 1L << 61,

    /// <summary>
    /// See the Feedback page, open what staff sent, and set its status.
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="SendFeedback"/>: what a team member sent is addressed to the admins,
    /// not to every other member of the team. Not in the built-in roles; Administrator holds it.
    /// </remarks>
    ReviewFeedback = 1L << 34,

    /// <summary>
    /// Satisfies every requirement, including flags added after this account was created. Checked
    /// explicitly rather than defined as an OR of the others, so a new flag does not quietly go
    /// ungranted to the one account that is supposed to have everything.
    /// </summary>
    Administrator = 1L << 62,
}
