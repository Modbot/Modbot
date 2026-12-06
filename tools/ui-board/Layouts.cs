using System.Text.Json;

namespace Modbot.UiBoard;

/// <summary>One card in a whole-page picture: its heading, where it is in the picture's pixels, and a hash of the pixels inside.</summary>
internal sealed record CardSpot(string Name, int X, int Y, int Width, int Height, string Hash);

/// <summary>
/// A mark over a whole-page picture: <paramref name="Label"/> is New, Changed or Removed.
/// <paramref name="Gap"/> says the card is not in this picture, and the mark lies where it would be.
/// </summary>
internal sealed record CardMarking(string Label, int X, int Y, int Width, int Height, bool Gap);

/// <summary>
/// The layout file beside a whole-page picture (<c>&lt;id&gt;.layout.json</c>): its cards, top to bottom.
/// Comparing the before file with today's gives the board's marks.
/// </summary>
internal static class Layouts
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public static string FileName(string id) => id + ".layout.json";

    /// <summary>
    /// Writes the layout file of a tile, or removes it when the tile has no cards to record. A file that cannot be written
    /// prints why, and the last draw's one is removed where possible, so its cards never mark a newer picture.
    /// </summary>
    public static void Write(string folder, string id, IReadOnlyList<CardSpot>? cards)
    {
        var path = Path.Combine(folder, FileName(id));

        try
        {
            if (cards is null)
                File.Delete(path);
            else
                File.WriteAllText(path, JsonSerializer.Serialize(cards));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not write {path}: {ex.Message}");

            try
            {
                File.Delete(path);
            }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Could not remove {path}: {again.Message}");
            }
        }
    }

    /// <summary>The cards of a tile's layout file. Null when there is none or it cannot be read.</summary>
    public static IReadOnlyList<CardSpot>? Read(string folder, string id)
    {
        var path = Path.Combine(folder, FileName(id));

        if (!File.Exists(path))
            return null;

        try
        {
            var cards = JsonSerializer.Deserialize<List<CardSpot>>(File.ReadAllText(path), Json);

            if (cards is not null && cards.All(c => c is { Name: not null, Hash: not null }))
                return cards;

            Console.Error.WriteLine($"Could not read {path}: it is not a list of cards.");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not read {path}: {ex.Message}");
        }

        return null;
    }

    /// <summary>
    /// The marks over one side's picture, whose cards are <paramref name="here"/>, against the other side's
    /// <paramref name="there"/>. Cards match by name. A card is Changed when its own pixels differ, not when it only moved.
    /// </summary>
    /// <param name="onlyHere">The label of a card the other side does not have.</param>
    /// <param name="onlyThere">The label of a card this side does not have, put in the gap where it would be.</param>
    /// <param name="pictureHeight">This side's picture's height.</param>
    /// <param name="within">Where inside a Changed card the pixels differ (<see cref="Tight"/>), by card name, in the card's own pixels. A card with none gets one mark over all of it.</param>
    public static List<CardMarking> Compare(
        IReadOnlyList<CardSpot> here,
        IReadOnlyList<CardSpot> there,
        string onlyHere,
        string onlyThere,
        int pictureHeight,
        IReadOnlyDictionary<string, List<(int X, int Y, int Width, int Height)>>? within = null)
    {
        var marks = new List<CardMarking>();

        foreach (var card in here)
        {
            var other = there.FirstOrDefault(c => c.Name == card.Name);

            if (other is not null && other.Hash == card.Hash)
                continue;

            if (other is not null && within is not null && within.TryGetValue(card.Name, out var parts))
                marks.AddRange(parts.Select(p => new CardMarking("Changed", card.X + p.X, card.Y + p.Y, p.Width, p.Height, false)));
            else
                marks.Add(new CardMarking(other is null ? onlyHere : "Changed", card.X, card.Y, card.Width, card.Height, false));
        }

        CardSpot? Same(CardSpot card) => here.FirstOrDefault(c => c.Name == card.Name);

        for (var i = 0; i < there.Count; i++)
        {
            if (Same(there[i]) is not null)
                continue;

            // One mark for a run of missing cards, between the cards of this picture around the gap.
            var first = there[i];
            var above = there.Take(i).Reverse().Select(Same).FirstOrDefault(c => c is not null);

            while (i + 1 < there.Count && Same(there[i + 1]) is null)
                i++;

            var below = there.Skip(i + 1).Select(Same).FirstOrDefault(c => c is not null);
            int top, bottom;

            if (above is not null)
            {
                // Down to whatever comes next here, which may be a card the other side does not have.
                top = above.Y + above.Height;
                bottom = here.FirstOrDefault(c => c.Y >= top)?.Y ?? top;
            }
            else if (below is not null)
            {
                bottom = below.Y;
                top = here.LastOrDefault(c => c.Y + c.Height <= bottom) is { } over ? over.Y + over.Height : bottom;
            }
            else
            {
                // No card is on both sides: where it was on the other one.
                top = bottom = Math.Clamp(first.Y, 0, pictureHeight);
            }

            var beside = above ?? below ?? first;
            marks.Add(new CardMarking(onlyThere, beside.X, top, beside.Width, bottom - top, true));
        }

        return marks;
    }
}
