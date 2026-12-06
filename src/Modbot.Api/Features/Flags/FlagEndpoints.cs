using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Modbot.AI.Moderation;
using Modbot.Analytics.Facts;
using Modbot.Analytics.Reviews;
using Modbot.Api.Auth;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.Core.Time;
using Modbot.Moderation;

namespace Modbot.Api.Features.Flags;

/// <param name="SubjectPlatform"><c>vrchat</c> or <c>discord</c>.</param>
/// <param name="RuleVersion">The rule version that flagged (AI moderation design §14).</param>
/// <param name="RuleText">
/// The rule as it read at that version — the terms, or what to catch. Null when the version is not
/// recorded, which is every flag from before rule versions existed.
/// </param>
/// <param name="Trial">The rule was in its trial, so nothing was done.</param>
/// <param name="WouldDeleteMessage">What the rule would have done, during a trial or while paused.</param>
/// <param name="Exempt">
/// The person is one the rule never acts on -- on Modbot's team, or holding a role the rule spares -- so
/// it flagged and nothing was or would have been done.
/// </param>
/// <param name="Language">The checked text's language as an ISO 639-3 code, or null.</param>
/// <param name="LanguageLabel">That language in words, or "Unknown".</param>
/// <param name="Picture">Which picture matched, or null when the words did.</param>
/// <param name="Context">The messages the model was given to understand this one, oldest first.</param>
/// <param name="Earlier">The flagged message's texts before each edit, oldest first. Set on the list only.</param>
/// <param name="ReviewId">The review opened for this flag, or null.</param>
/// <param name="GroupBanned">The rule banned the person from the managed VRChat group (AutoMod design §5).</param>
/// <param name="GroupRemoved">The rule removed the person from the managed VRChat group.</param>
/// <param name="AiOpinion"><c>keep</c> or <c>dismiss</c>, when a moderator asked the AI (AutoMod design §6.3). Advice only.</param>
/// <param name="AiProposedAction">What the AI proposed a moderator might do, when that tool is on. Never carried out by Modbot.</param>
public sealed record FlagView(
    Guid Id,
    DateTimeOffset FlaggedAt,
    string RuleKind,
    Guid RuleId,
    string RuleName,
    string Term,
    string Target,
    string SubjectPlatform,
    string SubjectId,
    string? SubjectName,
    string? ChannelId,
    string? MessageId,
    string Matched,
    string? Reason,
    bool MessageDeleted,
    int? TimedOutMinutes,
    string State,
    DateTimeOffset? DismissedAt,
    string? DismissedBy,
    int RuleVersion = 0,
    string? RuleText = null,
    bool Trial = false,
    bool WouldDeleteMessage = false,
    int? WouldTimeOutMinutes = null,
    // The AI call that produced it, in the call log. Null for a term list, which makes no call.
    Guid? CallId = null,
    string? Language = null,
    string LanguageLabel = LanguageNames.UnknownLabel,
    string? Picture = null,
    string? PictureUrl = null,
    IReadOnlyList<FlagContextMessage>? Context = null,
    Guid? ReviewId = null,
    DateTimeOffset? ConfirmedAt = null,
    string? ConfirmedBy = null,
    bool GroupBanned = false,
    bool GroupRemoved = false,
    bool WouldGroupBan = false,
    bool WouldGroupRemove = false,
    string? AiOpinion = null,
    string? AiOpinionReason = null,
    string? AiProposedAction = null,
    DateTimeOffset? AiOpinionAt = null,
    Guid? AiOpinionCallId = null,
    bool Exempt = false,
    IReadOnlyList<EarlierMessageText>? Earlier = null);

/// <summary>One message the model was shown alongside the flagged one (AI moderation design §16).</summary>
/// <param name="Earlier">The texts before each edit, oldest first. Empty when it was never edited.</param>
public sealed record FlagContextMessage(string MessageId, string Author, string Text, IReadOnlyList<EarlierMessageText> Earlier);

