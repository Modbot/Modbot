using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Modbot.Api.Features.AutomaticRoles;
using Modbot.Api.Features.Companion.Alerts;
using Modbot.Api.Features.Companion.Devices;
using Modbot.Core.AutomaticRoles;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Time;
using Modbot.Shared.Clips;
using Modbot.Shared.Standing;
using StandingReport = Modbot.Shared.Standing.Standing;

namespace Modbot.Api.Features.Companion.Standing;

/// <summary>
/// Where the owner of a paired companion stands on the automatic roles: the website's "Where you
/// stand" for a moderator who is in VR and not on the website (issue #44, 2026-12-06).
/// </summary>
/// <remarks>
/// <para>
/// <strong>Read-only, and only the owner's own.</strong> The ticks and crosses are the ones
/// <see cref="AutomaticRoleRule.Explain"/> gives the website, from the facts
/// <see cref="ModeratorFactsGatherer"/> gathers for the role giver, so the companion can never
/// disagree with the website or with the role giver. What this adds is the press that fixes a cross
/// and the roles Modbot took in the last few minutes.
/// </para>
/// </remarks>
public static class CompanionStandingEndpoints
{
    /// <summary>How long a take stays in the answer's <c>taken</c> list.</summary>
    public static readonly TimeSpan TakenWindow = TimeSpan.FromMinutes(10);

    public static async Task<IResult> ReadAsync(
        int apiVersion,
        HttpContext context,
        [FromServices] DeviceAuthenticator authenticator,
        [FromServices] ModbotContext db,
        [FromServices] ModeratorFactsGatherer gatherer,
        [FromServices] ClipSettingsReports clipSettings,
        [FromServices] IModbotClock clock,
        CancellationToken ct)
    {
        if (!CompanionApiVersion.IsSupported(apiVersion))
            return CompanionApiErrors.VersionUnsupported(apiVersion);

        var authentication = await authenticator.AuthenticateAsync(context, ct);
        if (!authentication.Succeeded)
            return authentication.Failure!;

        var device = authentication.Device!;
        var owner = device.IssuedToUserId;

        var rules = await db.AutomaticRoles.AsNoTracking().OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(ct);

        var since = clock.UtcNow - TakenWindow;
        var grants = await db.AutomaticRoleGrants.AsNoTracking()
            .Where(g => g.ModbotUserId == owner && g.TakenAt != null && g.TakenAt >= since)
            .OrderByDescending(g => g.TakenAt)
            .ToListAsync(ct);

        if (rules.Count == 0 && grants.Count == 0)
            return Results.Ok(StandingReport.None);

        var facts = rules.Count == 0 ? null : (await gatherer.GatherAsync(rules, [owner], ct)).FirstOrDefault();
        var applicable = facts is null ? [] : rules.Where(r => AutomaticRoleRule.AppliesTo(r, facts)).ToList();

        // A rule behind a take may have been deleted since: then the role is named by its id.
        var named = applicable.Concat(rules.Where(r => grants.Any(g => g.RuleId == r.Id))).Distinct().ToList();
        var names = await AutomaticRoleNames.ReadAsync(db, named, ct);

        var report = clipSettings.For(device.Id);

        var standing = new StandingReport(
            [.. applicable.Select(rule =>
            {
                var conditions = AutomaticRoleRule.Explain(rule, facts!)
                    .Select(c => Describe(c, report))
                    .ToList();

                var name = rule.Name
                    ?? names.VRChat(rule.VRChatRoleId)?.Name
                    ?? names.Discord(rule.DiscordRoleId)?.Name
                    ?? "Automatic role";

                return new StandingRule(name, conditions.All(c => c.Met), conditions);
            })],
            [.. grants.Select(g => new StandingTaken(
                g.Id.ToString(),
                RoleName(g, names, rules),
                g.TakeReason ?? string.Empty,
                g.TakenAt!.Value))]);

        return Results.Ok(standing);
    }

    private static string RoleName(AutomaticRoleGrant grant, AutomaticRoleNames names, IReadOnlyList<AutomaticRole> rules)
    {
        var role = grant.Kind == AutomaticRoleKind.VRChat ? names.VRChat(grant.RoleId) : names.Discord(grant.RoleId);
        var rule = rules.FirstOrDefault(r => r.Id == grant.RuleId);

        // A name Modbot does not know comes back as the id; the rule's own name reads better.
        return role is { } known && known.Name != known.Id ? known.Name : rule?.Name ?? grant.RoleId;
    }

    /// <summary>One condition with the press that fixes it. The ticks, crosses and numbers are the website's.</summary>
    private static StandingCondition Describe(RuleCondition condition, ClipSettingsReport? report)
    {
        var (fix, key) = condition.Met ? (null, null) : FixFor(condition, report);

        return new StandingCondition(
            condition.Label, condition.Met, condition.Reason, fix, key, condition.Count, condition.Max, condition.Days);
    }

    private static (string? Fix, string? Key) FixFor(RuleCondition condition, ClipSettingsReport? report)
        => condition.Reason switch
        {
            AutomaticRoleReasons.ClipsTurnedOff => ClipsFix(report),
            AutomaticRoleReasons.NotInGroupInstance => ("Join a group instance", null),
            _ => (null, null),
        };

    /// <summary>The first thing still missing, so the moderator fixes one cross one press at a time.</summary>
    private static (string Fix, string Key) ClipsFix(ClipSettingsReport? report)
    {
        if (report is null || !report.On)
            return ("Turn on Clips", FixKeys.Clips);

        if (report.Minutes < ClipSettingsReport.ReadyMinutes)
            return ($"Set {ClipSettingsReport.ReadyMinutes} minutes", FixKeys.Clips);

        if (!report.SendForActions)
            return ("Tick Send clips for my actions", FixKeys.Clips);

        if (!report.DiscordSound)
            return ("Tick Discord's sound too", FixKeys.Clips);

        return ("Press Test clip", FixKeys.TestClip);
    }
}
