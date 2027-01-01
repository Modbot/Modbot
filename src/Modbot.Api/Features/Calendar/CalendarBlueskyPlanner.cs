using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modbot.Analytics.Facts;
using Modbot.Core.Bluesky;
using Modbot.Core.Calendar;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Logging;
using Modbot.Core.Posts;
using Modbot.Core.Time;
using Serilog;

namespace Modbot.Api.Features.Calendar;

/// <param name="Made">Posts made for dates that came due.</param>
/// <param name="Changed">Posts changed, cancelled or made ready to go again.</param>
/// <param name="Deleted">Posts taken down from Bluesky.</param>
public sealed record CalendarBlueskyPass(int Made, int Changed, int Deleted);

/// <summary>
/// Keeps an event's Bluesky posts in line with the event: one post for each date of an event with
/// Bluesky on, going a set time before the date starts, taken down when the event stops wanting it
/// (calendar design, Bluesky step).
/// </summary>
/// <remarks>
/// <para>
/// <strong>The posts are ordinary posts.</strong> Each date is a <see cref="Post"/> of kind
/// <see cref="PostKinds.EventDate"/> with a Bluesky destination, and <see cref="PostBlueskySender"/>
/// sends it: the one record key picked before the first try, the read-back after a call with no clear
/// answer, the hourly cap, the late rule, the Posting switch, Pause all posting and the rate limit
/// that stops the lane. This pass only decides what the posts should be and takes them down. A date is
/// known by its start (<see cref="Post.DateStartsAt"/>), so the database allows one post for it, a
/// restart cannot make a second, and a date moved to another time is a different date: the old post
/// is taken down and the new one made.
/// </para>
/// <para>
/// <strong>A change that alters what the post says</strong> (title, words, time, world, picture,
/// link) is found by comparing what the calendar wants now with the fingerprint kept on the post
/// (<see cref="BlueskyPostOptions.Fingerprint"/>). A post that was not sent yet is rewritten. One that
/// went out is deleted on Bluesky, which cannot edit, and made again under a new record key. A cancelled
/// date, a cancelled or deleted event, or Bluesky switched off on the event takes its posts down and
/// makes none. A post a person deleted or cancelled in Marketing stays that way until the event changes.
/// </para>
/// <para>
/// <strong>Nothing happens while the Bluesky Posting switch is off</strong>, Pause all posting is on
/// or the account has not passed Check: no post is made, rewritten or deleted. A rate limit from
/// Bluesky stops the deletes too, and a delete is never sent again for a limit (CLAUDE.md); one that
/// failed otherwise waits <see cref="PostRules.NotSentRetryAfter"/>. Only dates that have not started
/// are looked at: a post for a date under way or past stays as it is, and a date whose post time went
/// by is posted right away, as long as the date has not started: its send time is set to now, so the
/// sender's late rule does not refuse it.
/// </para>
/// <para>
/// <strong>An event with the announcement on</strong> (<see cref="CalendarEvent.BlueskyAnnounce"/>) has a
/// second post for its next date, of kind <see cref="PostKinds.Announced"/>, sent as soon as it is wanted.
/// A date whose reminder goes within <see cref="AnnounceGap"/> gets no announcement: the row is kept,
/// skipped, with <see cref="TooCloseError"/>. One already posted is never taken down for that.
/// </para>
/// <para>
/// <strong>A cancelled date that had a post out</strong> (the event, or the date on its own, before it
/// starts; an announcement or a reminder, with the announcement on or off) has its announcement and
/// reminder taken down, and then gets one short post of kind
/// <see cref="PostKinds.Cancelled"/>: what was cancelled, when it was to be, and the link. It is made
/// only once none of the date's other posts is still up, so the deletes come first. A date wanted again
/// has it taken down. An event deleted, or with Bluesky off, says nothing, and turning the announcement
/// off is not a cancel. A new
/// announcement or cancelled post waits for a later pass while the hour is nearly full
/// (<see cref="MostNewAnHour"/>).
/// </para>
/// <para>
/// Quick edits fold into one change: an event is looked at once it has gone <see cref="SettleFor"/>
/// without being saved.
/// </para>
/// </remarks>
public sealed class CalendarBlueskyPlanner
{
    public static readonly TimeSpan SettleFor = TimeSpan.FromSeconds(30);

    /// <summary>How many posts one pass takes down from Bluesky, at most: each is one call.</summary>
    public const int MostDeletesAPass = 3;

