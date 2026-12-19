using Modbot.Analytics.BanLimits;
using Modbot.Analytics.Facts;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Logging;
using Modbot.Core.Time;
using Serilog;

namespace Modbot.VRChat.Sync;

/// <summary>
/// Counts a ban somebody made directly in VRChat against the person who made it, from the audit
/// log entry that tells Modbot about it.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Only what VRChat's audit log says a person did.</strong> A ban pressed in Modbot is made
/// through Modbot's own VRChat account and was counted for the moderator when the button was
/// pressed, so the entry it leaves in the audit log is skipped: it counts once. Copies the ban
/// sync makes and AutoMod bans carry no VRChat person as the actor, so they never count either.
/// </para>
/// <para>
/// <strong>Old entries lock nobody.</strong> The catch-up reads history, and a ban from last week
/// is no part of anyone's hour or day. Entries older than the longest window are not even handed
/// to the limiter.
/// </para>
/// <para>
/// <strong>A failure never costs the fact.</strong> The fact is already written when this runs; a
/// failure here is logged and the audit log pass carries on.
/// </para>
/// </remarks>
public sealed class VRChatBanCounter
{
    private readonly BanLimiter _limiter;
    private readonly ModbotContext _db;
    private readonly IModbotClock _clock;
    private readonly ILogger _log;

    public VRChatBanCounter(BanLimiter limiter, ModbotContext db, IModbotClock clock, ILogger? log = null)
    {
        ArgumentNullException.ThrowIfNull(limiter);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);

        _limiter = limiter;
        _db = db;
        _clock = clock;
        _log = (log ?? Log.Logger).ForContext(LogArea.Name, LogArea.Sync);
    }

    /// <summary>Counts this fact when it is a fresh ban made by a person in VRChat.</summary>
    public async Task NoteAsync(FactRecord fact, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(fact);

        if (fact.Type != FactType.MemberBanned || fact.OccurredAt <= _clock.UtcNow - BanLimiter.LongestWindow)
            return;

        try
        {
            var settings = await _db.GetSettingsAsync(ct).ConfigureAwait(false);

            // Without Modbot's own account id there is no telling its bans from a moderator's, and
            // counting them would charge Modbot's account for what the moderators pressed.
            if (string.IsNullOrWhiteSpace(settings.VRChatAccountUserId))
                return;

            var person = BanAuthors.VRChatPersonOf(fact.ActorPlatform, fact.ActorId, settings.VRChatAccountUserId);
            var entryId = fact.Data?["auditEntryId"]?.GetValue<string>();
            if (person is null || string.IsNullOrEmpty(entryId))
                return;

            var name = fact.Data?["actorDisplayName"]?.GetValue<string>();

            await _limiter.RecordAsync(
                new BanLimitWho(null, person, null, string.IsNullOrWhiteSpace(name) ? person : name),
                fact.OccurredAt,
                "vrchat-audit:" + entryId,
                "vrchat",
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "A ban made in VRChat could not be counted towards the ban limit (audit entry {Entry}).",
                fact.Data?["auditEntryId"]?.ToString());
        }
    }
}