/// <param name="Languages">Every language these flags are in, with how many of each.</param>
/// <param name="AiOpinionAvailable">
/// Whether the Ask AI button does anything: AI is on and the opinion tool is switched on under
/// Settings → AutoMod (AutoMod design §6).
/// </param>
public sealed record FlagList(
    IReadOnlyList<FlagView> Flags,
    int Open,
    IReadOnlyList<FlagLanguageCount> Languages,
    bool AiOpinionAvailable = false);

/// <param name="Language">The ISO 639-3 code, or null for flags whose language could not be told.</param>
public sealed record FlagLanguageCount(string? Language, string Label, int Flags);

/// <param name="Open">Every open flag, in any language. The same number as <see cref="FlagList.Open"/>.</param>
public sealed record OpenFlagCount(int Open);

/// <summary>
/// What AutoMod rules flagged, dismissing a flag, and asking the AI what it thinks (AI moderation
/// design §5; AutoMod design §6.3).
/// </summary>
/// <remarks>
/// Reading needs <c>ViewProfile</c>, because a flag is a note about a person (M8 §4.1). Dismissing
/// needs <c>ReviewTickets</c>, the permission for closing a question about somebody. A dismissal
/// suppresses that rule and term for that person from then on, so it is recorded as a fact naming
/// who dismissed it.
/// </remarks>
public static class FlagEndpoints
{
    public const int PageSize = 200;

    public static IEndpointRouteBuilder MapModerationFlags(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup("/api/moderation-flags").WithTags("Moderation");

        group.MapGet("", async (
                [FromQuery] string? state,
                [FromQuery] string? language,
                [FromQuery] string? vrchat,
                [FromQuery] string? discord,
                [FromServices] ModbotContext db,
                CancellationToken ct) =>
            {
                var wanted = state switch
                {
                    "dismissed" => ModerationFlagState.Dismissed,
                    "confirmed" => ModerationFlagState.Confirmed,
                    _ => ModerationFlagState.Open,
                };

                // One person's flags, for their popup: either or both of their accounts. Everything
                // below, the open count and the language counts included, is then about them alone,
                // so the popup's number and its list cannot disagree.
                var vrchatId = string.IsNullOrWhiteSpace(vrchat) ? null : vrchat.Trim();
                var discordId = string.IsNullOrWhiteSpace(discord) ? null : discord.Trim();

                var scope = db.ModerationFlags.AsNoTracking();
                if (vrchatId is not null || discordId is not null)
                    scope = scope.Where(f =>
                        (vrchatId != null && f.SubjectPlatform == FactPlatform.VRChat && f.SubjectId == vrchatId)
                        || (discordId != null && f.SubjectPlatform == FactPlatform.Discord && f.SubjectId == discordId));

                var query = scope.Where(f => f.State == wanted);

                // "unknown" is a language on this page: a flag whose language could not be told is
                // exactly the kind a moderator wants to pick out.
                var wantedLanguage = string.IsNullOrWhiteSpace(language) ? null : language.Trim();
                if (wantedLanguage is UnknownLanguage)
                    query = query.Where(f => f.Language == null);
                else if (wantedLanguage is not null)
                    query = query.Where(f => f.Language == wantedLanguage);

                var flags = await query
                    .OrderByDescending(f => wanted == ModerationFlagState.Open ? f.FlaggedAt : (f.DismissedAt ?? f.ConfirmedAt))
                    .Take(PageSize)
                    .ToListAsync(ct);

                var open = await scope.CountAsync(f => f.State == ModerationFlagState.Open, ct);
                var text = await RuleTextAsync(db, flags, ct);
                var context = await ContextAsync(db, flags, ct);
                var earlier = await db.EarlierTextsAsync(
                    [.. flags.Select(f => f.MessageId).OfType<string>().Distinct(StringComparer.Ordinal)], ct);

                // Counted over every flag in this state, not only the page, so the filter offers a
                // language the page in front of you happens not to show.
                var counts = await scope
                    .Where(f => f.State == wanted)
                    .GroupBy(f => f.Language)
                    .Select(g => new { Language = g.Key, Flags = g.Count() })
                    .ToListAsync(ct);

                var tools = await AiToolsAsync(db, ct);

                return Results.Ok(new FlagList(
                    [.. flags.Select(f => View(f, text, context, earlier))],
                    open,
                    [.. counts
                        .OrderByDescending(c => c.Flags)
                        .Select(c => new FlagLanguageCount(c.Language, LanguageNames.Label(c.Language), c.Flags))],
                    tools.Opinion));
            })
            .WithName("ListModerationFlags")
            .WithSummary("List flags")
            .WithDescription(
                "The newest flags: open, dismissed or confirmed, and filtered by language. Given `vrchat`, "
                + "`discord` or both, only that person's flags, and the open count is theirs. Returns at "
                + "most 200 flags, newest first.")
            .Produces<FlagList>()
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ViewProfile);