    private readonly ModbotContext _db;
    private readonly IModbotClock _clock;
    private readonly IFactWriter _facts;
    private readonly EventPartitionMaintainer _partitions;
    private readonly IBlueskyPostActions _bluesky;
    private readonly ILogger _log;

    public CalendarBlueskyPlanner(
        ModbotContext db,
        IModbotClock clock,
        IFactWriter facts,
        EventPartitionMaintainer partitions,
        IBlueskyPostActions bluesky,
        ILogger? log = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(partitions);
        ArgumentNullException.ThrowIfNull(bluesky);

        _db = db;
        _clock = clock;
        _facts = facts;
        _partitions = partitions;
        _bluesky = bluesky;
        _log = (log ?? Log.Logger).ForContext(LogArea.Name, LogArea.Sync);
    }

    /// <summary>
    /// A date with an announcement needs the event to start at least this long after the reminder would
    /// go (the reminder's own time when it goes at the start): a post made closer to the start than that
    /// would be read as the reminder's twin, so the row is kept as skipped instead.
    /// </summary>
    public static readonly TimeSpan AnnounceGap = TimeSpan.FromHours(3);

    /// <summary>
    /// A post is made this long before its send time. The sender still waits for the send time, so a post
    /// for the start itself is ready and goes on the minute, not up to a pass late.
    /// </summary>
    public static readonly TimeSpan MakeAhead = TimeSpan.FromMinutes(2);

    /// <summary>The words kept on an announcement that was skipped for being too near the start.</summary>
    public const string TooCloseError = "Too close to the start.";

    /// <summary>The kinds of post this pass keeps, each with at most one row for a date.</summary>
    private static readonly string[] Kinds = [PostKinds.EventDate, PostKinds.Announced, PostKinds.Cancelled];

    /// <summary>
    /// What a cancelled post is known by. It says nothing that can change but the date it is for, which
    /// is its key, so it is never edited: one that went out stays as it is until the date is wanted again.
    /// </summary>
    public const string CancelledFingerprint = "cancelled";

    /// <summary>
    /// A new announcement or cancelled post is made only while Bluesky posts sent in the last hour, plus
    /// those waiting that go out within the next hour, are fewer than this: Bluesky posts go out at
    /// <see cref="PostRules.PerSitePerHour"/> an hour, and this leaves the rest of them free for the
    /// reminders (which are never held back by it) and for posts made by hand.
    /// </summary>
    public const int MostNewAnHour = 7;

    /// <summary>What the calendar wants one date's post to be.</summary>
    /// <param name="Kind">Which of a date's posts it is: the reminder (<see cref="PostKinds.EventDate"/>) or the announcement.</param>
    /// <param name="Lead">The first line of its text, or null for none.</param>
    /// <param name="Immediate">Goes as soon as it is wanted, and not at a time before the start.</param>
    /// <param name="GapAt">When the date's reminder goes: what <see cref="AnnounceGap"/> is counted from.</param>
    /// <param name="Started">
    /// A reminder for the start of a date that began less than <see cref="PostRules.AtStartLateLimit"/> ago.
    /// It is never made; it is there so a post already waiting for that date is kept, and is skipped
    /// once the date is cancelled (no want then).
    /// </param>
    private sealed record Want(
        string Kind,
        DateTimeOffset StartsAt,
        string? Title,
        string Text,
        Guid? PictureId,
        DateTimeOffset SendAt,
        string Fingerprint,
        string TimeZone,
        IReadOnlyList<BlueskyPostPicture>? Pictures,
        IReadOnlyList<string>? WhoCanReply,
        bool QuotesOff,
        IReadOnlyList<string>? Languages,
        BlueskyPostVideo? Video = null,
        BlueskyPostGif? Gif = null,
        string? Lead = null,
        bool Immediate = false,
        DateTimeOffset? GapAt = null,
        bool Started = false)
    {
        public bool Due(DateTimeOffset now) => !Started && (Immediate || SendAt <= now + MakeAhead);

        /// <summary>How late the post for this want may go: the same question the sender asks of the post.</summary>
        private TimeSpan LateLimit => PostRules.LateLimitFor(Kind, SendAt, StartsAt);

        /// <summary>
        /// The send time the post is given: the date's own, or now when that went by longer ago than a
        /// post may be late (an event made or changed inside its own lead time), so it goes at once.
        /// </summary>
        public DateTimeOffset SendAtAt(DateTimeOffset now) => Immediate || SendAt < now - LateLimit ? now : SendAt;

        /// <summary>Whether <paramref name="post"/> already has a send time that gives this want.</summary>
        public bool Fits(Post post, DateTimeOffset now) => !Immediate && SendAt >= now - LateLimit
            ? post.SendAt == SendAt
            : post.SendAt >= now - LateLimit && post.SendAt <= now;

        /// <summary>An announcement for a date whose reminder goes within <see cref="AnnounceGap"/>.</summary>
        public bool TooClose(DateTimeOffset now) => Kind == PostKinds.Announced && GapAt is { } gap && gap <= now + AnnounceGap;
    }

