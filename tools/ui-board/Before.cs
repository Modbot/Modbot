using System.Text.Json;
using System.Text.RegularExpressions;

namespace Modbot.UiBoard;

/// <summary>
/// The before pictures: a copy of an earlier draw in <c>before/</c> inside the board folder, with that
/// draw's <c>manifest.json</c> so pictures match tiles by name. A draw never writes into it; only
/// <see cref="Save"/> and the one-time <see cref="Seed"/> do.
/// </summary>
/// <remarks>
/// A new set is built in <c>before.tmp/</c> and the old one waits in <c>before.old/</c> until the new one
/// is in place. All three are the tool's own only when they hold a <c>manifest.json</c> or nothing at
/// all: anything else of those names is somebody's files and is left alone.
/// </remarks>
internal static class Before
{
    public const string Folder = "before";

    private const string Manifest = "manifest.json";

    /// <summary>
    /// What the ids of the companion's card tiles start with. The board once showed each card of these pages on its own,
    /// and a before set saved then still names them; the cards are now marked on the whole-page picture.
    /// </summary>
    private static readonly string[] CardTiles = ["companion-alerts-", "companion-overlay-", "companion-settings-"];

    /// <summary>
    /// <paramref name="tabs"/> with every tile that only <paramref name="before"/> has, each after the tile it came after
    /// in the before manifest. A tab or row that is gone is made again. The old card tiles are left out, and so is a tile
    /// that a switch position names in <c>Was</c>.
    /// </summary>
    public static List<Tab> WithRemoved(IReadOnlyList<Tab> tabs, IReadOnlyDictionary<string, Board.Drawn> before)
    {
        var all = tabs.ToList();
        var order = before.Keys.ToList();
        var current = tabs.SelectMany(t => t.Rows).SelectMany(r => r.Tiles).Select(t => t.Id).ToHashSet();

        // A tile that a switch position now takes the place of is shown in that position, not as Removed.
        var folded = tabs.SelectMany(t => t.Rows)
            .SelectMany(r => (r.Switches ?? []).SelectMany(s => s.Positions).Select(p => p.Was).OfType<string>().SelectMany(was => r.Tiles.Select(tile => tile.WasId(was))))
            .ToHashSet();

        for (var i = 0; i < order.Count; i++)
        {
            var id = order[i];

            if (current.Contains(id) || folded.Contains(id) || CardTiles.Any(start => id.StartsWith(start, StringComparison.Ordinal)))
                continue;

            var earlier = order.Take(i).Reverse().ToList();
            var at = before[id].At ?? Guess(all, before, id, earlier, order.Skip(i + 1).ToList());

            var t = all.FindIndex(tab => tab.Name == at.Tab);

            if (t < 0)
            {
                // After the tab of the nearest tile before it, or first.
                t = earlier.Select(e => all.FindIndex(tab => Holds(tab, e))).FirstOrDefault(x => x >= 0, -1) + 1;
                all.Insert(t, new Tab(at.Tab, at.Panel, at.Percent, []));
            }

            var rows = all[t].Rows.ToList();
            var r = rows.FindIndex(row => row.Name == at.Row);

            if (r < 0)
            {
                r = earlier.Select(e => rows.FindIndex(row => row.Tiles.Any(x => x.Id == e))).FirstOrDefault(x => x >= 0, -1) + 1;
                rows.Insert(r, new Row(at.Row, []));
            }

            var tiles = rows[r].Tiles.ToList();
            var spot = earlier.Select(e => tiles.FindIndex(x => x.Id == e)).FirstOrDefault(x => x >= 0, -1) + 1;

            tiles.Insert(spot, new Tile(id, at.Name, at.Side, at.Colours));
            rows[r] = rows[r] with { Tiles = tiles };
            all[t] = all[t] with { Rows = rows };
        }

        return all;
    }

    /// <summary>
    /// The place of a tile in a before manifest that records none: the tab of the nearest tile whose id starts with the
    /// same word, the row of the same surface when there is one, and names read from the id.
    /// </summary>
    private static Board.Place Guess(List<Tab> tabs, IReadOnlyDictionary<string, Board.Drawn> before, string id, List<string> earlier, List<string> later)
    {
        var word = id.Split('-')[0];
        var near = earlier.Concat(later).ToList();
        var tab = near.Where(n => n.Split('-')[0] == word).Concat(near)
            .Select(n => tabs.Find(t => Holds(t, n)))
            .FirstOrDefault(t => t is not null) ?? tabs[0];

        // A headset id ends in -vr or -vr-vrchat; -desktop-vrchat holds "-vr" too.
        var side = word == "companion" ? Side.Companion : Regex.IsMatch(id, "-vr(-vrchat)?$") ? Side.Vr : Side.Desktop;
        var surface = Surface(id);
        var colours = word == "companion" ? ""
            : id.EndsWith("-vrchat", StringComparison.Ordinal) ? Names.VRChatColours
            : before.ContainsKey(id + "-vrchat") ? Names.ModbotColours
            : "";

        var row = tab.Rows.FirstOrDefault(r => r.Tiles.Any(t => Surface(t.Id) == surface))?.Name ?? Spoken(surface);

        return new Board.Place(tab.Name, tab.Panel, tab.DefaultPercent, row, row, side, colours);
    }

    private static bool Holds(Tab tab, string id) => tab.Rows.Any(r => r.Tiles.Any(t => t.Id == id));

    /// <summary>A tile's id without the side and colour set at its end; the companion's ids have neither.</summary>
    private static string Surface(string id)
        => id.StartsWith("companion-", StringComparison.Ordinal) ? id : Regex.Replace(id, "-(vr|desktop)(-vrchat)?$", "");