        // The number beside Flags in the sidebar. The list above carries it too, but the sidebar
        // asks on every page change and live flag event, and reading up to a page of flags with
        // their rule text and context each time to use one number from it is waste. Same count,
        // same permission.
        group.MapGet("/open-count", async (
                [FromServices] ModbotContext db,
                CancellationToken ct) =>
                Results.Ok(new OpenFlagCount(
                    await db.ModerationFlags.AsNoTracking().CountAsync(f => f.State == ModerationFlagState.Open, ct))))
            .RequiresFlag(ModbotPermissions.ViewProfile)
            .WithName("CountOpenModerationFlags")
            .WithSummary("Count open flags")
            .WithDescription("How many flags are open, in any language -- the number on the nav badge.")
            .Produces<OpenFlagCount>()
            .Produces(StatusCodes.Status403Forbidden);

        group.MapPost("/{id:guid}/dismiss", async (
                HttpContext http,
                [FromRoute] Guid id,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                [FromServices] IFactWriter facts,
                [FromServices] EventPartitionMaintainer partitions,
                CancellationToken ct) =>
            {
                if (ModbotAuth.UserIdOf(http.User) is not { } userId)
                    return Results.Forbid();

                var flag = await db.ModerationFlags.FirstOrDefaultAsync(f => f.Id == id, ct);
                if (flag is null)
                    return Results.NotFound(new { error = "No such flag." });
                if (flag.State != ModerationFlagState.Open)
                    return Results.Conflict(new { error = "This flag is already closed." });

                var username = http.User.Identity?.Name ?? string.Empty;
                var now = clock.UtcNow;

                await partitions.EnsureForAsync(now, ct);
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                await FlagDecisions.DismissAsync(facts, flag, userId, username, now, ct);
                await db.SaveChangesAsync(ct);

                await transaction.CommitAsync(ct);

                return Results.Ok(View(flag, await RuleTextAsync(db, [flag], ct)));
            })
            .WithName("DismissModerationFlag")
            .WithSummary("Dismiss flag")
            .WithDescription("Dismiss a flag. The same rule and term never flags this person again.")
            .Produces<FlagView>()
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ReviewTickets);

        group.MapPost("/{id:guid}/review", async (
                [FromRoute] Guid id,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                [FromServices] ReviewFacts facts,
                CancellationToken ct) =>
            {
                var flag = await db.ModerationFlags.FirstOrDefaultAsync(f => f.Id == id, ct);
                if (flag is null)
                    return Results.NotFound(new { error = "No such flag." });
                if (flag.State != ModerationFlagState.Open)
                    return Results.Conflict(new { error = "This flag is already closed." });
                if (flag.ReviewId is not null)
                    return Results.Conflict(new { error = "This flag already has a review." });

                var now = clock.UtcNow;
                var review = FlagReviews.For(flag, now);

                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                db.Reviews.Add(review);
                flag.ReviewId = review.Id;
                await db.SaveChangesAsync(ct);

                await facts.OpenedAsync(review, ct);
                await transaction.CommitAsync(ct);

                return Results.Ok(View(flag, await RuleTextAsync(db, [flag], ct)));
            })
            .WithName("OpenModerationFlagReview")
            .WithSummary("Open flag review")
            .WithDescription(
                "Open a review for a flag, so the team's review flow decides it. "
                + "Closing that review as wrong dismisses the flag; closing it as right confirms it. "
                + "Both feed the rule's counts on Settings → AutoMod.")
            .Produces<FlagView>()
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ReviewTickets);

        group.MapPost("/{id:guid}/ai-opinion", async (
                HttpContext http,
                [FromRoute] Guid id,
                [FromServices] ModbotContext db,
                [FromServices] IModbotClock clock,
                [FromServices] FlagReviewer? reviewer,
                CancellationToken ct) =>
            {
                var flag = await db.ModerationFlags.FirstOrDefaultAsync(f => f.Id == id, ct);
                if (flag is null)
                    return Results.NotFound(new { error = "No such flag." });

                // The tool switches are checked here, before anything is built to send: a
                // switched-off tool is never called (AutoMod design §6).
                var tools = await AiToolsAsync(db, ct);
                if (reviewer is null || !tools.AiOn)
                    return Results.Conflict(new { error = NoAiRuleChecker.Reason });
                if (!tools.Opinion)
                    return Results.Conflict(new { error = "The AI opinion tool is switched off in AutoMod." });

                var result = await reviewer.ReviewAsync(
                    flag, tools.Proposals, ModbotAuth.UserIdOf(http.User), ModbotAuth.UsernameOf(http.User), ct);

                if (result.Opinion is not { } opinion)
                    return Results.Conflict(new { error = result.Problem ?? "The model did not answer." });

                var now = clock.UtcNow;
                flag.AiOpinion = opinion.Verdict;
                flag.AiOpinionReason = opinion.Why;
                flag.AiProposedAction = opinion.ProposedAction;
                flag.AiOpinionAt = now;
                flag.AiOpinionCallId = opinion.CallId;

                // The review, when there is one, shows the opinion beside the flag's evidence so
                // the person closing it reads both in one place.
                if (flag.ReviewId is { } reviewId
                    && await db.Reviews.FirstOrDefaultAsync(r => r.Id == reviewId, ct) is { } review)
                {
                    review.Evidence = FlagReviews.WithOpinion(review.Evidence, opinion.Verdict, opinion.Why, opinion.ProposedAction, now);
                }

                await db.SaveChangesAsync(ct);

                return Results.Ok(View(flag, await RuleTextAsync(db, [flag], ct)));
            })
            .WithName("AskAiAboutModerationFlag")
            .WithSummary("Ask AI about flag")
            .WithDescription(
                "Advice only: the answer goes on the flag and on its review, and nothing is done with "
                + "it. Needs AI on and the opinion tool switched on under Settings → AutoMod; the "
                + "proposed action comes only when that tool is on too.")
            .Produces<FlagView>()
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status403Forbidden)
            .RequiresFlag(ModbotPermissions.ReviewTickets);

        return app;
    }

    /// <summary>Which of the AI's flag tools the group has on, and whether AI is on at all.</summary>
    private sealed record AiTools(bool AiOn, bool Opinion, bool Proposals);

    private static async Task<AiTools> AiToolsAsync(ModbotContext db, CancellationToken ct)
    {
        var row = await db.Settings.AsNoTracking().Where(s => s.Id == 1)
            .Select(s => new { s.AiEnabled, s.AutoModAiTools })
            .FirstOrDefaultAsync(ct);

        if (row is null)
            return new AiTools(false, false, false);

        var switches = AutoModAiTools.Parse(row.AutoModAiTools);

        return new AiTools(
            row.AiEnabled,
            row.AiEnabled && AutoModAiTools.IsOn(switches, AutoModAiTools.ReviewFlag),
            row.AiEnabled && AutoModAiTools.IsOn(switches, AutoModAiTools.ProposeAction));
    }

    /// <summary>What the Flags page filter calls a flag whose language could not be told.</summary>
    public const string UnknownLanguage = "unknown";

    /// <summary>
    /// The context messages each flag's check sent, keyed by message id (AI moderation design §16).
    /// </summary>
    /// <remarks>
    /// Read now rather than copied onto the flag, because the message rows are already kept and a
    /// second copy of somebody's words is a second thing to delete when they ask.
    /// </remarks>
    private static async Task<Dictionary<string, FlagContextMessage>> ContextAsync(
        ModbotContext db, IReadOnlyList<ModerationFlag> flags, CancellationToken ct)
    {
        var ids = flags.SelectMany(f => ContextIds(f.ContextMessageIds)).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0)
            return [];

        var rows = await db.DiscordMessages.AsNoTracking()
            .Where(m => ids.Contains(m.MessageId))
            .Select(m => new { m.MessageId, m.AuthorName, m.Text, Edited = m.EditedAt != null })
            .ToListAsync(ct);

        var earlier = await db.EarlierTextsAsync([.. rows.Where(r => r.Edited).Select(r => r.MessageId)], ct);

        return rows.ToDictionary(
            r => r.MessageId,
            r => new FlagContextMessage(r.MessageId, r.AuthorName, r.Text, earlier.GetValueOrDefault(r.MessageId) ?? []),
            StringComparer.Ordinal);
    }

    private static IReadOnlyList<string> ContextIds(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// The rule text each flag's version read, keyed by rule and version (AI moderation design §14).
    /// </summary>
    /// <remarks>
    /// Read from the version rows rather than from the rule, because the rule may have been changed
    /// or deleted since. A flag that says "matched by this rule" and shows today's rule is a flag
    /// that misrepresents itself.
    /// </remarks>
    private static async Task<Dictionary<(Guid, int), string>> RuleTextAsync(
        ModbotContext db, IReadOnlyList<ModerationFlag> flags, CancellationToken ct)
    {
        var ids = flags.Where(f => f.RuleVersion > 0).Select(f => f.RuleId).Distinct().ToList();
        if (ids.Count == 0)
            return [];

        var versions = flags.Where(f => f.RuleVersion > 0).Select(f => f.RuleVersion).Distinct().ToList();

        var rows = await db.ModerationRuleVersions.AsNoTracking()
            .Where(v => ids.Contains(v.RuleId) && versions.Contains(v.Version))
            .Select(v => new { v.RuleId, v.Version, v.Text })
            .ToListAsync(ct);

        var text = new Dictionary<(Guid, int), string>();
        foreach (var row in rows)
            text[(row.RuleId, row.Version)] = row.Text;

        return text;
    }

    private static FlagView View(
        ModerationFlag f,
        IReadOnlyDictionary<(Guid, int), string>? ruleText = null,
        IReadOnlyDictionary<string, FlagContextMessage>? context = null,
        IReadOnlyDictionary<string, IReadOnlyList<EarlierMessageText>>? earlier = null) => new(
        f.Id,
        f.FlaggedAt,
        f.RuleKind,
        f.RuleId,
        f.RuleName,
        f.Term,
        f.Target,
        f.SubjectPlatform switch
        {
            FactPlatform.Discord => "discord",
            FactPlatform.VRChat => "vrchat",
            _ => "modbot",
        },
        f.SubjectId,
        f.SubjectName,
        f.ChannelId,
        f.MessageId,
        f.Matched,
        f.Reason,
        f.MessageDeleted,
        f.TimedOutMinutes,
        f.State switch
        {
            ModerationFlagState.Dismissed => "dismissed",
            ModerationFlagState.Confirmed => "confirmed",
            _ => "open",
        },
        f.DismissedAt,
        f.DismissedByUsername,
        f.RuleVersion,
        ruleText is not null && ruleText.TryGetValue((f.RuleId, f.RuleVersion), out var text) ? text : null,
        f.Trial,
        f.WouldDeleteMessage,
        f.WouldTimeOutMinutes,
        f.CallId,
        f.Language,
        LanguageNames.Label(f.Language),
        f.Picture,
        f.PictureUrl,
        [.. ContextIds(f.ContextMessageIds)
            .Select(id => context is not null && context.TryGetValue(id, out var m) ? m : null)
            .OfType<FlagContextMessage>()],
        f.ReviewId,
        f.ConfirmedAt,
        f.ConfirmedByUsername,
        f.GroupBanned,
        f.GroupRemoved,
        f.WouldGroupBan,
        f.WouldGroupRemove,
        f.AiOpinion,
        f.AiOpinionReason,
        f.AiProposedAction,
        f.AiOpinionAt,
        f.AiOpinionCallId,
        f.Exempt,
        earlier is not null && f.MessageId is { } flagged && earlier.TryGetValue(flagged, out var before) ? before : []);
}
