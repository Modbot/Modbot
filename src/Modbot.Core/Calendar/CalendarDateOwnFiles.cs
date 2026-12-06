using Microsoft.EntityFrameworkCore;
using Modbot.Core.Data;

namespace Modbot.Core.Calendar;

/// <summary>
/// The kept files the dates of live events point at in their own values (<see cref="CalendarDateOwnValues"/>):
/// a date may have its own cover, Bluesky pictures or Bluesky video. The sweeps and drops of those files
/// look at events and templates, and ask here too, so a file only a date uses is not deleted.
/// </summary>
public sealed record CalendarDateOwnFiles(HashSet<Guid> Covers, HashSet<Guid> Pictures, HashSet<Guid> Videos)
{
    /// <summary>Every file a date of a live event says for itself, without repeats.</summary>
    public static async Task<CalendarDateOwnFiles> ReadAsync(ModbotContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        var covers = new HashSet<Guid>();
        var pictures = new HashSet<Guid>();
        var videos = new HashSet<Guid>();

        // Only dates that have values of their own are read, and only those of events not deleted.
        var owns = await db.CalendarDateChanges
            .Where(c => c.OwnValues != null && db.CalendarEvents.Any(e => e.Id == c.EventId && e.DeletedAt == null))
            .Select(c => c.OwnValues!)
            .ToListAsync(ct).ConfigureAwait(false);

        foreach (var own in owns)
        {
            if (own.OwnCover is { } cover)
                covers.Add(cover);

            pictures.UnionWith(own.OwnBlueskyPictures);

            if (own.OwnBlueskyVideo is { } video)
                videos.Add(video);
        }

        return new CalendarDateOwnFiles(covers, pictures, videos);
    }
}
