using Microsoft.EntityFrameworkCore;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.Core.Logging;
using Modbot.Core.Time;
using Modbot.Discord.Cards;
using Modbot.Discord.Gateway;
using Serilog;

namespace Modbot.Discord.Messages;

/// <summary>One message that was deleted, as it was stored: what the log channel's card is made from.</summary>
public sealed record DeletedDiscordMessage(
    string MessageId,
    string GuildId,
    string ChannelId,
    string? ThreadId,
    string AuthorId,
    string AuthorName,
    string Text);

/// <summary>
/// Posts a Discord message's edit or delete to the staff channel chosen in Settings → Discord →
/// Message log. Off until a channel is chosen.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Channels staff cannot see into are never posted from.</strong> A card in a staff channel
/// would show the text of a message in a channel the staff reading it could not open. A message is
/// posted only when at least one of the Discord roles mapped to a Modbot staff role can see its
/// channel (a thread counts as its parent channel), worked out from the roles and channel overwrites
/// the bot stored. A channel or role the bot has not read yet is not guessed at: nothing is posted.
/// </para>
/// <para>
/// <strong>Who removed it</strong> is named only when Discord's audit log has an entry for that author
/// in that channel written since the delete. A member deleting their own message leaves no entry, so
/// a delete with no remover is not proof the author did it.
/// </para>
/// <para>
/// Messages in the log channel itself are skipped, so a staff member tidying it cannot start a
/// chain of cards. A message cannot be posted twice: a delete is read from the rows not yet marked
/// deleted, and an edit only when the stored text really changed. Nothing here throws: a card that
/// cannot be posted is logged and the message handling goes on.
/// </para>
/// </remarks>
public sealed class DiscordMessageLog
{
    /// <summary>The most cards one delete event posts. Discord allows ten embeds in a message.</summary>
    private const int MostCards = 10;

    /// <summary>Discord limits an embed field's text to 1024 characters.</summary>
    private const int FieldLimit = 1000;

    private static readonly TimeSpan DefaultLookupDelay = TimeSpan.FromSeconds(2);

    /// <summary>How far before a delete an audit log entry may be written and still count as its entry.</summary>
    private static readonly TimeSpan LookupWindow = TimeSpan.FromSeconds(30);

    private readonly ModbotContext _db;
    private readonly IModbotClock _clock;
    private readonly TimeSpan _lookupDelay;
    private readonly MessageRemovalLedger _ledger;
    private readonly ILogger _log;

    /// <param name="ledger">
    /// Which audit log entries have already named a remover. One per app, so a later delete cannot
    /// take an entry an earlier card used; a copy of its own is only for callers with no app.
    /// </param>
    /// <param name="lookupDelay">
    /// How long to wait after a delete before asking Discord who did it: the audit log entry is
    /// written a moment after the delete is announced. Tests pass zero.
    /// </param>
    public DiscordMessageLog(ModbotContext db, IModbotClock clock, TimeSpan? lookupDelay = null, ILogger? log = null, MessageRemovalLedger? ledger = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);