    /// <summary>An id as words: <c>companion-add-server</c> is "Add server".</summary>
    private static string Spoken(string id)
    {
        const string companion = "companion-";

        var rest = id.StartsWith(companion, StringComparison.Ordinal) ? id[companion.Length..] : id;

        return char.ToUpperInvariant(rest[0]) + rest[1..].Replace('-', ' ');
    }

    /// <summary>A copy of the pictures taken by hand, which becomes the first before pictures.</summary>
    private const string FirstCopy = "before-2026-12-04";

    /// <summary>
    /// When there are no before pictures yet and the hand-taken copy is there, copies it in and leaves it as it is.
    /// A copy that cannot be made prints why, and the draw carries on.
    /// </summary>
    public static void Seed(string board)
    {
        var first = Path.Combine(board, FirstCopy);
        var to = Path.Combine(board, Folder);

        try
        {
            PutBack(to);

            if (!Directory.Exists(to) && File.Exists(Path.Combine(first, Manifest)))
                Copy(first, to);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine($"Could not set up the before pictures: {ex.Message}");
        }
    }

    /// <summary>
    /// Replaces the before pictures with the current ones. Throws, and leaves them as they are, when nothing
    /// has been drawn into <paramref name="board"/> yet, the last draw stopped part-way, or a tile has no
    /// current picture.
    /// </summary>
    public static void Save(string board)
    {
        if (File.Exists(Path.Combine(board, Board.Unfinished)))
            throw new InvalidOperationException("The last draw did not finish. Draw again first.");

        var missing = Board.ReadManifest(board)
            .Where(t => t.Value is not { Error: null } || !File.Exists(Path.Combine(board, t.Key + ".png")))
            .Select(t => t.Key)
            .Concat(Board.ReadManifestStates(board)
                .Where(s => s.Value.Error is not null || (!s.Value.SameAsDefault && !File.Exists(Path.Combine(board, s.Key + ".png"))))
                .Select(s => s.Key))
            .ToList();

        if (missing.Count > 0)
            throw new InvalidOperationException($"No current picture for: {string.Join(", ", missing)}.");

        Copy(board, Path.Combine(board, Folder));
    }

    /// <summary>
    /// Copies a draw's manifest and the pictures it names, tiles and switch positions, with their layout files. A position that
    /// looked like its tile's own has no file to copy. The old pictures go only once the new ones are in their place.
    /// </summary>
    private static void Copy(string from, string to)
    {
        var temp = to + ".tmp";
        var old = to + ".old";

        PutBack(to);
        MustBeOwn(to);
        MustBeOwn(temp);
        MustBeOwn(old);

        var tiles = Board.ReadManifest(from);
        var states = Board.ReadManifestStates(from);

        Remove(temp);
        Remove(old);
        Directory.CreateDirectory(temp);

        // First, so that a copy which stops part-way is still known as the tool's own.
        File.Copy(Path.Combine(from, Manifest), Path.Combine(temp, Manifest));

        // A picture that failed to draw may have an older one lying beside it: that one is not current.
        foreach (var id in tiles.Where(t => t.Value.Error is null).Select(t => t.Key)
                     .Concat(states.Where(s => s.Value.Error is null && !s.Value.SameAsDefault).Select(s => s.Key)))
            CopyPicture(from, temp, id);

        if (Directory.Exists(to))
            Directory.Move(to, old);

        try
        {
            Directory.Move(temp, to);
        }
        catch
        {
            PutBack(to);
            throw;
        }

        try
        {
            Remove(old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The new pictures are in place; the next save tries again.
            Console.Error.WriteLine($"Could not remove {old}: {ex.Message}");
        }
    }

    /// <summary>Copies <paramref name="id"/>.png and its layout file. A picture that is not there is skipped: the before set then has none, which the board shows as New.</summary>
    private static void CopyPicture(string from, string to, string id)
    {
        var picture = Path.Combine(from, id + ".png");

        if (!File.Exists(picture))
            return;

        File.Copy(picture, Path.Combine(to, id + ".png"));

        var layout = Path.Combine(from, Layouts.FileName(id));

        if (File.Exists(layout))
            File.Copy(layout, Path.Combine(to, Layouts.FileName(id)));
    }

    /// <summary>A save that stopped between its two moves left the pictures in <c>before.old/</c>: they are put back.</summary>
    private static void PutBack(string to)
    {
        var old = to + ".old";

        if (Directory.Exists(to) || !File.Exists(Path.Combine(old, Manifest)))
            return;

        Directory.Move(old, to);
        Console.WriteLine($"Put the before pictures back from {old}.");
    }

    private static void MustBeOwn(string folder)
    {
        if (Directory.Exists(folder) && !File.Exists(Path.Combine(folder, Manifest)) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new InvalidOperationException($"{folder} holds files but no {Manifest}, so it is left alone.");
    }

    /// <summary>Removes one of the tool's own folders. The manifest goes last, so one that stops part-way is still known as its own.</summary>
    private static void Remove(string folder)
    {
        if (!Directory.Exists(folder))
            return;

        var manifest = Path.Combine(folder, Manifest);

        foreach (var file in Directory.GetFiles(folder))
        {
            if (!string.Equals(Path.GetFileName(file), Manifest, StringComparison.OrdinalIgnoreCase))
                File.Delete(file);
        }

        foreach (var inner in Directory.GetDirectories(folder))
            Directory.Delete(inner, recursive: true);

        File.Delete(manifest);
        Directory.Delete(folder);
    }
}
