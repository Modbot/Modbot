using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modbot.Analytics.Facts;
using Modbot.Analytics.DailyTotals;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Time;
using Npgsql;

namespace Modbot.Analytics.Retention;

/// <summary>
/// Erases every fact about one subject, on request.
/// </summary>
/// <remarks>
/// <para>
/// Spec 5.5. Presence data -- who was where, for how long, wearing what -- is genuinely personal
/// information even though the group could have watched it happen, and the defensible position is
/// that it lives on the group's own server, retention is configurable, and <em>deletion works</em>.
/// This is the part that has to actually work.
/// </para>
/// <para>
/// <strong>This is the one place a DELETE is right.</strong> Retention prunes by dropping
/// partitions because it removes everything below a date; a purge removes one person's rows from
/// every partition at once, and there is no partitioning scheme that makes that a DROP. It is also
/// rare and small: one person's facts, on request.
/// </para>
/// </remarks>
public interface IUserPurger
{
    Task<PurgeResult> PurgeAsync(
        FactPlatform platform,
        string subjectId,
        PurgeActor? actor = null,
        CancellationToken ct = default);
}

/// <summary>
/// Who asked for the purge.
/// </summary>
/// <remarks>
/// Erasing somebody is the most consequential thing an operator can do, so the record of it names
/// the account that did it -- and nothing else about the person erased. Null for a purge nobody
/// pressed a button for, which today is only the test suite.
/// </remarks>
/// <param name="AccountId">The Modbot account. Goes in the fact's actor column.</param>
/// <param name="Username">Their username at the time. Names change; this is what was seen then.</param>
public sealed record PurgeActor(Guid AccountId, string Username);

/// <param name="FactsDeleted">Facts erased.</param>
/// <param name="CountedDailyTotalsDeleted">
/// Counted-only daily total rows erased -- the per-user aggregates that have no fact behind them and so
/// would otherwise survive the purge (spec 5.2.1).
/// </param>
/// <param name="DaysRecomputed">Days rebuilt so that no aggregate still includes the facts.</param>
/// <param name="MessagesDeleted">
/// Discord messages the person wrote, erased with every earlier text of them (M5 spec §5.1). Zero
/// for anyone but a Discord user.
/// </param>
/// <param name="GiveawayEntriesDeleted">Standing giveaway entries removed.</param>
/// <param name="GiveawayEntrantsBlanked">
/// Rows in a past draw's frozen entrant list whose name and ids were erased, keeping the place and
/// the weight (giveaways design §6.3).
/// </param>
/// <param name="EventInvitesDeleted">Rows on events' invite queues (calendar auto-invite design §8).</param>
/// <param name="EventRemindersDeleted">Reminders they asked for with <c>/remindme</c>, whatever their state (Discord commands design §3.5).</param>
/// <param name="MemberReportsDeleted">Member reports they made and reports made about them, whatever their state (Discord commands design §3.4).</param>
/// <param name="InviteJoinsDeleted">Rows saying which invite a Discord account joined with, and when (invite tracking).</param>
/// <param name="LinkRemindersDeleted">Rows saying a Discord account was sent the one-time link reminder (account links).</param>
/// <param name="WelcomesDeleted">Rows saying a Discord account was welcomed, or is waiting for the join gate to be (welcome steps).</param>
/// <param name="SupportersDeleted">Supporters (Ko-fi or Patreon) matched to a Discord account, with their payment rows, and the code they got from <c>/supporter-code</c> (supporters).</param>
/// <param name="EventAlertsDeleted">
/// Event alert rows that named them: their sign-ups, their choice of way and the alerts queued for
/// them (event alerts design §7). Added together; the record names nobody.
/// </param>
public sealed record PurgeResult(
    int FactsDeleted,
    int CountedDailyTotalsDeleted,
    int DaysRecomputed,
    int MessagesDeleted = 0,
    int GiveawayEntriesDeleted = 0,
    int GiveawayEntrantsBlanked = 0,
    int EventInvitesDeleted = 0,
    int EventRemindersDeleted = 0,
    int MemberReportsDeleted = 0,
    int EventAlertsDeleted = 0,
    int InviteJoinsDeleted = 0,
    int LinkRemindersDeleted = 0,
    int WelcomesDeleted = 0,
    int SupportersDeleted = 0);

