using Modbot.Discord.Gateway;

namespace Modbot.Discord.Messages;

/// <summary>
/// One "message deleted" entry in Discord's audit log, for one author in one channel.
/// </summary>
/// <param name="EntryId">The entry's own id. Discord has no message id on a delete entry.</param>
/// <param name="RemoverId">The member who did it.</param>
/// <param name="Count">How many messages the entry covers so far. Discord raises it instead of writing a new entry.</param>
/// <param name="CreatedAt">When the entry was first written.</param>
public sealed record DiscordMessageDeleteEntry(string EntryId, string RemoverId, int Count, DateTimeOffset CreatedAt);

/// <summary>
/// Remembers how many delete cards each audit log entry has already been used for, so one
/// moderator delete names the remover on one card and not on a later delete by the author.
/// </summary>
/// <remarks>
/// Discord's audit log says who deleted "a message by A in channel C", never which message, joins
/// several deletes into one entry (raising its count) and writes nothing when A deletes their own.
/// An entry therefore proves a remover for at most as many cards as its count. A card gets a name
/// only when exactly one entry has room left and it has room for every message in the group; in
/// any other case the cards are left unnamed. One per app, shared by every request.
/// </remarks>
public sealed class MessageRemovalLedger
{
    private readonly object _lock = new();
    private readonly Dictionary<string, (int Used, DateTimeOffset CreatedAt)> _entries = new(StringComparer.Ordinal);

    /// <summary>
    /// Asks for the remover of <paramref name="needed"/> deleted messages by one author in one channel.
    /// Uses up the room on the entries either way, so a later delete cannot take the same room.
    /// </summary>
    /// <returns>The remover's id, or null when it cannot be told apart.</returns>
    public string? Claim(IReadOnlyList<DiscordMessageDeleteEntry> candidates, int needed, DateTimeOffset now, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        lock (_lock)
        {
            // Entries older than the window can never be asked about again.
            foreach (var old in _entries.Where(e => e.Value.CreatedAt < now - window).Select(e => e.Key).ToList())
                _entries.Remove(old);

            var withRoom = candidates
                .Select(c => (Entry: c, Left: c.Count - (_entries.TryGetValue(c.EntryId, out var seen) ? seen.Used : 0)))
                .Where(c => c.Left > 0)
                .OrderBy(c => c.Entry.CreatedAt)
                .ToList();

            var remaining = needed;
            foreach (var (entry, left) in withRoom)
            {
                if (remaining <= 0)
                    break;

                var take = Math.Min(left, remaining);
                _entries.TryGetValue(entry.EntryId, out var before);
                _entries[entry.EntryId] = (before.Used + take, entry.CreatedAt);
                remaining -= take;
            }

            return withRoom.Count == 1 && withRoom[0].Left >= needed ? withRoom[0].Entry.RemoverId : null;
        }
    }
}