        _db = db;
        _clock = clock;
        _lookupDelay = lookupDelay ?? DefaultLookupDelay;
        _ledger = ledger ?? new MessageRemovalLedger();
        _log = (log ?? Log.Logger).ForContext(LogArea.Name, LogArea.Discord);
    }

    /// <summary>Posts an edit that changed the text.</summary>
    public async Task PostEditAsync(
        IDiscordGateway gateway, DiscordMessageSnapshot after, string before, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(before);

        try
        {
            var log = await ReadSettingsAsync(ct).ConfigureAwait(false);
            if (!await WantedAsync(log, after.GuildId, after.ChannelId, ct).ConfigureAwait(false))
                return;

            var style = log.Style;

            var card = new DiscordEmbedContent(
                Title: "Message edited",
                Description: Where(after.AuthorId, after.ChannelId, after.ThreadId),
                Color: CardColour.Amber,
                Fields:
                [
                    new DiscordEmbedField("Before", Shown(before)),
                    new DiscordEmbedField("After", Shown(after.Text)),
                ],
                Timestamp: _clock.UtcNow,
                Url: $"https://discord.com/channels/{after.GuildId}/{after.ThreadId ?? after.ChannelId}/{after.Id}",
                Footer: style.GroupFooter,
                FooterIconUrl: style.FooterIconUrl,
                AuthorName: CardText.Fit(after.AuthorName, 256));

            await PostAsync(gateway, log.ChannelId!, [card], "an edited message", ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warning(e, "Could not post an edited Discord message to the message log");
        }
    }

    /// <summary>
    /// The stored rows of messages about to be marked deleted: read before the marking, since marking
    /// is what hides them from this read. Empty when no channel is chosen.
    /// </summary>
    public async Task<IReadOnlyList<DeletedDiscordMessage>> ReadDeletedAsync(
        IReadOnlyList<string> messageIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(messageIds);

        if (messageIds.Count == 0)
            return [];

        try
        {
            var log = await ReadSettingsAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(log.ChannelId))
                return [];

            var ids = messageIds.ToArray();

            return await _db.DiscordMessages.AsNoTracking()
                .Where(m => ids.Contains(m.MessageId) && m.DeletedAt == null)
                .OrderBy(m => m.SentAt)
                .Select(m => new DeletedDiscordMessage(
                    m.MessageId, m.GuildId, m.ChannelId, m.ThreadId, m.AuthorId, m.AuthorName, m.Text))
                .ToListAsync(ct)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warning(e, "Could not read the deleted Discord messages for the message log");
            return [];
        }
    }

    /// <summary>Posts deletes read with <see cref="ReadDeletedAsync"/>, once they are marked.</summary>
    public async Task PostDeletesAsync(
        IDiscordGateway gateway, IReadOnlyList<DeletedDiscordMessage> deleted, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(deleted);

        if (deleted.Count == 0)
            return;

        try
        {
            var log = await ReadSettingsAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(log.ChannelId))
                return;

            var seen = new Dictionary<(string, string), bool>();
            var wanted = new List<DeletedDiscordMessage>();

            foreach (var message in deleted)
            {
                var key = (message.GuildId, message.ChannelId);
                if (!seen.TryGetValue(key, out var yes))
                    seen[key] = yes = await WantedAsync(log, message.GuildId, message.ChannelId, ct).ConfigureAwait(false);

                if (yes)
                    wanted.Add(message);
            }

            // One card short of the limit when there are more, so the last says how many were left out.
            var shown = wanted.Count > MostCards ? MostCards - 1 : wanted.Count;
            var left = wanted.Count - shown;
            var since = _clock.UtcNow - LookupWindow;
            var cards = new List<DiscordEmbedContent>();

            if (shown > 0 && _lookupDelay > TimeSpan.Zero)
                await Task.Delay(_lookupDelay, ct).ConfigureAwait(false);

            // A moderator's delete and the author's own look alike to Discord's audit log: it names
            // no message and writes nothing for a self-delete. A remover is named only when an entry
            // can be matched to these messages and to no other.
            var removers = new Dictionary<(string Channel, string Author), string?>();
            var sizes = wanted
                .GroupBy(m => (m.ChannelId, m.AuthorId))
                .ToDictionary(g => g.Key, g => g.Count());

            foreach (var message in wanted.Take(shown))
            {
                var group = (message.ChannelId, message.AuthorId);
                if (!removers.TryGetValue(group, out var remover))
                {
                    var entries = await gateway
                        .FindMessageDeleteEntriesAsync(message.GuildId, message.ChannelId, message.AuthorId, since, ct)
                        .ConfigureAwait(false);

                    removers[group] = remover = _ledger.Claim(entries, sizes[group], _clock.UtcNow, LookupWindow);
                }

                var fields = new List<DiscordEmbedField> { new("Message", Shown(message.Text)) };
                if (remover is not null)
                    fields.Add(new DiscordEmbedField("Removed by", $"<@{remover}>", Inline: true));

                cards.Add(new DiscordEmbedContent(
                    Title: "Message deleted",
                    Description: Where(message.AuthorId, message.ChannelId, message.ThreadId),
                    Color: CardColour.Red,
                    Fields: fields,
                    Timestamp: _clock.UtcNow,
                    Url: null,
                    Footer: log.Style.GroupFooter,
                    FooterIconUrl: log.Style.FooterIconUrl,
                    AuthorName: CardText.Fit(message.AuthorName, 256)));
            }

            if (left > 0)
            {
                cards.Add(new DiscordEmbedContent(
                    Title: "More messages deleted",
                    Description: $"{left} more, not shown.",
                    Color: CardColour.Red,
                    Fields: [],
                    Timestamp: _clock.UtcNow,
                    Url: null,
                    Footer: log.Style.GroupFooter,
                    FooterIconUrl: log.Style.FooterIconUrl));
            }

            if (cards.Count > 0)
                await PostAsync(gateway, log.ChannelId, cards, "deleted messages", ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warning(e, "Could not post deleted Discord messages to the message log");
        }
    }

    private async Task PostAsync(
        IDiscordGateway gateway, string channelId, IReadOnlyList<DiscordEmbedContent> cards, string what, CancellationToken ct)
    {
        var outcome = await gateway.PostAsync(channelId, cards, ct).ConfigureAwait(false);
        if (!outcome.Sent)
            _log.Warning("Could not post {What} to the message log: {Reason}", what, outcome.Error);
    }

    /// <summary>Whether a message in this channel belongs in the log: a channel is chosen, and it is neither the log nor hidden from staff.</summary>
    private async Task<bool> WantedAsync(LogSettings log, string guildId, string channelId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(log.ChannelId) || string.Equals(log.ChannelId, channelId, StringComparison.Ordinal))
            return false;

        return await StaffCanSeeAsync(guildId, channelId, ct).ConfigureAwait(false);
    }

    /// <summary>True when at least one Discord role that gives a Modbot staff role can see the channel. Not known counts as no.</summary>
    private async Task<bool> StaffCanSeeAsync(string guildId, string channelId, CancellationToken ct)
    {
        var staffRoleIds = await _db.DiscordStaffRoles.AsNoTracking()
            .Select(r => r.DiscordRoleId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        if (staffRoleIds.Count == 0)
            return false;

        var channel = await _db.DiscordChannels.AsNoTracking()
            .Where(c => c.ChannelId == channelId && c.GuildId == guildId && c.RemovedAt == null)
            .Select(c => c.ViewOverwrites)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        var overwrites = ChannelViewOverwrites.FromJson(channel);
        if (overwrites is null)
            return false;

        var roles = await _db.DiscordRoles.AsNoTracking()
            .Where(r => r.GuildId == guildId && (r.Everyone || staffRoleIds.Contains(r.RoleId)))
            .Select(r => new { r.RoleId, r.Everyone, r.Permissions })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var everyone = roles.FirstOrDefault(r => r.Everyone);
        if (everyone is null)
            return false;

        return roles
            .Where(r => !r.Everyone)
            .Any(r => DiscordChannelVisibility.RoleCanView(
                r.RoleId, r.Permissions, everyone.RoleId, everyone.Permissions, overwrites) == true);
    }

    private async Task<LogSettings> ReadSettingsAsync(CancellationToken ct)
    {
        var settings = await _db.Settings.AsNoTracking()
            .Where(s => s.Id == 1)
            .Select(s => new { s.DiscordMessageLogChannelId, s.PublicAddress, s.ManagedGroupName })
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        return settings is null
            ? new LogSettings(null, new CardStyle(null, null, null))
            : new LogSettings(
                settings.DiscordMessageLogChannelId,
                new CardStyle(settings.PublicAddress, settings.ManagedGroupName, BrandIcon.For(settings.PublicAddress)));
    }

    private static string Where(string authorId, string channelId, string? threadId)
        => threadId is null
            ? $"<@{authorId}> in <#{channelId}>"
            : $"<@{authorId}> in <#{threadId}>";

    private static string Shown(string text)
        => string.IsNullOrWhiteSpace(text) ? "No text" : CardText.Fit(CardText.EscapeText(text), FieldLimit);

    private sealed record LogSettings(string? ChannelId, CardStyle Style);
}
