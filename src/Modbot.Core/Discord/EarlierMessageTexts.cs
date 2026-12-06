using Microsoft.EntityFrameworkCore;
using Modbot.Core.Data;

namespace Modbot.Core.Discord;

/// <summary>One earlier text of an edited message, and when it was replaced.</summary>
public sealed record EarlierMessageText(string Text, DateTimeOffset ReplacedAt);

/// <summary>
/// Reading <c>discord_message_edit</c>: the earlier texts of edited messages. The Messages tab, flags,
/// reports and Chat's message tools all read them through here, so they show the same texts in the
/// same order.
/// </summary>
public static class EarlierMessageTexts
{
    /// <summary>
    /// The earlier texts of each message, oldest first, in one query. A message that was never edited
    /// has no entry in the result.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, IReadOnlyList<EarlierMessageText>>> EarlierTextsAsync(
        this ModbotContext db, IReadOnlyCollection<string> messageIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(messageIds);

        var result = new Dictionary<string, IReadOnlyList<EarlierMessageText>>();
        var ids = messageIds.Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
        if (ids.Count == 0)
        {
            return result;
        }

        var rows = await db.DiscordMessageEdits.AsNoTracking()
            .Where(e => ids.Contains(e.MessageId))
            .OrderBy(e => e.ReplacedAt).ThenBy(e => e.Id)
            .Select(e => new { e.MessageId, e.Text, e.ReplacedAt })
            .ToListAsync(ct);

        foreach (var group in rows.GroupBy(r => r.MessageId))
        {
            result[group.Key] = group.Select(r => new EarlierMessageText(r.Text, r.ReplacedAt)).ToList();
        }

        return result;
    }
}