    public async Task<CalendarBlueskyPass> RunOnceAsync(CancellationToken ct = default)
    {
        var settings = await _db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct).ConfigureAwait(false);
        if (settings is null)
            return new CalendarBlueskyPass(0, 0, 0);

        var sites = new PostSites(
            settings.PostsPaused,
            DiscordOn: false,
            DiscordSetUp: false,
            VRChatOn: false,
            VRChatSetUp: false,
            settings.BlueskyPostingOn,
            PostSites.BlueskyReady(settings));

        if (sites.HoldFor(PostNetworks.Bluesky) is not null || string.IsNullOrWhiteSpace(settings.BlueskyDid))
            return new CalendarBlueskyPass(0, 0, 0);

        var now = _clock.UtcNow;
        var run = new Run(settings.BlueskyDid.Trim(), now, settings.BlueskyStoppedUntil is { } until && now < until, ct);

        // Dates that have not started, and those that started within the late limit of a post sent at the
        // start: one of those may still be waiting, and is skipped when the date is cancelled. A post
        // sent for a date that has started is left as it is.
        var posts = await _db.Posts.Include(p => p.Destinations)
            .Where(p => Kinds.Contains(p.Kind) && p.EventId != null && p.DateStartsAt > now - PostRules.AtStartLateLimit)
            .ToListAsync(ct).ConfigureAwait(false);

        var wanting = await _db.CalendarEvents.AsNoTracking()
            .Where(e => e.PublishToBluesky
                && e.DeletedAt == null
                && (e.State == CalendarEventStates.Scheduled || e.State == CalendarEventStates.Open))
            .Select(e => e.Id)
            .ToListAsync(ct).ConfigureAwait(false);

        var ids = wanting.Union(posts.Select(p => p.EventId!.Value)).ToList();
        if (ids.Count == 0)
            return new CalendarBlueskyPass(0, 0, 0);

        var events = await _db.CalendarEvents.AsNoTracking()
            .Include(e => e.Categories)
            .Where(e => ids.Contains(e.Id))
            .ToListAsync(ct).ConfigureAwait(false);

        var names = await CalendarEndpoints.FeedWorldNamesAsync(_db, events, ct).ConfigureAwait(false);
        await CalendarAutoLinks.ResolveAsync(_db, settings, events, ct).ConfigureAwait(false);

        foreach (var calendarEvent in events)
        {
            // Settling: a saved event is looked at once it has been left alone for a while.
            if (now - calendarEvent.UpdatedAt < SettleFor)
                continue;

            var mine = posts.Where(p => p.EventId == calendarEvent.Id).ToList();

            // A date that has its announcement keeps it, however far off the date is.
            var announced = mine
                .Where(p => p.Kind == PostKinds.Announced && p.DateStartsAt is not null)
                .Select(p => p.DateStartsAt!.Value)
                .ToList();

            var wants = WantsOf(calendarEvent, names, settings.BlueskyPostTags, now, announced);

            try
            {
                await ReconcileAsync(run, calendarEvent, mine, wants).ConfigureAwait(false);
            }
            catch (DbUpdateException ex)
            {
                // Somebody wrote a post since it was read, or the date already has its post. What this
                // pass holds is stale; the next one reads it again.
                _db.ChangeTracker.Clear();
                _log.Warning(ex, "A Bluesky post for event {EventId} was changed under the calendar; it will be looked at again", calendarEvent.Id);
                break;
            }
        }