/// <inheritdoc />
public sealed class UserPurger : IUserPurger
{
    private readonly ModbotContext _db;
    private readonly IModbotClock _clock;
    private readonly DailyTotalsJob _dailyTotals;
    private readonly IFactWriter _facts;
    private readonly EventPartitionMaintainer _partitions;

    public UserPurger(
        ModbotContext db,
        IModbotClock clock,
        DailyTotalsJob dailyTotals,
        IFactWriter facts,
        EventPartitionMaintainer partitions)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(dailyTotals);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(partitions);

        _db = db;
        _clock = clock;
        _dailyTotals = dailyTotals;
        _facts = facts;
        _partitions = partitions;
    }

    /// <summary>
    /// Erases the subject's facts, the per-user counts that only exist as aggregates, and rebuilds
    /// the daily totals for the days involved.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <strong>Facts where this person was the <em>actor</em> are kept.</strong> A moderator's ban
    /// is a record about the person who was banned, and erasing it on the moderator's request
    /// would delete someone else's moderation history and destroy the accountability spec 5.8 is
    /// built on. A moderator leaving the group is not grounds to unwrite what they did while they
    /// were in it.
    /// </para>
    /// <para>
    /// Computed daily totals are recomputed rather than deleted. What survives is only what the
    /// surviving facts still say, which is the invariant (spec 5.2) -- deleting derived rows that
    /// a rebuild would put straight back would be theatre. Counted-only rows dimensioned on this
    /// person <em>are</em> deleted: nothing can recompute them, so they are the only copy, and for
    /// a per-user message count that copy is exactly the personal data being erased.
    /// </para>
    /// <para>
    /// One transaction. A purge that deleted the facts and then failed to recompute would leave
    /// aggregates that still counted them, which is the failure that turns "deletion works" into a
    /// claim nobody should have made.
    /// </para>
    /// </remarks>
    public async Task<PurgeResult> PurgeAsync(
        FactPlatform platform,
        string subjectId,
        PurgeActor? actor = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        var ownsTransaction = _db.Database.CurrentTransaction is null;
        var transaction = ownsTransaction ? await _db.Database.BeginTransactionAsync(ct) : null;

        try
        {
            // Collected before the delete: afterwards there is nothing left to ask.
            var days = await _dailyTotals.DaysTouchedBySubjectAsync(platform, subjectId, ct);

            // A Discord user's messages are in the message totals too.
            if (platform == FactPlatform.Discord)
            {
                days = days
                    .Concat(await _dailyTotals.MessageDaysByAuthorAsync(subjectId, ct))
                    .Distinct()
                    .Order()
                    .ToList();
            }

            // Which of this person's facts were one decision, before the facts themselves: the
            // rows name fact ids, and once the facts are gone there is nothing left to match on.
            await ExecuteAsync(
                """
                DELETE FROM modbot_linked_fact l
                USING modbot_event e
                WHERE l.fact_id = e.id AND l.occurred_at = e.occurred_at
                  AND e.subject_platform = @platform AND e.subject_id = @subject
                """,
                ct,
                new NpgsqlParameter("platform", (short)platform),
                new NpgsqlParameter("subject", subjectId));

            // And which feature and rule caused them, for the same reason.
            await ExecuteAsync(
                """
                DELETE FROM modbot_fact_cause c
                USING modbot_event e
                WHERE c.fact_id = e.id AND c.occurred_at = e.occurred_at
                  AND e.subject_platform = @platform AND e.subject_id = @subject
                """,
                ct,
                new NpgsqlParameter("platform", (short)platform),
                new NpgsqlParameter("subject", subjectId));

            // And which other clients reported them, for the same reason.
            await ExecuteAsync(
                """
                DELETE FROM modbot_event_report r
                USING modbot_event e
                WHERE r.fact_id = e.id AND r.occurred_at = e.occurred_at
                  AND e.subject_platform = @platform AND e.subject_id = @subject
                """,
                ct,
                new NpgsqlParameter("platform", (short)platform),
                new NpgsqlParameter("subject", subjectId));

            var factsDeleted = await ExecuteAsync(
                """
                DELETE FROM modbot_event
                WHERE subject_platform = @platform AND subject_id = @subject
                """,
                ct,
                new NpgsqlParameter("platform", (short)platform),
                new NpgsqlParameter("subject", subjectId));

            // The rows that say "this record was imported" name the person too, and leaving
            // them would make a later upload of the same file a silent no-op for exactly the
            // records that were erased (import design §7).
            await ExecuteAsync(
                """
                DELETE FROM import_record
                WHERE subject_platform = @platform AND subject_id = @subject
                """,
                ct,
                new NpgsqlParameter("platform", (short)platform),
                new NpgsqlParameter("subject", subjectId));

            // A watch is a moderator's words about the person, the same as a note, and a note is
            // erased with the facts it is. The watch's own facts went with the rest above.
            await ExecuteAsync(
                """
                DELETE FROM person_watch
                WHERE subject_platform = @platform AND subject_id = @subject
                """,
                ct,
                new NpgsqlParameter("platform", (short)platform),
                new NpgsqlParameter("subject", subjectId));

            // An appeal is staff's record about the person and goes with the rest. Its facts went
            // above; the year's report counts one fewer, which is what erasing them means.
            if (platform == FactPlatform.VRChat)
            {
                await ExecuteAsync(
                    "DELETE FROM appeal WHERE user_id = @subject",
                    ct,
                    new NpgsqlParameter("subject", subjectId));
            }

            var dailyTotalsDeleted = await ExecuteAsync(
                """
                DELETE FROM modbot_daily_total
                WHERE origin = @origin AND dimension = ANY(@dimensions)
                """,
                ct,
                new NpgsqlParameter("origin", (short)DailyTotalOrigin.Counted),
                new NpgsqlParameter("dimensions", Dimensions(platform, subjectId)));

            var messagesDeleted = platform == FactPlatform.Discord
                ? await DeleteMessagesAsync(subjectId, ct)
                : 0;

            var (entriesDeleted, entrantsBlanked) = await ErasedFromGiveawaysAsync(platform, subjectId, ct);

            // Pictures they posted for the group gallery, waiting or decided, name them by id.
            if (platform == FactPlatform.Discord)
            {
                await ExecuteAsync(
                    "DELETE FROM gallery_submission WHERE author_discord_id = @subject",
                    ct,
                    new NpgsqlParameter("subject", subjectId));
            }

            // An event's invite queue names the person by id (calendar auto-invite design §8). Their
            // row goes; the event's "Invited N of M" counts one fewer, which is what erasing them means.
            var invitesDeleted = await ExecuteAsync(
                platform == FactPlatform.Discord
                    ? "DELETE FROM calendar_invite WHERE discord_user_id = @subject"
                    : "DELETE FROM calendar_invite WHERE vrchat_user_id = @subject",
                ct,
                new NpgsqlParameter("subject", subjectId));

            // Their own "Get event invites" choice names them too (calendar auto-invite design §2.1).
            // Gone with the rest: a purged person is invited again only once they ask again.
            // For a VRChat account: the choice stored with it, and the one of the Discord account
            // linked to it now, since that is what makes it count for this VRChat account.
            await ExecuteAsync(
                platform == FactPlatform.Discord
                    ? "DELETE FROM event_invite_choice WHERE discord_user_id = @subject"
                    : """
                      DELETE FROM event_invite_choice
                      WHERE vrchat_user_id = @subject
                         OR discord_user_id IN (
                             SELECT discord_user_id FROM discord_account_link
                             WHERE vrchat_user_id = @subject AND unlinked_at IS NULL)
                      """,
                ct,
                new NpgsqlParameter("subject", subjectId));

            // The reminders they asked for with /remindme name their Discord account (Discord commands
            // design §3.5): waiting, sent and stopped alike. For a VRChat account, the Discord account
            // linked to it now, since that is who the reminders were for.
            var remindersDeleted = await ExecuteAsync(
                platform == FactPlatform.Discord
                    ? "DELETE FROM event_reminder WHERE discord_user_id = @subject"
                    : """
                      DELETE FROM event_reminder
                      WHERE discord_user_id IN (
                          SELECT discord_user_id FROM discord_account_link
                          WHERE vrchat_user_id = @subject AND unlinked_at IS NULL)
                      """,
                ct,
                new NpgsqlParameter("subject", subjectId));

            // The birthday they set with /birthday names their Discord account. For a VRChat account,
            // the Discord account linked to it now, as with reminders. A row whose birthday role is
            // still held keeps only that role, with no month and day, as when a member takes their
            // birthday off: the next birthday pass takes the role back and deletes the row, which it
            // could not do for a row that is already gone.
            var theirDiscordAccount = platform == FactPlatform.Discord
                ? "discord_user_id = @subject"
                : """
                  discord_user_id IN (
                      SELECT discord_user_id FROM discord_account_link
                      WHERE vrchat_user_id = @subject AND unlinked_at IS NULL)
                  """;

            await ExecuteAsync(
                $"UPDATE member_birthday SET month = 0, day = 0 WHERE role_given_id IS NOT NULL AND {theirDiscordAccount}",
                ct,
                new NpgsqlParameter("subject", subjectId));

            await ExecuteAsync(
                $"DELETE FROM member_birthday WHERE role_given_id IS NULL AND {theirDiscordAccount}",
                ct,
                new NpgsqlParameter("subject", subjectId));

            // Their picks on votes name their Discord account (for a VRChat account, the one linked to
            // it now). The vote itself and the counts stay; the person's pick goes, so their count
            // falls by one the next time the page or the message is rewritten.
            await ExecuteAsync(
                $"DELETE FROM vote_pick WHERE {theirDiscordAccount}",
                ct,
                new NpgsqlParameter("subject", subjectId));

            // The member milestones name a VRChat account: the dates of events they came to, the points
            // given for them, and their last visit with the marks for what was posted. A post already in Discord stays there.
            if (platform == FactPlatform.VRChat)
            {
                await ExecuteAsync(
                    "DELETE FROM event_attendee WHERE user_id = @subject",
                    ct,
                    new NpgsqlParameter("subject", subjectId));

                await ExecuteAsync(
                    "DELETE FROM member_point WHERE user_id = @subject",
                    ct,
                    new NpgsqlParameter("subject", subjectId));

                await ExecuteAsync(
                    "DELETE FROM member_milestone WHERE user_id = @subject",
                    ct,
                    new NpgsqlParameter("subject", subjectId));
            }

            // Which invite they joined the Discord server with (invite tracking) holds their Discord
            // account and the time. For a VRChat account, the Discord account linked to it now, as
            // with reminders. The invite and its other joins stay.
            var inviteJoinsDeleted = await ExecuteAsync(
                platform == FactPlatform.Discord
                    ? "DELETE FROM discord_invite_join WHERE user_id = @subject"
                    : """
                      DELETE FROM discord_invite_join
                      WHERE user_id IN (
                          SELECT discord_user_id FROM discord_account_link
                          WHERE vrchat_user_id = @subject AND unlinked_at IS NULL)
                      """,
                ct,
                new NpgsqlParameter("subject", subjectId));

            // The one-time link reminder names the Discord account it was sent to. For a VRChat
            // account, the Discord account linked to it now, as with reminders.
            var linkRemindersDeleted = await ExecuteAsync(
                platform == FactPlatform.Discord
                    ? "DELETE FROM discord_link_nudge WHERE discord_user_id = @subject"
                    : """
                      DELETE FROM discord_link_nudge
                      WHERE discord_user_id IN (
                          SELECT discord_user_id FROM discord_account_link
                          WHERE vrchat_user_id = @subject AND unlinked_at IS NULL)
                      """,
                ct,
                new NpgsqlParameter("subject", subjectId));

            // The smart welcome keeps a row per Discord account it welcomed or is holding for the join
            // gate, so nobody is welcomed twice. For a VRChat account, the Discord account linked to it
            // now, as with reminders.
            var welcomesDeleted = await ExecuteAsync(
                platform == FactPlatform.Discord
                    ? "DELETE FROM discord_welcome WHERE discord_user_id = @subject"
                    : """
                      DELETE FROM discord_welcome
                      WHERE discord_user_id IN (
                          SELECT discord_user_id FROM discord_account_link
                          WHERE vrchat_user_id = @subject AND unlinked_at IS NULL)
                      """,
                ct,
                new NpgsqlParameter("subject", subjectId));

            // A supporter is matched to a Discord account; their payment rows go with them. For a
            // VRChat account, the Discord account linked to it now, as with welcomes. A supporter nobody
            // matched yet is known only by a fingerprint, so there is nothing to look them up by.
            var supportersDeleted = await ExecuteAsync(
                platform == FactPlatform.Discord
                    ? "DELETE FROM supporter WHERE discord_user_id = @subject"
                    : """
                      DELETE FROM supporter
                      WHERE discord_user_id IN (
                          SELECT discord_user_id FROM discord_account_link
                          WHERE vrchat_user_id = @subject AND unlinked_at IS NULL)
                      """,
                ct,
                new NpgsqlParameter("subject", subjectId));

            // A supporter staff moved off this account may still name it as the one Modbot gave a role to.
            // The account is gone, so there is no role left to take back and nothing left that names it.
            await ExecuteAsync(
                platform == FactPlatform.Discord
                    ? "UPDATE supporter SET given_discord_user_id = NULL, given_discord_role_id = NULL WHERE given_discord_user_id = @subject"
                    : """
                      UPDATE supporter SET given_discord_user_id = NULL, given_discord_role_id = NULL
                      WHERE given_discord_user_id IN (
                          SELECT discord_user_id FROM discord_account_link
                          WHERE vrchat_user_id = @subject AND unlinked_at IS NULL)
                      """,
                ct,
                new NpgsqlParameter("subject", subjectId));

            // The code they got from /supporter-code is theirs too, and is counted with the supporter.
            supportersDeleted += await ExecuteAsync(
                platform == FactPlatform.Discord
                    ? "DELETE FROM supporter_code WHERE discord_user_id = @subject"
                    : """
                      DELETE FROM supporter_code
                      WHERE discord_user_id IN (
                          SELECT discord_user_id FROM discord_account_link
                          WHERE vrchat_user_id = @subject AND unlinked_at IS NULL)
                      """,
                ct,
                new NpgsqlParameter("subject", subjectId));

            // Event alerts name a Discord account three ways (event alerts design §7): what they
            // signed up for, their choice of way, and the alerts queued or sent to them. For a
            // VRChat account, the Discord account linked to it now, as with reminders.
            var alertsDeleted = 0;
            foreach (var table in new[] { "event_alert_signup", "event_alert_member", "event_alert_delivery" })
            {
                alertsDeleted += await ExecuteAsync(
                    platform == FactPlatform.Discord
                        ? $"DELETE FROM {table} WHERE discord_user_id = @subject"
                        : $"""
                          DELETE FROM {table}
                          WHERE discord_user_id IN (
                              SELECT discord_user_id FROM discord_account_link
                              WHERE vrchat_user_id = @subject AND unlinked_at IS NULL)
                          """,
                    ct,
                    new NpgsqlParameter("subject", subjectId));
            }

            // The member reports they made and the ones made about them (Discord commands design
            // §3.4): the row is the only place the reporter is named, and it also holds the
            // reported person's name and the quoted message, so it goes whichever way round they
            // are in it. For a VRChat account: the reports about it by its linked Discord account,
            // and those made by or about the Discord account linked to it now.
            var reportsDeleted = await ExecuteAsync(
                platform == FactPlatform.Discord
                    ? "DELETE FROM member_report WHERE reporter_discord_id = @subject OR reported_discord_id = @subject"
                    : """
                      DELETE FROM member_report
                      WHERE reported_vrchat_user_id = @subject
                         OR reporter_discord_id IN (
                             SELECT discord_user_id FROM discord_account_link
                             WHERE vrchat_user_id = @subject AND unlinked_at IS NULL)
                         OR reported_discord_id IN (
                             SELECT discord_user_id FROM discord_account_link
                             WHERE vrchat_user_id = @subject AND unlinked_at IS NULL)
                      """,
                ct,
                new NpgsqlParameter("subject", subjectId));

            // Which Discord roles a list gave them names them too (roles from lists design §8).
            // Without the row Modbot no longer knows it gave the role, so it never takes it away:
            // the role stays in Discord until somebody removes it there.
            await ExecuteAsync(
                platform == FactPlatform.Discord
                    ? "DELETE FROM discord_list_role_given WHERE discord_user_id = @subject"
                    : "DELETE FROM discord_list_role_given WHERE vrchat_user_id = @subject",
                ct,
                new NpgsqlParameter("subject", subjectId));

            // Their answers on the member profile and who they let read them (member profiles design
            // §6). For a VRChat account: those of the Discord account linked to it now.
            await ExecuteAsync(
                platform == FactPlatform.Discord
                    ? "DELETE FROM member_profile_value WHERE discord_user_id = @subject"
                    : """
                      DELETE FROM member_profile_value
                      WHERE discord_user_id IN (
                          SELECT discord_user_id FROM discord_account_link
                          WHERE vrchat_user_id = @subject AND unlinked_at IS NULL)
                      """,
                ct,
                new NpgsqlParameter("subject", subjectId));

            // And their Findable switch (member profiles design §8), by the same rule.
            await ExecuteAsync(
                platform == FactPlatform.Discord
                    ? "DELETE FROM member_profile WHERE discord_user_id = @subject"
                    : """
                      DELETE FROM member_profile
                      WHERE discord_user_id IN (
                          SELECT discord_user_id FROM discord_account_link
                          WHERE vrchat_user_id = @subject AND unlinked_at IS NULL)
                      """,
                ct,
                new NpgsqlParameter("subject", subjectId));

            // The spotlight drafts that have not gone out hold their name, their answers and their
            // avatar (spotlight design §9). The card and the note staff typed share one text, so they
            // cannot be told apart: such a draft is deleted whole, with the avatar copy it kept if no
            // other post or event uses it. A draft with a site that has sent, may have sent or
            // failed is a post that went out, and stays as it is. The week row stays too (below), so
            // that week gets no second draft.
            const string unsentSpotlightDrafts = """
                SELECT p.id FROM post p
                JOIN spotlight_week w ON w.post_id = p.id
                WHERE p.kind = 'spotlight'
                  AND {0}
                  AND NOT EXISTS (
                      SELECT 1 FROM post_destination d
                      WHERE d.post_id = p.id
                        AND d.state IN ('sending', 'checking', 'posted', 'removed', 'failed'))
                """;

            var featuredIs = platform == FactPlatform.Discord
                ? "w.discord_user_id = @subject"
                : """
                  w.discord_user_id IN (
                      SELECT discord_user_id FROM discord_account_link
                      WHERE vrchat_user_id = @subject AND unlinked_at IS NULL)
                  """;
            var drafts = string.Format(System.Globalization.CultureInfo.InvariantCulture, unsentSpotlightDrafts, featuredIs);

            await ExecuteAsync(
                $"""
                 DELETE FROM calendar_cover_picture c
                 WHERE c.id IN (SELECT p.picture_id FROM post p WHERE p.id IN ({drafts}) AND p.picture_id IS NOT NULL)
                   AND NOT EXISTS (SELECT 1 FROM post o WHERE o.picture_id = c.id AND o.id NOT IN ({drafts}))
                   AND NOT EXISTS (SELECT 1 FROM calendar_event e WHERE e.cover_picture_id = c.id)
                 """,
                ct,
                new NpgsqlParameter("subject", subjectId));

            await ExecuteAsync(
                $"DELETE FROM post WHERE id IN ({drafts})",
                ct,
                new NpgsqlParameter("subject", subjectId));

            // And the weeks they were featured in the spotlight (spotlight design §4), by the same
            // rule. The week stays (with its draft, if it went out), so no second draft is made for it;
            // only the member is cleared.
            await ExecuteAsync(
                platform == FactPlatform.Discord
                    ? "UPDATE spotlight_week SET discord_user_id = NULL WHERE discord_user_id = @subject"
                    : """
                      UPDATE spotlight_week SET discord_user_id = NULL
                      WHERE discord_user_id IN (
                          SELECT discord_user_id FROM discord_account_link
                          WHERE vrchat_user_id = @subject AND unlinked_at IS NULL)
                      """,
                ct,
                new NpgsqlParameter("subject", subjectId));

            // And whether they are a friend of the group's VRChat account, which names them too.
            if (platform == FactPlatform.VRChat)
            {
                await ExecuteAsync(
                    "DELETE FROM vrchat_friend WHERE user_id = @subject",
                    ct,
                    new NpgsqlParameter("subject", subjectId));
            }

            if (days.Count > 0)
                await _dailyTotals.RecomputeDaysAsync(days, ct);

            var result = new PurgeResult(
                factsDeleted, dailyTotalsDeleted, days.Count, messagesDeleted, entriesDeleted, entrantsBlanked, invitesDeleted, remindersDeleted, reportsDeleted, alertsDeleted, inviteJoinsDeleted, linkRemindersDeleted, welcomesDeleted, supportersDeleted);

            await RecordAsync(platform, actor, result, ct);

            if (transaction is not null)
                await transaction.CommitAsync(ct);

            return result;
        }
        finally
        {
            if (transaction is not null)
                await transaction.DisposeAsync();
        }
    }

    /// <summary>
    /// The dimension strings a per-user daily total might have been written under.
    /// </summary>
    /// <remarks>
    /// The platform-qualified form is what the daily totals job produces and what callers of
    /// <see cref="IDailyTotalCounter"/> should use, so that a Discord snowflake and a VRChat id cannot
    /// merge into one person. The bare id is included because a counter somewhere may have written
    /// one, and a purge that missed rows on a formatting technicality would be the worst possible
    /// place to be strict.
    /// </remarks>
    private static string[] Dimensions(FactPlatform platform, string subjectId)
        => [DailyTotalDimensions.ForUser(platform, subjectId), subjectId];

    /// <summary>
    /// Deletes a Discord user's messages and every earlier text of them.
    /// </summary>
    /// <remarks>
    /// Messages the person wrote, not messages that mention or reply to them: those are somebody
    /// else's words. Edits first, while the messages still say which ids are theirs.
    /// </remarks>
    private async Task<int> DeleteMessagesAsync(string authorId, CancellationToken ct)
    {
        await ExecuteAsync(
            """
            DELETE FROM discord_message_edit e
            USING discord_message m
            WHERE m.author_id = @author AND e.message_id = m.message_id AND e.sent_at = m.sent_at
            """,
            ct,
            new NpgsqlParameter("author", authorId));

        return await ExecuteAsync(
            "DELETE FROM discord_message WHERE author_id = @author",
            ct,
            new NpgsqlParameter("author", authorId));
    }

    /// <summary>
    /// Takes the person out of every giveaway: their standing entries go, and their name and ids
    /// come off every frozen entrant list they are in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The two halves pull opposite ways and both matter. A snapshot is what makes a past draw
    /// checkable (giveaways design §5.1), so deleting the row would make an old result
    /// unverifiable for everybody else; a purge has to actually erase the person, so keeping their
    /// name would make the erasure a claim rather than a fact.
    /// </para>
    /// <para>
    /// What is kept is the place in the list and the weight — the numbers the draw was worked out
    /// from, which are about nobody once the name is gone. Anyone can still reproduce the draw
    /// from the snapshot and the seed; the row that used to be a person now says only "somebody,
    /// with this weight, in this position", and is marked as erased so it does not read as a
    /// missing name.
    /// </para>
    /// </remarks>
    private async Task<(int Entries, int Entrants)> ErasedFromGiveawaysAsync(
        FactPlatform platform, string subjectId, CancellationToken ct)
    {
        var entries = platform == FactPlatform.Discord
            ? await ExecuteAsync(
                "DELETE FROM giveaway_entry WHERE discord_user_id = @subject",
                ct,
                new NpgsqlParameter("subject", subjectId))
            : 0;

        var entrants = await ExecuteAsync(
            """
            UPDATE giveaway_entrant
            SET name = NULL, vrchat_user_id = NULL, discord_user_id = NULL, key = '', purged = TRUE
            WHERE (vrchat_user_id = @subject OR discord_user_id = @subject) AND purged = FALSE
            """,
            ct,
            new NpgsqlParameter("subject", subjectId));

        return (entries, entrants);
    }

    /// <summary>
    /// Records that a purge happened -- who did it, when, and how much went -- and deliberately
    /// not who it was about.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An erasure log that names the erased person is not an erasure. What is worth keeping is
    /// that data was destroyed, by whom and how much, which is what makes the deletion auditable
    /// without undoing it.
    /// </para>
    /// <para>
    /// The platform is recorded because "a VRChat account" and "a Discord account" are different
    /// operations and neither word points at anybody. Nothing free-text is recorded at all: a
    /// written reason, which is what <c>DestroyEvidence</c> requires, would be the one field on
    /// this fact a moderator could type a name into.
    /// </para>
    /// </remarks>
    private async Task RecordAsync(
        FactPlatform platform, PurgeActor? actor, PurgeResult result, CancellationToken ct)
    {
        await _partitions.EnsureForAsync(_clock.UtcNow, ct);

        var data = new JsonObject
        {
            ["platform"] = platform.ToString(),
            ["facts"] = result.FactsDeleted,
            // Key kept as first written: this is fact data already in modbot_event.
            ["countedDailyTotals"] = result.CountedDailyTotalsDeleted,
            ["daysRecomputed"] = result.DaysRecomputed,
            ["messages"] = result.MessagesDeleted,
            ["giveawayEntries"] = result.GiveawayEntriesDeleted,
            ["giveawayPlaces"] = result.GiveawayEntrantsBlanked,
            ["eventInvites"] = result.EventInvitesDeleted,
            ["eventReminders"] = result.EventRemindersDeleted,
            ["memberReports"] = result.MemberReportsDeleted,
            ["eventAlerts"] = result.EventAlertsDeleted,
            ["inviteJoins"] = result.InviteJoinsDeleted,
            ["linkReminders"] = result.LinkRemindersDeleted,
            ["welcomes"] = result.WelcomesDeleted,
            ["supporters"] = result.SupportersDeleted,
        };

        if (actor is not null)
            data["actorDisplayName"] = actor.Username;

        await _facts.WriteAsync(
            new FactRecord
            {
                Type = FactType.UserPurged,
                OccurredAt = _clock.UtcNow,
                SubjectPlatform = FactPlatform.Modbot,
                SubjectId = "purge",
                ActorPlatform = actor is null ? null : FactPlatform.Modbot,
                ActorId = actor?.AccountId.ToString(),
                Source = FactSource.Modbot,
                Data = data,
            },
            ct);
    }

    private async Task<int> ExecuteAsync(string sql, CancellationToken ct, params NpgsqlParameter[] parameters)
    {
#pragma warning disable EF1002 // Constant SQL; every value is a parameter.
        return await _db.Database.ExecuteSqlRawAsync(sql, parameters, ct);
#pragma warning restore EF1002
    }
}