        return new CalendarBlueskyPass(run.Made, run.Changed, run.Deleted);
    }

    // ── What the calendar wants ──────────────────────────────────────────────────────────

    /// <summary>
    /// The posts the event wants, by their kind and the start of their date: a reminder for every date
    /// that has not started and starts within the longest "post it before" there is (and, for a reminder
    /// sent at the start, one that began within the late limit, which is kept and never made), and an announcement
    /// for the next date and for each date that already has one. Nothing when Bluesky is off on the
    /// event or the event is no longer scheduled.
    /// </summary>
    /// <param name="announced">The starts of the dates that already have an announcement post.</param>
    private static Dictionary<(string Kind, DateTimeOffset StartsAt), Want> WantsOf(
        CalendarEvent calendarEvent, IReadOnlyDictionary<string, string> worldNames, string? everyPostTags, DateTimeOffset now,
        IReadOnlyCollection<DateTimeOffset> announced)
    {
        var wants = new Dictionary<(string Kind, DateTimeOffset StartsAt), Want>();

        if (!calendarEvent.PublishToBluesky
            || calendarEvent.DeletedAt is not null
            || !CalendarEventStates.IsLive(calendarEvent.State))
        {
            return wants;
        }

        var tags = CalendarBlueskyText.TagsOf(calendarEvent, everyPostTags);
        var horizon = now + TimeSpan.FromMinutes(CalendarBlueskyText.BeforeChoices.Max()) + TimeSpan.FromTicks(1);

        // Looked at from the late limit ago, not from now: Between leaves out a date whose end has gone by,
        // and a short date (under 15 minutes, or none at all) can end before its reminder for the start is
        // sent. That post would then have no want and be turned off unsent.
        foreach (var occurrence in CalendarRepeat.Between(calendarEvent, now - PostRules.AtStartLateLimit, horizon))
        {
            var before = CalendarDateValues.OnDate(calendarEvent, occurrence).BlueskyPostBeforeMinutes;

            // A date that has started keeps a reminder sent at the start while it is within the late
            // limit, and none other.
            var started = occurrence.StartsAt <= now;
            if (started && (before != 0 || occurrence.StartsAt <= now - PostRules.AtStartLateLimit))
                continue;

            // The reminder goes at its own time before the start, under the lead its choice gives.
            wants[(PostKinds.EventDate, occurrence.StartsAt)] = WantFor(
                calendarEvent, occurrence, worldNames, tags, PostKinds.EventDate, CalendarBlueskyText.ReminderLeadFor(before),
                CalendarBlueskyText.SendAt(calendarEvent, occurrence), immediate: false, gapAt: null, started);
        }

        if (calendarEvent.BlueskyAnnounce)
        {
            // The next date, once the one running has ended; and the dates that were announced already,
            // or they would be taken down as not wanted while they are far off.
            var dates = new List<CalendarOccurrence>();
            if (CalendarRepeat.Next(calendarEvent, now) is { } next)
                dates.Add(next);

            dates.AddRange(announced.Select(start => CalendarRepeat.StartingAt(calendarEvent, start)).OfType<CalendarOccurrence>());

            foreach (var occurrence in dates.Where(o => o.StartsAt > now))
            {
                wants[(PostKinds.Announced, occurrence.StartsAt)] = WantFor(
                    calendarEvent, occurrence, worldNames, tags, PostKinds.Announced, CalendarBlueskyText.AnnounceLead,
                    now, immediate: true, gapAt: CalendarBlueskyText.SendAt(calendarEvent, occurrence));
            }
        }

        return wants;
    }

    /// <summary>What the calendar wants the post of <paramref name="kind"/> for one date to be.</summary>
    private static Want WantFor(
        CalendarEvent calendarEvent, CalendarOccurrence occurrence, IReadOnlyDictionary<string, string> worldNames,
        IReadOnlyList<string> tags, string kind, string? lead, DateTimeOffset sendAt, bool immediate, DateTimeOffset? gapAt,
        bool started = false)
    {
        // The event as it is on this date: its own values when it has some, else the series itself.
        var onDate = CalendarDateValues.OnDate(calendarEvent, occurrence);

        // A cancelled post has no world, tags, pictures, video or GIF: only what was cancelled and when.
        var cancelled = kind == PostKinds.Cancelled;

        var world = !cancelled && onDate.WorldListId is null && onDate.WorldId is { } id
            ? worldNames.GetValueOrDefault(id)
            : null;

        var text = CalendarBlueskyText.For(calendarEvent, occurrence, world, tags, lead);

        // A reminder is known by its words without the lead, as it was before the lead existed: one
        // already posted is then not taken down and posted again only for the line added to it.
        var fingerprintText = kind == PostKinds.EventDate && lead is not null
            ? CalendarBlueskyText.For(calendarEvent, occurrence, world, tags)
            : text;

        var title = CalendarBlueskyText.TitleOf(calendarEvent, occurrence);

        // The event's own list of pictures, or the cover alone when it has none.
        var pictures = cancelled ? null : CalendarBlueskyText.PicturesOf(onDate, title);
        var picture = cancelled ? null : pictures is null ? onDate.CoverPictureId : pictures.FirstOrDefault()?.PictureId;

        // With a video the post has no pictures and not the cover: Bluesky allows none beside a video.
        var video = cancelled ? null : CalendarBlueskyText.VideoOf(onDate, title);
        if (video is not null)
        {
            pictures = null;
            picture = null;
        }

        // The same for a GIF, which goes out as a link card of its own.
        var gif = cancelled ? null : CalendarBlueskyText.GifOf(onDate, title);
        if (gif is not null)
        {
            pictures = null;
            picture = null;
        }

        // Who may reply, quote posts and languages: none chosen is the post as it always was.
        var whoCanReply = BlueskyPostGates.Normalize(onDate.BlueskyWhoCanReply);
        var quotesOff = onDate.BlueskyQuotesOff;
        var languages = BlueskyLanguages.Clean(onDate.BlueskyLanguages)?.Take(BlueskyLanguages.Most).ToList();

        return new Want(
            kind,
            occurrence.StartsAt,
            title,
            text,
            picture,
            sendAt,
            cancelled
                ? CancelledFingerprint
                : CalendarBlueskyText.Fingerprint(fingerprintText, picture, pictures, whoCanReply, quotesOff, languages, video, gif),
            calendarEvent.TimeZone,
            pictures,
            whoCanReply,
            quotesOff,
            languages,
            video,
            gif,
            lead,
            immediate,
            gapAt,
            started);
    }

    // ── Making the posts match ───────────────────────────────────────────────────────────

    private async Task ReconcileAsync(
        Run run, CalendarEvent calendarEvent, List<Post> posts, Dictionary<(string Kind, DateTimeOffset StartsAt), Want> wants)
    {
        // In passes, so the deletes come first: the reminders and announcements of a cancelled date are
        // taken down, and only once none of them is still up is the date's cancelled post wanted.
        await ApplyEachAsync(run, calendarEvent, posts.Where(p => p.Kind != PostKinds.Cancelled), wants).ConfigureAwait(false);

        foreach (var (key, cancelled) in CancelledWantsOf(calendarEvent, posts, run.Now))
            wants[key] = cancelled;

        await ApplyEachAsync(run, calendarEvent, posts.Where(p => p.Kind == PostKinds.Cancelled), wants).ConfigureAwait(false);

        // A date with no post yet gets one once it is due, and not before: the pass would otherwise
        // make a row for every date of a long series. A date whose time went by longer ago than a post
        // may be late (an event made or changed inside its own lead time) is posted now: it has not
        // started, so the post is still useful, and Write sets its send time to now.
        foreach (var want in wants.Values
            .Where(w => w.Due(run.Now))
            .OrderBy(w => w.SendAt))
        {
            // Too near the start for an announcement: the row is kept, skipped, so it is not made again
            // every pass, and it is not a post made. It neither counts toward the hour nor waits for it.
            var skipped = want.TooClose(run.Now);

            // A new announcement or cancelled post waits for a pass when the hour is nearly full.
            var counted = !skipped && want.Kind != PostKinds.EventDate;
            if (counted && await HourIsFullAsync(run).ConfigureAwait(false))
                continue;

            var post = new Post { Id = Guid.NewGuid(), CreatedAt = run.Now };
            var destination = new PostDestination { Id = Guid.NewGuid(), PostId = post.Id, Network = PostNetworks.Bluesky };
            post.Destinations.Add(destination);

            Write(run, calendarEvent, post, destination, want);

            if (skipped)
                SkipTooClose(run, post, destination);

            _db.Posts.Add(post);

            await _db.SaveChangesAsync(run.Ct).ConfigureAwait(false);
            if (!skipped)
                run.Made++;

            if (counted)
                run.InTheHour++;
        }
    }

    /// <summary>Applies what the calendar wants to each post, taking each one's want out of <paramref name="wants"/>.</summary>
    private async Task ApplyEachAsync(
        Run run, CalendarEvent calendarEvent, IEnumerable<Post> posts, Dictionary<(string Kind, DateTimeOffset StartsAt), Want> wants)
    {
        foreach (var post in posts)
        {
            var destination = post.Destinations.FirstOrDefault(d => d.Network == PostNetworks.Bluesky);
            if (destination is null || post.DateStartsAt is not { } date)
                continue;

            wants.Remove((post.Kind ?? string.Empty, date), out var want);
            await ApplyAsync(run, calendarEvent, post, destination, want).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Whether Bluesky posts sent in the last hour, plus those waiting that go out within the next hour
    /// (not drafts, not posts set for later), are already <see cref="MostNewAnHour"/>.
    /// Counted once a pass, and every post the pass makes after that is added to it.
    /// </summary>
    private async Task<bool> HourIsFullAsync(Run run)
    {
        if (run.InTheHour is null)
        {
            var hourAgo = run.Now - TimeSpan.FromHours(1);
            var inAnHour = run.Now + TimeSpan.FromHours(1);

            // The sender's own count (sent in the last hour), plus the ones it will send within the next
            // hour: waiting and scheduled. A draft, or a post set for weeks ahead, takes no place in the hour.
            run.InTheHour = await _db.PostDestinations.AsNoTracking()
                .Join(_db.Posts, d => d.PostId, p => p.Id, (d, p) => new { Destination = d, Post = p })
                .CountAsync(
                    x => x.Destination.Network == PostNetworks.Bluesky
                        && (x.Destination.SentAt != null && x.Destination.SentAt > hourAgo
                            || x.Destination.State == PostDestinationStates.Waiting
                                && x.Post.Status == PostStatuses.Scheduled
                                && x.Post.SendAt != null
                                && x.Post.SendAt <= inAnHour),
                    run.Ct)
                .ConfigureAwait(false);
        }

        return run.InTheHour >= MostNewAnHour;
    }

    /// <summary>
    /// The cancelled posts wanted now, by the start of the date they are for. A date that has not started
    /// and is cancelled (the event, or the date on its own) wants one when a post about it went out
    /// (its row has a posted time) and none of its announcement or reminder is still up: those are taken
    /// down first. The announcement being off makes no difference: a reminder that went out is enough.
    /// Nothing for an event that is deleted, or has Bluesky off: its posts are taken down and nothing is
    /// said in their place.
    /// </summary>
    private static IEnumerable<KeyValuePair<(string Kind, DateTimeOffset StartsAt), Want>> CancelledWantsOf(
        CalendarEvent calendarEvent, IReadOnlyCollection<Post> posts, DateTimeOffset now)
    {
        if (!calendarEvent.PublishToBluesky || calendarEvent.DeletedAt is not null)
            yield break;

        var eventCancelled = calendarEvent.State == CalendarEventStates.Cancelled;
        if (!eventCancelled && !calendarEvent.DateChanges.Any(c => c.Cancelled))
            yield break;

        var length = CalendarRepeat.LengthOf(calendarEvent);

        var dates = posts
            .Where(p => (p.Kind == PostKinds.EventDate || p.Kind == PostKinds.Announced) && p.DateStartsAt > now)
            .GroupBy(p => p.DateStartsAt!.Value);

        foreach (var date in dates)
        {
            // A post is known by the start it had when it was made. Only a start the date has now counts:
            // the rows a time move left behind (taken down, their posted time kept) are about a time
            // that is gone, and the date's own rows carry the time it is at now.
            bool Names(CalendarDateChange c) => (c.StartsAt ?? c.PlannedStartsAt) == date.Key;

            var cancelledChange = calendarEvent.DateChanges.FirstOrDefault(c => c.Cancelled && Names(c));
            if (cancelledChange is null && (!eventCancelled || CalendarRepeat.StartingAt(calendarEvent, date.Key) is null))
                continue;

            var destinations = date
                .Select(p => p.Destinations.FirstOrDefault(d => d.Network == PostNetworks.Bluesky))
                .OfType<PostDestination>()
                .ToList();

            if (!destinations.Any(d => d.PostedAt is not null) || destinations.Any(d => d.State == PostDestinationStates.Posted))
                continue;

            var change = cancelledChange ?? calendarEvent.DateChanges.FirstOrDefault(Names);
            var occurrence = new CalendarOccurrence(date.Key, date.Key + length, change?.PlannedStartsAt ?? date.Key, change);

            yield return new KeyValuePair<(string Kind, DateTimeOffset StartsAt), Want>(
                (PostKinds.Cancelled, date.Key),
                WantFor(
                    calendarEvent, occurrence, new Dictionary<string, string>(), [], PostKinds.Cancelled,
                    CalendarBlueskyText.CancelledLead, now, immediate: true, gapAt: null));
        }
    }

    private async Task ApplyAsync(
        Run run, CalendarEvent calendarEvent, Post post, PostDestination destination, Want? want)
    {
        var options = PostTexts.BlueskyOptionsOf(destination);

        // A date that has started: a post already made for it stays, and one not sent yet goes only
        // while the date still wants it (a reminder for the start that is still within its late limit).
        var unsent = destination.State == PostDestinationStates.Waiting
            || destination.State == PostDestinationStates.Failed && !destination.MayBeSent;

        if (post.DateStartsAt <= run.Now && !unsent)
            return;

        switch (destination.State)
        {
            case PostDestinationStates.Sending or PostDestinationStates.Checking:
                // On its way. Looked at again once the sender has an answer.
                return;

            case PostDestinationStates.Posted:
                await ApplyToPostedAsync(run, calendarEvent, post, destination, options, want).ConfigureAwait(false);
                return;

            case PostDestinationStates.Failed when destination.MayBeSent:
                // Bluesky may have it. A person presses Try again, which reads it back first.
                return;

            case PostDestinationStates.Waiting or PostDestinationStates.Failed:
                if (want is null)
                {
                    if (post.Status == PostStatuses.Scheduled)
                        await TurnOffAsync(run, post, destination, options).ConfigureAwait(false);

                    return;
                }

                // An announcement not sent yet whose date has come too near.
                if (want.TooClose(run.Now))
                {
                    Write(run, calendarEvent, post, destination, want);
                    SkipTooClose(run, post, destination);
                    await _db.SaveChangesAsync(run.Ct).ConfigureAwait(false);
                    run.Changed++;
                    return;
                }

                // Rewritten while it waits; a failed one only when the event has changed since.
                if (destination.State == PostDestinationStates.Failed && options.Fingerprint == want.Fingerprint)
                    return;

                if (post.Status != PostStatuses.Scheduled
                    || options.Fingerprint != want.Fingerprint
                    || !want.Fits(post, run.Now)
                    || destination.State != PostDestinationStates.Waiting)
                {
                    Write(run, calendarEvent, post, destination, want);
                    await _db.SaveChangesAsync(run.Ct).ConfigureAwait(false);
                    run.Changed++;
                }

                return;

            default:
                // Removed or Skipped: by this pass, or by a person in Marketing. Made again only when the
                // event now wants something other than what the person turned away, or when an
                // announcement skipped for being too near the start no longer is.
                if (want is null || want.TooClose(run.Now))
                    return;

                if (options.Fingerprint != want.Fingerprint || destination.Error == TooCloseError)
                {
                    Write(run, calendarEvent, post, destination, want);
                    await _db.SaveChangesAsync(run.Ct).ConfigureAwait(false);
                    run.Changed++;
                }

                return;
        }
    }

    private async Task ApplyToPostedAsync(
        Run run, CalendarEvent calendarEvent, Post post, PostDestination destination, BlueskyPostOptions options, Want? want)
    {
        if (want is not null && options.Fingerprint == want.Fingerprint)
            return;

        // Taken down: Bluesky cannot edit. Not while Bluesky limits Modbot, not more than a few a pass,
        // and not before a failed try is due again.
        if (run.Stopped || run.Deleted >= MostDeletesAPass || destination.CheckAt is { } notBefore && notBefore > run.Now)
            return;

        var key = destination.ClientKey is { Length: > 0 } own
            ? own
            : destination.ExternalId?.Split('/').LastOrDefault() ?? string.Empty;

        if (key.Length == 0)
            return;

        run.Deleted++;
        var outcome = await _bluesky.DeleteAsync(destination.Target, key, options.HasGates, run.Ct).ConfigureAwait(false);

        if (!outcome.Done)
        {
            // A limit has stopped the lane and is not tried again; any other failure waits a while. Either
            // way no more calls are made this pass.
            run.Stopped = true;
            destination.Error = outcome.Error is { Length: > 1024 } tooLong ? tooLong[..1024] : outcome.Error;
            destination.ErrorAt = run.Now;
            destination.CheckAt = run.Now + PostRules.NotSentRetryAfter;
            await _db.SaveChangesAsync(run.Ct).ConfigureAwait(false);

            _log.Warning("A Bluesky post for event {EventId} could not be taken down: {Error}", calendarEvent.Id, outcome.Error);
            return;
        }

        var link = destination.Link;

        destination.State = PostDestinationStates.Removed;
        destination.CheckAt = null;
        destination.Error = null;
        destination.ErrorAt = null;
        destination.UpdatedAt = run.Now;
        destination.Options = PostTexts.WriteBlueskyOptions(options with { Cid = null, Fingerprint = string.Empty });
        post.UpdatedAt = run.Now;
        post.Version++;

        // Wanted still, with other words: the new post goes out under a new key.
        if (want is not null)
            Write(run, calendarEvent, post, destination, want);

        await _db.SaveChangesAsync(run.Ct).ConfigureAwait(false);
        run.Changed++;

        await WriteFactAsync(post, run.Now, new JsonObject
        {
            ["title"] = post.Title,
            ["network"] = PostNetworks.Bluesky,
            ["by"] = null,
            ["link"] = link,
            ["automatic"] = true,
            ["eventId"] = calendarEvent.Id.ToString(),
            ["reason"] = want is null ? "The event no longer has this post." : "The event changed.",
        }).ConfigureAwait(false);
    }

    /// <summary>A post not sent yet that the event no longer wants: skipped, and remembered as not wanted.</summary>
    private async Task TurnOffAsync(Run run, Post post, PostDestination destination, BlueskyPostOptions options)
    {
        PostChanges.Cancel(post, run.Now);
        destination.State = PostDestinationStates.Skipped;
        destination.UpdatedAt = run.Now;
        destination.Options = PostTexts.WriteBlueskyOptions(options with { Fingerprint = string.Empty });

        await _db.SaveChangesAsync(run.Ct).ConfigureAwait(false);
        run.Changed++;
    }

    /// <summary>
    /// Turns a post just written into one skipped for being too near the start. Its fingerprint stays,
    /// so it is looked at again only when the event changes or the date is no longer too near.
    /// </summary>
    private static void SkipTooClose(Run run, Post post, PostDestination destination)
    {
        PostChanges.Cancel(post, run.Now);
        destination.Error = TooCloseError;
        destination.ErrorAt = run.Now;
    }

    /// <summary>
    /// Sets the post and its destination to the words the calendar wants and makes it ready to go.
    /// A destination that held a post once, or failed, starts again under a new record key.
    /// </summary>
    private static void Write(Run run, CalendarEvent calendarEvent, Post post, PostDestination destination, Want want)
    {
        post.Kind = want.Kind;
        post.EventId = calendarEvent.Id;
        post.DateStartsAt = want.StartsAt;
        post.Title = want.Title;
        post.Text = want.Text;
        post.PictureId = want.PictureId;
        post.TimeZone = want.TimeZone;
        post.Status = PostStatuses.Scheduled;
        post.SendAt = want.SendAtAt(run.Now);
        post.CancelledAt = null;
        post.UpdatedAt = run.Now;
        post.Version++;

        destination.Target = run.Did;
        destination.TitleOverride = null;
        destination.TextOverride = want.Text;
        destination.SitePictureId = want.PictureId;
        destination.Options = PostTexts.WriteBlueskyOptions(new BlueskyPostOptions(
            want.PictureId, null, false, want.Fingerprint, want.Pictures, want.WhoCanReply, want.QuotesOff, want.Languages,
            Video: want.Video, Gif: want.Gif));

        if (destination.State != PostDestinationStates.Waiting || destination.ClientKey is null)
        {
            destination.State = PostDestinationStates.Waiting;
            destination.ClientKey = null;
            destination.ExternalId = null;
            destination.Link = null;
            destination.SentTitle = null;
            destination.SentText = null;
            destination.SentAt = null;
            destination.PostedAt = null;
            destination.MayBeSent = false;
            destination.SendIfMissing = false;
            destination.CheckAt = null;
            destination.Error = null;
            destination.ErrorAt = null;
            destination.MissingPermission = null;
        }

        destination.UpdatedAt = run.Now;
    }

    private async Task WriteFactAsync(Post post, DateTimeOffset now, JsonObject data)
    {
        await _partitions.EnsureForAsync(now, default).ConfigureAwait(false);
        await _facts.WriteAsync(
            new FactRecord
            {
                Type = FactType.PostRemoved,
                OccurredAt = now,
                SubjectPlatform = FactPlatform.Modbot,
                SubjectId = post.Id.ToString(),
                Source = FactSource.Modbot,
                Data = data,
            },
            default).ConfigureAwait(false);
    }

    private sealed class Run(string did, DateTimeOffset now, bool stopped, CancellationToken ct)
    {
        public string Did { get; } = did;

        public DateTimeOffset Now { get; } = now;

        /// <summary>Bluesky is limiting Modbot: nothing more is asked of it this pass.</summary>
        public bool Stopped { get; set; } = stopped;

        public CancellationToken Ct { get; } = ct;

        public int Made { get; set; }

        public int Changed { get; set; }

        public int Deleted { get; set; }

        /// <summary>Bluesky posts sent in the last hour plus those waiting, counted the first time it is needed in a pass.</summary>
        public int? InTheHour { get; set; }
    }
}
