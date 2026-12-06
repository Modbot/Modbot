using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Media.Imaging;

namespace Modbot.UiBoard;

/// <summary>
/// Draws every tile in <see cref="Names"/> into a folder and writes the board page and
/// <c>manifest.json</c> beside the pictures. The manifest is written last, so a page that sees a new
/// version finds every picture in place.
/// </summary>
internal static class Board
{
    /// <summary>
    /// <paramref name="At"/> is where the tile was on the board; a manifest written before it was recorded has none.
    /// <paramref name="PageHash"/> is the hash of a main-window picture with its sidebar painted over: the sidebar is a change
    /// area of its own, so two such pictures are the same page when these match. Other pictures, and manifests from before it
    /// was recorded, have none, and compare by <paramref name="Hash"/>.
    /// </summary>
    internal sealed record Drawn(int Width, int Height, string Hash, string? Error, Place? At = null, string? PageHash = null);

    /// <summary>A tile's spot and names on the board, kept so a before picture still has its place once its tile is gone.</summary>
    internal sealed record Place(string Tab, Panel Panel, int Percent, string Row, string Name, Side Side, string Colours);

    /// <summary>Which switch position a state picture shows, kept with it so it has its names without the code that made it.</summary>
    internal sealed record StateOf(string Switch, string SwitchName, string Position, string PositionName, int Order);

    /// <summary>
    /// A drawn switch position of <paramref name="Tile"/>. <paramref name="SameAsDefault"/>: it looks like the tile's own
    /// picture, so it has no file of its own.
    /// </summary>
    private sealed record DrawnState(string Tile, Drawn Picture, StateOf State, bool SameAsDefault);

    /// <summary>A switch position as a manifest records it.</summary>
    internal sealed record SavedState(int Width, int Height, string Hash, string? Error, StateOf? State, bool SameAsDefault, string? PageHash = null);

    private sealed record Manifest(Dictionary<string, Drawn> Tiles, Dictionary<string, SavedState>? States);

    /// <summary>One side's picture of a tile: its file in the board folder, without .png, and what was drawn.</summary>
    private sealed record Shot(string File, Drawn Picture)
    {
        public string Src => $"{File}.png?h={Picture.Hash}";
    }

    /// <summary>One position on a row's strip. <paramref name="Key"/> is <c>switch/position</c>, or empty for a switch's first one, the base picture.
    /// <paramref name="Was"/> is the old tile whose before picture stands for the position while the before set has none of its own, or (with a "~") the old tile's switch position.</summary>
    private sealed record RowPosition(string Key, string Name, bool Removed = false, bool Reserve = true, string? Was = null);

    /// <summary>One switch on a row's strip. <paramref name="Removed"/>: only the before pictures have it.</summary>
    private sealed record RowSwitch(string Id, string Name, bool Removed, List<RowPosition> Positions, string? Card = null);

    /// <summary>A file in the board folder while a draw is under way: left behind, the pictures and the manifest may not match.</summary>
    public const string Unfinished = "drawing.unfinished";

    /// <summary>The tiles a draw's <c>manifest.json</c> in <paramref name="folder"/> names.</summary>
    public static Dictionary<string, Drawn> ReadManifest(string folder) => Read(folder).Tiles;

    /// <summary>The switch positions a draw's <c>manifest.json</c> in <paramref name="folder"/> names; none for a manifest from before there were any.</summary>
    public static Dictionary<string, SavedState> ReadManifestStates(string folder) => Read(folder).States ?? [];

    private static Manifest Read(string folder)
        => JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(folder, "manifest.json")), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) is { Tiles: not null } manifest
            ? manifest
            : throw new JsonException("The manifest names no tiles.");

    /// <summary>
    /// Draws every tile and writes the page, then draws every switch position, naming each tab's in the manifest as they are
    /// done, the tab named <paramref name="first"/> (a tab's slug, the one the page has open) before the others. A picture that
    /// fails shows why instead; the rest still draw. Returns how many failed.
    /// With <paramref name="saveBefore"/> the pictures just drawn then become the before pictures; when they cannot, it says why
    /// and returns at least 1.
    /// </summary>
    public static int Render(string folder, bool saveBefore, string? first = null)
    {
        Directory.CreateDirectory(folder);
        Before.Seed(folder);

        // Asked before this draw writes its own manifest: a folder that is not the board's is not swept for stale pictures.
        var ownFolder = HoldsBoard(folder);
        var draws = Surfaces.All();
        var drawn = new Dictionary<string, Drawn>();
        var states = new Dictionary<string, DrawnState>();
        var unfinished = Path.Combine(folder, Unfinished);
        var clock = Stopwatch.StartNew();

        File.WriteAllText(unfinished, "");

        foreach (var tile in Names.Tiles)
            drawn[tile.Id] = DrawPicture(folder, tile.Id, tile.Id, draws.Tiles[tile.Id], sameAs: null);

        // The board is usable from here; the switch positions come after.
        var version = WritePage(folder, drawn, states);
        var firstPass = clock.Elapsed;
        Console.WriteLine($"Pass 1: {drawn.Count} pictures in {firstPass.TotalSeconds:0.0} s");

        foreach (var tab in Names.Tabs.OrderBy(t => Slug(t.Name) == first ? 0 : 1))
        {
            var positions = States.Of(tab).Where(s => !s.IsBase).ToList();

            if (positions.Count == 0)
                continue;

            foreach (var state in positions)
            {
                var own = drawn[state.Tile.Id].Hash;
                var picture = DrawPicture(folder, state.Id, state.Tile.Id, draws.States[state.Key], sameAs: own);
                var names = new StateOf(state.Switch.Id, state.Switch.Name, state.Position.Id, state.Position.Name, state.Order);

                states[state.Id] = new DrawnState(state.Tile.Id, picture, names, picture.Hash == own);
            }

            version = WritePage(folder, drawn, states);
        }

        Console.WriteLine($"Pass 2: {states.Count} states in {(clock.Elapsed - firstPass).TotalSeconds:0.0} s; total {clock.Elapsed.TotalSeconds:0.0} s");
        CheckNothingLeftBehind(draws, drawn);

        if (ownFolder)
            RemoveStale(folder, drawn, states);

        var failed = drawn.Values.Count(d => d.Error is not null) + states.Values.Count(s => s.Picture.Error is not null);
        var notSaved = false;

        File.Delete(unfinished);

        // The before pictures are a copy of what was just written, and the page then shows them: written again.
        if (saveBefore)
        {
            try
            {
                Before.Save(folder);
                version = WritePage(folder, drawn, states);
            }
            catch (Exception ex)
            {
                notSaved = true;
                Console.Error.WriteLine($"Could not save the before pictures: {ex.Message}");
            }
        }

        SayWholeCompares(folder, drawn, states);
        Console.WriteLine($"Board {version}: {drawn.Values.Count(d => d.Error is null)} of {drawn.Count} pictures and {states.Values.Count(s => s.Picture.Error is null)} of {states.Count} states drawn into {folder}");
        return notSaved ? Math.Max(failed, 1) : failed;
    }

    /// <summary>
    /// Says how many main-window pictures are still compared whole, sidebar included, because their before pictures were saved
    /// before the sidebar was compared apart (<see cref="Differs"/>). A Save as before ends it.
    /// </summary>
    private static void SayWholeCompares(string folder, Dictionary<string, Drawn> drawn, Dictionary<string, DrawnState> states)
    {
        var (saved, savedStates) = ReadBefore(Path.Combine(folder, Before.Folder));
        var whole = drawn.Count(d => d.Value.PageHash is not null && saved.TryGetValue(d.Key, out var old) && old.PageHash is null)
            + states.Count(s => s.Value.Picture.PageHash is not null && savedStates.TryGetValue(s.Key, out var old) && old.PageHash is null);

        if (whole > 0)
            Console.WriteLine($"{whole} before pictures of the companion window were saved before the sidebar was compared apart: they are compared whole, sidebar included, until the next Save as before.");
    }

    /// <summary>Whether <paramref name="folder"/> already holds a manifest of this tool's: the proof that the pictures in it are the board's own.</summary>
    private static bool HoldsBoard(string folder)
    {
        try
        {
            return File.Exists(Path.Combine(folder, "manifest.json")) && Read(folder).Tiles.Count > 0;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>A picture or layout file in the folder that no tile or state names any more: a state that was taken out leaves them behind.</summary>
    private static void RemoveStale(string folder, Dictionary<string, Drawn> drawn, Dictionary<string, DrawnState> states)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*.png").Concat(Directory.EnumerateFiles(folder, "*.layout.json")))
        {
            var name = Path.GetFileName(file);
            var id = name.EndsWith(".layout.json", StringComparison.Ordinal) ? name[..^".layout.json".Length] : name[..^".png".Length];

            if (drawn.ContainsKey(id) || states.ContainsKey(id))
                continue;

            try
            {
                File.Delete(file);
                Console.WriteLine($"  {name}: no longer drawn, removed");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Could not remove {file}: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Draws <paramref name="id"/>.png and its layout file with <paramref name="draw"/>, a draw of the tile
    /// <paramref name="tile"/>. A picture whose hash is <paramref name="sameAs"/> is not stored: the tile's own stands for it.
    /// </summary>
    private static Drawn DrawPicture(string folder, string id, string tile, Func<RenderTargetBitmap> draw, string? sameAs)
    {
        var path = Path.Combine(folder, id + ".png");
        var clock = Stopwatch.StartNew();

        try
        {
            // A draw that records no cards must not take those of the tile's draw before it.
            Surfaces.PageCards.Remove(tile);
            Surfaces.PageWithoutSidebar.Remove(tile);

            using var picture = draw();
            using var bytes = new MemoryStream();
            picture.Save(bytes);
            var data = bytes.ToArray();
            var hash = Convert.ToHexString(SHA256.HashData(data))[..12];
            var size = picture.PixelSize;

            if (hash == sameAs)
            {
                File.Delete(path);
                Layouts.Write(folder, id, null);
                Console.WriteLine($"  {id}: no visible change ({clock.ElapsedMilliseconds} ms)");
            }
            else
            {
                // Written only when it changed, so a file watcher or a browser sees nothing for an unchanged picture.
                if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(data))
                    File.WriteAllBytes(path, data);

                Layouts.Write(folder, id, Surfaces.PageCards.GetValueOrDefault(tile));
                Console.WriteLine($"  {id}.png {size.Width}x{size.Height} ({clock.ElapsedMilliseconds} ms)");
            }

            return new Drawn(size.Width, size.Height, hash, null, PageHash: Surfaces.PageWithoutSidebar.GetValueOrDefault(tile));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"  {id} failed: {ex.GetType().Name}: {ex.Message}");
            return new Drawn(0, 0, "error-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ex.Message)))[..8], ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// The draws share colours and fonts, so a switch position that changed one of those would change later pictures. The
    /// first tile that has switches is drawn again after them all, and a different picture is warned about.
    /// </summary>
    private static void CheckNothingLeftBehind(Draws draws, Dictionary<string, Drawn> drawn)
    {
        if (Names.Tabs.SelectMany(States.Of).FirstOrDefault()?.Tile.Id is not { } tile || drawn[tile].Error is not null)
            return;

        try
        {
            using var picture = draws.Tiles[tile]();
            using var bytes = new MemoryStream();
            picture.Save(bytes);
            var hash = Convert.ToHexString(SHA256.HashData(bytes.ToArray()))[..12];

            if (hash == drawn[tile].Hash)
                Console.WriteLine($"{tile} drawn again after the states: same picture ({hash})");
            else
                Console.Error.WriteLine($"Warning: {tile} drawn again after the states differs ({drawn[tile].Hash}, then {hash}): a state left something behind.");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Warning: {tile} could not be drawn again after the states: {ex.Message}");
        }
    }

    /// <summary>Writes <c>board.html</c>, then <c>manifest.json</c>, and returns the version both carry.</summary>
    private static string WritePage(string folder, Dictionary<string, Drawn> drawn, Dictionary<string, DrawnState> states)
    {
        // The page is part of the version, so a change to a tab, a size or the page's own script shows too. So are the
        // switch positions, so an open page picks up each batch of them.
        var body = Body(folder, drawn, states);
        var version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join('|', Names.Tiles.Select(t => $"{t.Id}={drawn[t.Id].Hash}"))
            + string.Join('|', states.Select(s => $"{s.Key}={s.Value.Picture.Hash}"))
            + body + Template)))[..12];

        var places = Names.Tabs
            .SelectMany(tab => tab.Rows.SelectMany(row => row.Tiles.Select(t => (t.Id, At: new Place(tab.Name, tab.Panel, tab.DefaultPercent, row.Name, t.Name, t.Side, t.Colours)))))
            .ToDictionary(p => p.Id, p => p.At);

        WriteAtomic(Path.Combine(folder, "board.html"), Template.Replace("%BODY%", body).Replace("%VERSION%", version).Replace("%PAGE%", PageId));
        WriteAtomic(Path.Combine(folder, "manifest.json"), JsonSerializer.Serialize(new
        {
            version,
            tiles = drawn.ToDictionary(p => p.Key, p => new { p.Value.Width, p.Value.Height, p.Value.Hash, p.Value.Error, At = places[p.Key], p.Value.PageHash }),
            states = states.ToDictionary(p => p.Key, p => new
            {
                p.Value.Picture.Width,
                p.Value.Picture.Height,
                p.Value.Picture.Hash,
                p.Value.Picture.Error,
                p.Value.Picture.PageHash,
                At = places[p.Value.Tile],
                p.Value.State,
                p.Value.SameAsDefault,
            }),
        }));

        return version;
    }

    private static void WriteAtomic(string path, string text)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(false));

        // A page that is reading the file at this moment keeps Windows from replacing it, as an access error or a
        // sharing error. The read ends in a moment, so ask again a few times before giving up.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 20)
            {
                // Uneven waits, so the tries do not keep landing at the same moment of a reader that comes round again and again.
                Thread.Sleep(100 + attempt % 3 * 50);
            }
        }
    }

    /// <summary>The page inside <c>#board</c>: the header (tabs, colours switch, before switch, marks switch, size slider) and one page per tab. The live refresh swaps all of it.</summary>
    private static string Body(string folder, Dictionary<string, Drawn> drawn, Dictionary<string, DrawnState> states)
    {
        var body = new StringBuilder();
        var beforeFolder = Path.Combine(folder, Before.Folder);
        var (saved, savedStates) = ReadBefore(beforeFolder);

        // A picture named in the before manifest but missing, or one that had failed to draw, counts as none.
        var before = saved
            .Where(p => p.Value is { Error: null } && File.Exists(Path.Combine(beforeFolder, p.Key + ".png")))
            .ToDictionary(p => p.Key, p => p.Value);
        var beforeStates = BeforeStates(beforeFolder, savedStates, before);

        // The board's own tabs, with the tiles only the before pictures have put back in their before places.
        var tabs = Before.WithRemoved(Names.Tabs, before);

        body.Append("<header><h1>Modbot UI board</h1><span class=\"version\">Version <span id=\"version\">%VERSION%</span></span>\n<nav class=\"tabs\">");

        foreach (var tab in tabs)
            body.Append("<button type=\"button\" data-tab=\"").Append(Html(Slug(tab.Name))).Append("\">").Append(Html(tab.Name)).Append("</button>");

        body.Append("</nav>\n<nav class=\"looks\">")
            .Append("<button type=\"button\" data-look=\"modbot\">").Append(Html(Names.ModbotColours)).Append("</button>")
            .Append("<button type=\"button\" data-look=\"vrchat\">").Append(Html(Names.VRChatColours)).Append("</button>")
            .Append("<button type=\"button\" data-look=\"both\">Both</button></nav>\n")
            .Append("<nav class=\"when\">")
            .Append("<button type=\"button\" data-when=\"before\">Before</button>")
            .Append("<button type=\"button\" data-when=\"now\">Now</button>")
            .Append("<button type=\"button\" data-when=\"both\">Both</button></nav>\n")
            .Append("<button type=\"button\" id=\"marks\">Marks</button>\n")
            .Append("<button type=\"button\" id=\"list\">List</button>\n")
            .Append("<button type=\"button\" id=\"pull\">Pull tabs</button>\n")
            .Append("<button type=\"button\" id=\"save-before\">Save as before</button>\n")
            .Append("<label class=\"size\">Size <input id=\"size\" type=\"range\" min=\"20\" max=\"200\" step=\"5\"> <output id=\"percent\"></output></label></header>\n");

        foreach (var tab in tabs)
        {
            body.Append("<section class=\"page\" data-tab=\"").Append(Html(Slug(tab.Name))).Append("\" data-percent=\"").Append(tab.DefaultPercent).Append("\">\n");

            foreach (var row in tab.Rows)
            {
                // A row with switches has a strip beside its name. Its tiles are those drawn now: one the before pictures
                // alone have keeps its one picture.
                var current = row.Tiles.Where(t => drawn.ContainsKey(t.Id)).ToList();
                var switches = current.Count == 0 ? [] : RowSwitches(row, current, savedStates, beforeStates);
                var views = new Dictionary<string, Dictionary<string, object>>();
                var positions = new Dictionary<string, List<(Shot? Now, Shot? Old, bool Changed)>>();

                if (switches.Count == 0)
                    body.Append("<section class=\"row\"><h3>").Append(Html(row.Name)).Append("</h3><div class=\"tiles\">\n");
                else
                    body.Append("<section class=\"row\" data-row=\"").Append(Html(current[0].Id)).Append("\"><div class=\"head\"><h3>")
                        .Append(Html(row.Name)).Append("</h3><div class=\"strip\"></div></div><div class=\"tiles\">\n");

                // The tiles of one colour set stay together, so the VR picture and the desktop one of a surface are side by side.
                foreach (var pair in row.Tiles.GroupBy(t => t.Colours))
                {
                    body.Append("<div class=\"pair\" data-look=\"").Append(ColoursKey(pair.Key)).Append("\">");

                    foreach (var tile in pair)
                    {
                        var oldId = $"{Before.Folder}/{tile.Id}";
                        var old = before.TryGetValue(tile.Id, out var b) ? new Shot(oldId, b) : null;
                        var now = drawn.TryGetValue(tile.Id, out var d) ? new Shot(tile.Id, d) : null;
                        var (changed, nowMarks, beforeMarks) = Compare(folder, saved.Count > 0, now, old);

                        body.Append("<div class=\"slot\" data-name=\"").Append(Html(tile.Name)).Append("\">");

                        if (switches.Count == 0 || now is null)
                        {
                            // The other side's picture holds each box open.
                            Shot[] nowOnly = now is { Picture.Error: null } ? [now] : [];
                            Shot[] oldOnly = old is null ? [] : [old];

                            Figure(body, tile, "before", oldId, Key(tile, tab.Panel, old?.Picture.Hash ?? "new", now, beforeMarks), StyleOf(tile, tab.Panel, old),
                                Inside(tile, tab.Panel, "Before", old, "New", changed ? true : null, beforeMarks, nowOnly, boxError: true));
                            Figure(body, tile, "now", tile.Id, Key(tile, tab.Panel, now?.Picture.Hash ?? "removed", old, nowMarks), StyleOf(tile, tab.Panel, now),
                                Inside(tile, tab.Panel, "Now", now, "Removed", changed ? true : null, nowMarks, oldOnly, boxError: false));
                            body.Append("</div>");
                            continue;
                        }

                        // The tile's pictures in each position: the base one under no key, then every position that is drawn
                        // or only in the before pictures. One still to be drawn has none yet.
                        var shots = new List<(string Key, bool Reserve, Shot? Now, Shot? Old, bool Changed, string NowMarks, string BeforeMarks)>
                        {
                            ("", true, now, old, changed, nowMarks, beforeMarks),
                        };

                        foreach (var position in switches.SelectMany(s => s.Positions).Where(p => p.Key.Length > 0))
                        {
                            var id = $"{tile.Id}~{position.Key.Replace('/', '~')}";
                            // A position that took over another tile's picture names that tile; one that took over a switch position of
                            // another tile (a "~" in the id) names it, and the before pictures' positions have it.
                            var then = beforeStates.GetValueOrDefault(id)
                                ?? (position.Was is { } was && tile.WasId(was) is var wasId
                                    ? (was.Contains('~')
                                        ? beforeStates.GetValueOrDefault(wasId)
                                        : before.TryGetValue(wasId, out var wasPicture) ? new Shot($"{Before.Folder}/{wasId}", wasPicture) : null)
                                    : null);
                            var today = !position.Removed && states.TryGetValue(id, out var s)
                                ? new Shot(s.SameAsDefault ? tile.Id : id, s.Picture)
                                : null;

                            if (!position.Removed && today is null)
                                continue;

                            var (differs, marks, oldMarks) = Compare(folder, saved.Count > 0, today, then);
                            shots.Add((position.Key, position.Reserve, today, then, differs, marks, oldMarks));

                            if (!positions.TryGetValue(position.Key, out var drawnIn))
                                positions[position.Key] = drawnIn = [];

                            drawnIn.Add((today, then, differs));
                        }

                        if (!positions.TryGetValue("", out var bases))
                            positions[""] = bases = [];

                        bases.Add((now, old, changed));

                        // One set of unseen pictures for every position and both sides, so a flip moves nothing.
                        var spacers = Largest(tile, tab.Panel, shots.Where(s => s.Reserve).SelectMany(s => new[] { s.Now, s.Old }));
                        var any = shots.Any(s => s.Changed);

                        var beforeViews = shots.ToDictionary(s => s.Key, s => (object)new
                        {
                            style = StyleOf(tile, tab.Panel, s.Old),
                            html = Inside(tile, tab.Panel, "Before", s.Old, "New", any ? s.Changed : null, s.BeforeMarks, spacers, boxError: true),
                        });
                        var nowViews = shots.ToDictionary(s => s.Key, s => (object)new
                        {
                            style = StyleOf(tile, tab.Panel, s.Now),
                            html = Inside(tile, tab.Panel, "Now", s.Now, "Removed", any ? s.Changed : null, s.NowMarks, spacers, boxError: true),
                        });

                        views[oldId] = beforeViews;
                        views[tile.Id] = nowViews;

                        // Only the base picture is in the page; the figure's key also covers the positions, so a redrawn one repaints it.
                        Figure(body, tile, "before", oldId, $"{Key(tile, tab.Panel, old?.Picture.Hash ?? "new", now, beforeMarks)}-{Short(JsonSerializer.Serialize(beforeViews))}",
                            StyleOf(tile, tab.Panel, old), Inside(tile, tab.Panel, "Before", old, "New", any ? changed : null, beforeMarks, spacers, boxError: true));
                        Figure(body, tile, "now", tile.Id, $"{Key(tile, tab.Panel, now.Picture.Hash, old, nowMarks)}-{Short(JsonSerializer.Serialize(nowViews))}",
                            StyleOf(tile, tab.Panel, now), Inside(tile, tab.Panel, "Now", now, "Removed", any ? changed : null, nowMarks, spacers, boxError: true));
                        body.Append("</div>");
                    }

                    body.Append("</div>\n");
                }

                body.Append("</div>");

                if (switches.Count > 0)
                    RowData(body, switches, views, positions, current.Count);

                body.Append("</section>\n");
            }

            body.Append("</section>\n");
        }

        return body.ToString();
    }

    /// <summary>
    /// What the page needs to flip a row, as JSON in the page: each switch and its positions, and what each figure holds in
    /// each of them. The serializer escapes angle brackets, so nothing in it ends the script element.
    /// </summary>
    private static void RowData(
        StringBuilder body,
        List<RowSwitch> switches,
        Dictionary<string, Dictionary<string, object>> views,
        Dictionary<string, List<(Shot? Now, Shot? Old, bool Changed)>> positions,
        int tiles)
    {
        var data = new
        {
            switches = switches.Select(s => new
            {
                id = s.Id,
                name = s.Name,
                removed = s.Removed,
                card = s.Card,
                positions = s.Positions.Select(p =>
                {
                    var drawnIn = positions.GetValueOrDefault(p.Key) ?? [];

                    return new
                    {
                        key = p.Key,
                        name = p.Name,
                        removed = p.Removed,
                        drawing = !p.Removed && drawnIn.Count < tiles,
                        differs = !p.Removed && drawnIn.Any(d => d.Changed),
                        error = drawnIn.Select(d => d.Now?.Picture.Error).FirstOrDefault(e => e is not null),
                    };
                }),
            }),
            // Whether the row's usual pictures are not as the before ones.
            changed = positions.GetValueOrDefault("")?.Any(d => d.Changed) ?? false,
            views,
        };

        body.Append("<script type=\"application/json\" class=\"states\">").Append(JsonSerializer.Serialize(data)).Append("</script>");
    }

    /// <summary>The row's switches, then after them the switches and positions that only the before pictures have.</summary>
    private static List<RowSwitch> RowSwitches(Row row, List<Tile> tiles, Dictionary<string, SavedState> saved, Dictionary<string, Shot> beforeStates)
    {
        var switches = (row.Switches ?? [])
            .Select(s => new RowSwitch(s.Id, s.Name, false,
                [.. s.Positions.Select((p, i) => new RowPosition(i == 0 ? "" : $"{s.Id}/{p.Id}", p.Name, Reserve: p.Reserve, Was: p.Was))], s.Card))
            .ToList();
        var known = (row.Switches ?? []).SelectMany(s => s.Positions.Select(p => $"{s.Id}/{p.Id}")).ToHashSet();

        // A before position a position of another tile now takes the place of (its Was) is shown there, not as Removed here.
        var movedOn = Names.Tabs.SelectMany(t => t.Rows).SelectMany(r => r.Switches ?? []).SelectMany(s => s.Positions)
            .Select(p => p.Was).OfType<string>().Where(was => was.Contains('~')).ToHashSet();

        var gone = beforeStates.Keys
            .Where(id => !movedOn.Contains(id) && tiles.Any(t => id.StartsWith(t.Id + "~", StringComparison.Ordinal)))
            .Select(id => saved[id].State!)
            .Where(s => !known.Contains($"{s.Switch}/{s.Position}"))
            .DistinctBy(s => (s.Switch, s.Position))
            .OrderBy(s => s.Order);

        foreach (var state in gone)
        {
            var at = switches.FindIndex(s => s.Id == state.Switch);

            if (at < 0)
            {
                at = switches.Count;
                switches.Add(new RowSwitch(state.Switch, state.SwitchName, true, []));
            }

            switches[at].Positions.Add(new RowPosition($"{state.Switch}/{state.Position}", state.PositionName, Removed: true));
        }

        return switches;
    }

    /// <summary>
    /// The before pictures' switch positions. One that looked like its tile's own has no file: the tile's before picture
    /// stands for it. A position with neither, or one that had failed to draw, counts as none.
    /// </summary>
    private static Dictionary<string, Shot> BeforeStates(string folder, Dictionary<string, SavedState> saved, Dictionary<string, Drawn> tiles)
    {
        var shots = new Dictionary<string, Shot>();

        foreach (var (id, state) in saved)
        {
            if (state is not { Error: null, State: not null })
                continue;

            var tile = id.Split('~')[0];
            var file = state.SameAsDefault ? tile : id;

            if (state.SameAsDefault ? tiles.ContainsKey(tile) : File.Exists(Path.Combine(folder, id + ".png")))
                shots[id] = new Shot($"{Before.Folder}/{file}", new Drawn(state.Width, state.Height, state.Hash, null, PageHash: state.PageHash));
        }

        return shots;
    }

    /// <summary>
    /// Whether a tile's picture differs from its before one, and the card marks over each side. With no before pictures at
    /// all there is nothing to differ from. A picture that failed has nothing to compare; new and removed ones count as changed.
    /// </summary>
    private static (bool Changed, string NowMarks, string BeforeMarks) Compare(string folder, bool anySaved, Shot? now, Shot? old)
    {
        var changed = anySaved && now?.Picture.Error is null && (old is null || now is null || Differs(old.Picture, now.Picture));

        // Card marks need a picture and a layout file on both sides; without them the caption's mark is all.
        var compare = old is not null && now is { Picture.Error: null };
        var cards = compare ? Layouts.Read(folder, now!.File) : null;
        var oldCards = compare ? Layouts.Read(folder, old!.File) : null;

        if (cards is null || oldCards is null)
            return (changed, "", "");

        // A Changed card is marked where its pixels differ, on both sides, when it is as big on both; otherwise all of it.
        var within = Tight.Within(Path.Combine(folder, now!.File + ".png"), cards, Path.Combine(folder, old!.File + ".png"), oldCards);

        return (changed,
            MarksOver(Layouts.Compare(cards, oldCards, "New", "Removed", now.Picture.Height, within), now.Picture),
            MarksOver(Layouts.Compare(oldCards, cards, "Removed", "New", old.Picture.Height, within), old.Picture));
    }

    /// <summary>
    /// Whether two pictures of one place differ. Main-window pictures carry a hash without the sidebar, which is a change area
    /// of its own (the Sidebar row), so they are compared by that. A picture saved before it was recorded has none: the pair
    /// is then compared whole, sidebar included, until the next Save as before.
    /// </summary>
    private static bool Differs(Drawn old, Drawn now)
        => old.PageHash is not null && now.PageHash is not null ? old.PageHash != now.PageHash : old.Hash != now.Hash;

    /// <summary>The before pictures' tiles and switch positions. None when there are none, or their manifest cannot be read: the draw carries on.</summary>
    private static (Dictionary<string, Drawn> Tiles, Dictionary<string, SavedState> States) ReadBefore(string folder)
    {
        if (!File.Exists(Path.Combine(folder, "manifest.json")))
            return ([], []);

        try
        {
            var manifest = Read(folder);
            return (manifest.Tiles, manifest.States ?? []);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not read the before pictures: {ex.Message}");
            return ([], []);
        }
    }

    private static void Figure(StringBuilder body, Tile tile, string when, string id, string hash, string style, string inside)
        => body.Append("<figure class=\"tile ").Append(tile.Side.ToString().ToLowerInvariant()).Append(' ').Append(when).Append("\" data-id=\"").Append(Html(id))
            .Append("\" data-hash=\"").Append(Html(hash)).Append("\" style=\"").Append(style).Append("\">")
            .Append(inside).Append("</figure>\n");

    private static string StyleOf(Tile tile, Panel panel, Shot? shot) => shot is null ? "" : "--w:" + Shown(tile, panel, shot.Picture.Width);

    /// <summary>
    /// A figure's caption and box. <paramref name="label"/> (Before or Now) shows only when both are up. With no
    /// <paramref name="shot"/> the box says <paramref name="none"/> (New or Removed). <paramref name="changed"/> false
    /// keeps the Changed mark's room unseen, for a figure that shows it in another position; null leaves it out.
    /// <paramref name="boxError"/> says an error stands in a box, held open by <paramref name="spacers"/> like a picture.
    /// </summary>
    private static string Inside(Tile tile, Panel panel, string label, Shot? shot, string none, bool? changed, string marks, IReadOnlyList<Shot> spacers, bool boxError)
    {
        var side = tile.Side switch { Side.Vr => "VR", Side.Desktop => "Desktop", _ => "Companion app" };
        var size = shot is null ? "" : shot.Picture.Width > 0 ? $"{shot.Picture.Width}x{shot.Picture.Height}" : "not drawn";
        var caption = string.Join(" · ", new[] { side, tile.Colours, size }.Where(s => s.Length > 0));
        var inside = new StringBuilder();

        inside.Append("<figcaption><span class=\"label\">").Append(label).Append(" · </span>").Append(Html(caption))
            .Append(changed switch { true => "<span class=\"changed\">Changed</span>", false => "<span class=\"changed unseen\">Changed</span>", null => "" })
            .Append("</figcaption>");

        var error = shot?.Picture.Error;

        if (error is not null && (!boxError || spacers.Count == 0))
            return inside.Append("<p class=\"error\">").Append(Html(error)).Append("</p>").ToString();

        inside.Append("<div class=\"box\">");

        if (shot is null)
            inside.Append("<p class=\"new\">").Append(none).Append("</p>");
        else if (error is not null)
            inside.Append("<p class=\"error\">").Append(Html(error)).Append("</p>");
        else
            Picture(inside, tile, shot.Src, marks);

        foreach (var spacer in spacers)
            inside.Append("<img class=\"space\" style=\"").Append(StyleOf(tile, panel, spacer)).Append("\" src=\"").Append(Html(spacer.Src)).Append("\" alt=\"\">");

        return inside.Append("</div>").ToString();
    }

    /// <summary>
    /// The widest and the tallest of <paramref name="shots"/> as the board shows them, usually one picture. The first of
    /// equals wins, which is the base picture.
    /// </summary>
    private static List<Shot> Largest(Tile tile, Panel panel, IEnumerable<Shot?> shots)
    {
        var drawn = shots.OfType<Shot>().Where(s => s.Picture is { Error: null, Width: > 0 }).ToList();

        if (drawn.Count == 0)
            return [];

        var widest = drawn.MaxBy(s => Sizes.Shown(tile, panel, s.Picture.Width))!;
        var tallest = drawn.MaxBy(s => Sizes.Shown(tile, panel, s.Picture.Width) * s.Picture.Height / s.Picture.Width)!;

        return Sizes.Shown(tile, panel, widest.Picture.Width) * widest.Picture.Height / widest.Picture.Width
            >= Sizes.Shown(tile, panel, tallest.Picture.Width) * tallest.Picture.Height / tallest.Picture.Width
            ? [widest]
            : [widest, tallest];
    }

    /// <summary>
    /// What a figure holds, so the live refresh keeps it only while its own picture, the one holding its box open and its
    /// card marks have not changed.
    /// </summary>
    private static string Key(Tile tile, Panel panel, string own, Shot? other, string marks)
    {
        var key = other is { Picture.Error: null } ? $"{own}-{other.Picture.Hash}-{Shown(tile, panel, other.Picture.Width)}" : own;

        return marks.Length == 0 ? key : $"{key}-{Short(marks)}";
    }

    private static string Short(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..8];

    /// <summary>A tile's picture, with its card marks over it when it has any.</summary>
    private static void Picture(StringBuilder body, Tile tile, string src, string marks)
    {
        if (marks.Length > 0)
            body.Append("<div class=\"marked\">");

        body.Append("<img src=\"").Append(Html(src)).Append("\" alt=\"").Append(Html(tile.Name)).Append("\">");

        if (marks.Length > 0)
            body.Append(marks).Append("</div>");
    }

    /// <summary>The marks over <paramref name="picture"/>, placed in percent of it, so they follow the size slider and the enlarged view.</summary>
    private static string MarksOver(IEnumerable<CardMarking> marks, Drawn picture)
    {
        static string Percent(int pixels, int of) => (pixels * 100.0 / of).ToString("0.###", CultureInfo.InvariantCulture);

        return string.Concat(marks.Select(m =>
            $"<div class=\"mark is-{m.Label.ToLowerInvariant()}{(m.Gap ? " gap" : "")}\" style=\"left:{Percent(m.X, picture.Width)}%;top:{Percent(m.Y, picture.Height)}%;"
            + $"width:{Percent(m.Width, picture.Width)}%;height:{Percent(m.Height, picture.Height)}%\"><span>{Html(m.Label)}</span></div>"));
    }

    private static string Shown(Tile tile, Panel panel, int pixels)
        => Sizes.Shown(tile, panel, pixels).ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>The tab's name as the page's script knows it.</summary>
    private static string Slug(string name) => name.ToLowerInvariant().Replace(' ', '-');

    /// <summary>A tile's colour set as the page's script knows it; the companion's pictures have none and show with either choice.</summary>
    private static string ColoursKey(string colours) => colours == Names.ModbotColours ? "modbot" : colours == Names.VRChatColours ? "vrchat" : "";

    private static string Html(string text) => WebUtility.HtmlEncode(text);

    /// <summary>Names the page's own script and style, so a page that is open can tell its code changed and load again.</summary>
    private static readonly string PageId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Template)))[..12];

    private const string Template = """
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <title>Modbot UI board</title>
        <style>
        /* --scale is the size slider; --w on a tile is its width at 100 percent (Sizes.cs). */
        body { --scale: 1; background: #101010; color: #e6e6e6; font: 14px/1.4 system-ui, sans-serif; margin: 0; padding: 0 24px 48px; }
        header { position: sticky; top: 0; z-index: 5; display: flex; flex-wrap: wrap; align-items: center; gap: 8px 24px; padding: 10px 0; background: #101010; border-bottom: 1px solid #333; }
        h1 { font-size: 18px; margin: 0; }
        h3 { font-size: 15px; margin: 12px 0 6px; font-weight: 600; }
        .version { color: #888; }
        nav { display: flex; gap: 4px; }
        button { font: inherit; color: #ccc; background: #1c1c1c; border: 1px solid #333; border-radius: 6px; padding: 5px 12px; cursor: pointer; }
        button.on { background: #2f4a7a; border-color: #4a6fb0; color: #fff; }
        .size { display: flex; align-items: center; gap: 8px; color: #aaa; }
        output { min-width: 3.5em; }
        .page { display: flex; flex-wrap: wrap; align-items: flex-start; gap: 0 32px; }
        .page[hidden] { display: none; }
        .tiles, .pair { display: flex; gap: 16px; align-items: flex-start; }
        .tiles { flex-wrap: wrap; }
        body[data-look="modbot"] .pair[data-look="vrchat"], body[data-look="vrchat"] .pair[data-look="modbot"] { display: none; }
        .tile { margin: 0; }
        figcaption { color: #aaa; font-size: 12px; margin-bottom: 4px; }
        .tile.vr figcaption { color: #8fb4ff; }
        .tile.desktop figcaption { color: #9fd68f; }
        .tile.companion figcaption { color: #e0b080; }
        .tile img { display: block; box-sizing: border-box; width: calc(var(--w) * var(--scale) * 1px); height: auto; border: 1px solid #2c2c2c; cursor: zoom-in; }
        /* A slot is one tile's before and now. When one shows, both still lie in the same spot, so the slot keeps the larger size and a flip moves nothing. */
        .slot { display: grid; grid-auto-flow: column; gap: 16px; align-items: start; justify-items: start; }
        body[data-when="now"] .slot > *, body[data-when="before"] .slot > * { grid-area: 1 / 1; }
        body[data-when="now"] .slot > .before, body[data-when="before"] .slot > .now { visibility: hidden; }
        .box { display: grid; width: fit-content; background: #1c1c1c; }
        .box > * { grid-area: 1 / 1; place-self: start; }
        .box > .space { visibility: hidden; }
        .new { display: flex; align-items: center; justify-content: center; box-sizing: border-box; min-width: 60px; min-height: 40px; margin: 0; border: 1px solid #444; color: #888; }
        .box > .new { place-self: stretch; }
        /* Beside a picture the word takes no room of its own, so the box is the picture's size even when that is smaller than the word. */
        .box > .new:not(:only-child) { min-width: 0; min-height: 0; contain: size; }
        .changed { margin-left: 6px; padding: 0 5px; border: 1px solid #8a6d2f; border-radius: 4px; color: #e6c36a; }
        .changed.unseen { visibility: hidden; }
        /* Card marks over a whole-page picture: New and Removed in the New box's grey, Changed in the caption's amber. Clicks go through to the picture. */
        .marked { position: relative; }
        .mark { position: absolute; box-sizing: border-box; border: 2px solid #888; border-radius: 4px; color: #888; pointer-events: none; }
        .mark.is-changed { border-color: #8a6d2f; color: #e6c36a; }
        /* A label stands on its outline's top edge, off the card's header controls. It is low enough to stay inside the picture above the first card at a 20 percent size. */
        .mark span { position: absolute; bottom: 100%; right: 6px; padding: 0 4px; border: 1px solid; border-color: inherit; border-radius: 4px; background: #101010; font-size: 11px; line-height: 11px; white-space: nowrap; }
        .mark.gap { border-style: dashed; }
        .mark.gap span { top: 50%; bottom: auto; right: auto; left: 50%; transform: translate(-50%, -50%); }
        body[data-marks="off"] .mark { display: none; }
        figcaption .label { display: none; }
        body[data-when="both"] figcaption .label { display: inline; }
        .error { color: #ff7a7a; max-width: 480px; margin: 4px 0; }
        /* An error in a box held open by pictures takes their size, as the New box does. */
        .box > .error { place-self: stretch; box-sizing: border-box; max-width: none; margin: 0; padding: 8px; border: 1px solid #444; }
        .box > .error:not(:only-child) { contain: size; overflow: auto; }
        /* The switches stand on the row's heading line. The line takes the pictures' width and never widens the row. */
        .head { position: relative; display: flex; flex-wrap: wrap; align-items: flex-start; gap: 2px 12px; width: 0; min-width: 100%; margin: 12px 0 6px; }
        .head h3 { margin: 0; }
        .head .strip { flex: 1 1 140px; min-width: 0; }
        .head .strip.folded { flex: 0 0 auto; }
        body[data-pull="off"] .strip { display: none; }
        .strip { display: flex; flex-wrap: wrap; align-items: flex-end; gap: 4px; cursor: default; }
        .strip button { font-size: 12px; line-height: 16px; padding: 1px 8px; }
        /* A switch is a tab shape. Every position's name is in it, one on top of another, so a flip keeps its width. */
        .chip { position: relative; display: inline-flex; background: #1c1c1c; border: 1px solid #333; border-radius: 6px 6px 0 0; }
        .chip > button { background: none; border: 0; border-radius: 0; }
        .chip .flip { display: inline-flex; align-items: center; gap: 6px; }
        .chip > .x { padding: 1px 6px 1px 0; visibility: hidden; }
        .chip.lit { background: #2f4a7a; border-color: #4a6fb0; }
        .chip.lit > button { color: #fff; }
        .chip.lit > .x { visibility: visible; }
        .of { color: #888; }
        .chip.lit > .flip .of { color: #b8cbee; }
        /* The keys' row has a bar beside its name, in the page's margin, so it takes no room. */
        .row.current > .head::before { content: ''; position: absolute; left: -10px; top: 2px; width: 3px; height: 17px; border-radius: 2px; background: #4a6fb0; }
        .values { display: grid; text-align: left; }
        .values > * { grid-area: 1 / 1; white-space: nowrap; }
        .values > .unseen { visibility: hidden; }
        .caret::after { content: '\25BE'; }
        .chip.waiting > .flip, .chip.waiting > .flip .of { color: #666; }
        .chip.failed > .flip, .chip.failed > .flip .of { color: #ff7a7a; }
        .dot { width: 7px; height: 7px; border-radius: 50%; background: #e6c36a; }
        .chip > .dot { position: absolute; top: -3px; right: -3px; pointer-events: none; }
        .chip > .drawing { position: absolute; bottom: 100%; left: 6px; font-size: 9px; line-height: 10px; color: #888; pointer-events: none; }
        .gone .of, .gone-now .values, .option.gone .what { text-decoration: line-through; }
        .menu { position: absolute; top: 100%; left: -1px; z-index: 4; display: flex; flex-direction: column; min-width: 100%; padding: 4px; background: #1c1c1c; border: 1px solid #4a4a4a; border-radius: 0 6px 6px 6px; box-shadow: 0 6px 18px rgba(0, 0, 0, 0.6); }
        .strip .option { display: flex; align-items: center; gap: 6px; white-space: nowrap; text-align: left; }
        .menu .option { border-color: transparent; }
        .strip .option.on { background: #2f4a7a; border-color: #4a6fb0; color: #fff; }
        .strip .option:disabled { color: #666; cursor: default; }
        .strip .option.failed { color: #ff7a7a; }
        .option .number, .option .tag { color: #888; }
        .option .tag { margin-left: auto; font-size: 11px; }
        /* Every position of a switch in sight: in the enlarged view, in a listed row and in a folded row's list. */
        .group { display: flex; flex-wrap: wrap; align-items: center; gap: 4px; font-size: 12px; }
        .menu.all { width: max-content; max-width: min(460px, 90vw); max-height: 60vh; overflow: auto; gap: 6px; padding: 8px; }
        .menu.all .option { border-color: #333; }
        .menu.all .option.on { border-color: #4a6fb0; }
        #full { position: fixed; inset: 0; z-index: 10; display: flex; flex-direction: column; overflow: auto; background: rgba(0, 0, 0, 0.88); cursor: zoom-out; }
        #full[hidden] { display: none; }
        #full .bar { position: sticky; top: 0; left: 0; z-index: 3; display: flex; flex-wrap: wrap; align-items: center; align-self: flex-start; box-sizing: border-box; max-width: 100%; gap: 8px 24px; padding: 10px 24px; }
        body:not([data-pull="off"]) #full .bar:has(.group) { align-self: stretch; background: #101010; }
        #full .strip { align-items: center; gap: 6px 20px; }
        #full .middle { position: relative; flex: none; margin: auto; padding: 0 80px 24px; }
        /* A switch hung beside its card, on the picture's right edge. The rail takes no room; the picture's own padding does. */
        #full .rail { position: absolute; top: 0; left: 0; }
        #full .pin { position: absolute; z-index: 1; }
        #full .pin:has(.chip.open) { z-index: 2; }
        #full .name { margin: 0 0 8px; }
        #full img { display: block; max-width: none; }
        /* The arrow buttons stay at the middle of the edges while a tall picture scrolls; the right one keeps clear of the scroll bar. */
        #full .step { position: fixed; top: 50%; transform: translateY(-50%); padding: 20px 14px; font-size: 28px; line-height: 1; }
        #full .step[data-by="-1"] { left: 12px; }
        #full .step[data-by="1"] { right: 28px; }
        </style>
        </head>
        <body data-version="%VERSION%" data-page="%PAGE%">
        <div id="board">
        %BODY%</div>
        <div id="full" hidden>
        <div class="bar"><nav class="when"><button type="button" data-when="before">Before</button><button type="button" data-when="now">Now</button><button type="button" data-when="both">Both</button></nav><div class="strip"></div></div>
        <button type="button" class="step" data-by="-1" aria-label="Previous">&#8249;</button>
        <button type="button" class="step" data-by="1" aria-label="Next">&#8250;</button>
        <div class="middle"><h3 class="name"></h3><div class="pictures slot"></div></div>
        </div>
        <script>
        let version = document.body.dataset.version;

        // The tab, the colours choice, the before choice, the marks, Pull tabs and List switches, each tab's size and each row's switch position are kept in the browser; the live refresh swaps #board only, and show() puts them back on it.
        const KEY = 'modbot-ui-board';
        const LOOKS = ['modbot', 'vrchat', 'both'];
        const WHENS = ['before', 'now', 'both'];
        const state = { tab: '', look: 'vrchat', when: 'now', marks: true, pull: true, lists: {}, rowLists: {}, sizes: {}, flips: {} };
        // The keys' row, set below and marked by show().
        let cursor = '';

        try {
          const saved = JSON.parse(localStorage.getItem(KEY) || '{}');
          if (typeof saved.tab === 'string') state.tab = saved.tab;
          if (LOOKS.includes(saved.look)) state.look = saved.look;
          if (WHENS.includes(saved.when)) state.when = saved.when;
          if (typeof saved.marks === 'boolean') state.marks = saved.marks;
          if (saved.sizes && typeof saved.sizes === 'object') state.sizes = saved.sizes;
          if (saved.flips && typeof saved.flips === 'object') state.flips = saved.flips;
          if (typeof saved.pull === 'boolean') state.pull = saved.pull;
          if (saved.lists && typeof saved.lists === 'object') state.lists = saved.lists;
          if (saved.rowLists && typeof saved.rowLists === 'object') state.rowLists = saved.rowLists;
        } catch (e) { /* no storage, or something else is in it: start from the defaults */ }

        function save() {
          try { localStorage.setItem(KEY, JSON.stringify(state)); } catch (e) { /* no storage: the choice lasts until the page closes */ }
        }

        function show() {
          const pages = [...document.querySelectorAll('.page')];
          const page = pages.find(p => p.dataset.tab === state.tab) ?? pages[0];
          if (!page) return;
          state.tab = page.dataset.tab;
          const percent = Math.min(200, Math.max(20, Number(state.sizes[state.tab]) || Number(page.dataset.percent)));

          for (const p of pages) p.hidden = p !== page;
          for (const b of document.querySelectorAll('.tabs button')) b.classList.toggle('on', b.dataset.tab === state.tab);
          for (const b of document.querySelectorAll('.looks button')) b.classList.toggle('on', b.dataset.look === state.look);
          document.body.dataset.look = state.look;
          for (const b of document.querySelectorAll('.when button')) b.classList.toggle('on', b.dataset.when === state.when);
          document.body.dataset.when = state.when;
          document.getElementById('marks').classList.toggle('on', state.marks);
          document.body.dataset.marks = state.marks ? 'on' : 'off';
          document.getElementById('list').classList.toggle('on', !!state.lists[state.tab]);
          document.getElementById('pull').classList.toggle('on', state.pull);
          document.body.dataset.pull = state.pull ? 'on' : 'off';
          document.body.style.setProperty('--scale', percent / 100);
          document.getElementById('size').value = percent;
          document.getElementById('percent').textContent = percent + '%';
          for (const row of document.querySelectorAll('.row[data-row]')) apply(row);
          mark();
        }

        // Switches. A row with switches carries their positions and what each figure holds in each, and shows one position
        // at a time: state.flips has its key, none for the usual one.
        let openMenu = null; // the switch whose list is down: { row, id }
        const ALL = '*'; // the id of the folded strip's one switch

        function statesOf(row) { return row.states ??= JSON.parse(row.querySelector('script.states').textContent); }
        function rowOf(id) { return [...document.querySelectorAll('.row[data-row]')].find(r => r.dataset.row === id); }
        function switchOf(row, id) { return statesOf(row).switches.find(s => s.id === id); }
        function positionOf(row, key) { return statesOf(row).switches.flatMap(s => s.positions).find(p => p.key === key); }

        function wanted(row) {
          const key = state.flips[row.dataset.row];
          return typeof key === 'string' && positionOf(row, key) ? key : '';
        }

        // What a figure holds in a position, built once and apart from the page, which also loads its pictures.
        function viewOf(row, id, key) {
          const view = statesOf(row).views[id]?.[key];
          if (!view) return null;
          const cache = row.nodes ??= new Map();
          const at = id + ' ' + key;
          if (!cache.has(at)) {
            const holder = document.createElement('div');
            holder.innerHTML = view.html;
            cache.set(at, { style: view.style, nodes: [...holder.childNodes] });
            // A picture that failed to load is forgotten, so the next flip to this position asks for it again.
            for (const img of holder.querySelectorAll('img')) img.addEventListener('error', () => cache.delete(at), { once: true });
          }
          return cache.get(at);
        }

        // A position still being drawn leaves the figures as they are.
        function apply(row) {
          const key = wanted(row);
          if (!positionOf(row, key)?.drawing) {
            for (const figure of row.querySelectorAll('figure')) {
              if ((figure.dataset.shown ?? '') === key) continue;
              const view = viewOf(row, figure.dataset.id, key);
              if (!view) continue;
              figure.replaceChildren(...view.nodes);
              figure.setAttribute('style', view.style);
              figure.dataset.shown = key;
            }
          }
          strip(row);
        }

        function make(tag, name, text) {
          const element = document.createElement(tag);
          if (name) element.className = name;
          if (text !== undefined) element.textContent = text;
          if (tag === 'button') element.type = 'button';
          return element;
        }

        // The switch's position on show. A switch only the before pictures have shows none until one is picked.
        function currentOf(row, sw) { return sw.positions.find(p => p.key === wanted(row)) ?? (sw.removed ? null : sw.positions[0]); }

        // Two positions toggle; more, or any that only the before pictures have, open a list.
        function listed(sw) { return sw.positions.length !== 2 || sw.positions.some(p => p.removed); }

        function option(sw, position, current, number) {
          const button = make('button', 'option');
          button.dataset.switch = sw.id;
          button.dataset.key = position.key;
          button.classList.toggle('on', position === current);
          button.classList.toggle('gone', position.removed);
          button.classList.toggle('failed', !!position.error);
          button.disabled = position.drawing;
          if (number) button.append(make('span', 'number', number));
          button.append(make('span', 'what', position.name));
          // Every switch's first position is the one base picture, so no switch is marked for it: its caption says Changed.
          if (position.key && position.differs) button.append(make('span', 'dot'));
          if (position.drawing || position.removed) button.append(make('span', 'tag', position.removed ? 'Removed' : 'drawing'));
          return button;
        }

        function cross() {
          const button = make('button', 'x', '×');
          button.setAttribute('aria-label', 'Reset');
          return button;
        }

        function chip(row, sw) {
          const current = currentOf(row, sw);
          const lit = wanted(row) !== '' && !!current && current.key === wanted(row);
          const list = listed(sw);
          const waiting = lit ? current.drawing : !list && sw.positions[1].drawing;
          const open = openMenu?.row === row.dataset.row && openMenu.id === sw.id;
          const chip = make('span', 'chip');
          chip.dataset.switch = sw.id;
          // A toggle has no list to show a failed position in, so the switch says so before it is flipped.
          const failed = current?.error || (!list && sw.positions[1].error);
          for (const [name, on] of [['lit', lit], ['gone', sw.removed], ['gone-now', current?.removed], ['waiting', waiting], ['failed', failed], ['open', open]])
            chip.classList.toggle(name, !!on);

          const flip = make('button', 'flip');
          flip.dataset.switch = sw.id;
          const values = make('span', 'values');
          for (const position of sw.positions) values.append(make('span', position === current ? '' : 'unseen', position.name));
          if (sw.removed) values.append(make('span', current ? 'unseen' : '', 'Removed'));
          flip.append(make('span', 'of', sw.name), values);
          if (list) flip.append(make('span', 'caret'));
          chip.append(flip, cross());
          if (current?.key && current.differs) chip.append(make('span', 'dot'));
          if (waiting) chip.append(make('span', 'drawing', 'drawing'));

          if (open) {
            const menu = make('div', 'menu');
            menu.append(...sw.positions.map((position, i) => option(sw, position, current, i + 1)));
            chip.append(menu);
          }
          return chip;
        }

        // A row lists every position when its own List says so, else when the tab's does.
        function listOn(row) { return state.rowLists[row.dataset.row] ?? !!state.lists[row.closest('.page').dataset.tab]; }

        // A row narrower than this, or a strip that would take more than two lines, folds into one switch.
        const NARROW = 320;
        const TWO_LINES = 46;

        function strip(row) {
          const holder = row.querySelector('.strip');
          const list = listOn(row);
          const toggle = make('button', 'as-list', 'List');
          toggle.classList.toggle('on', list);
          holder.classList.remove('folded');
          holder.replaceChildren(...(list ? groups(row) : statesOf(row).switches.map(sw => chip(row, sw))), toggle);

          // A hidden page has no sizes to go by; show() comes back to it.
          const head = holder.parentElement;
          if (list || !head.clientWidth || (head.clientWidth >= NARROW && head.offsetHeight <= TWO_LINES)) return;
          holder.classList.add('folded');
          holder.replaceChildren(foldedChip(row), toggle);

          // Its list stays inside the window.
          const menu = holder.querySelector('.menu');
          const over = menu ? menu.getBoundingClientRect().right - (document.documentElement.clientWidth - 8) : 0;
          if (over > 0) menu.style.left = -(over + 1) + 'px';
        }

        // The whole strip as one switch, which opens every position of every switch.
        function foldedChip(row) {
          const key = wanted(row);
          const current = key ? positionOf(row, key) : null;
          const open = openMenu?.row === row.dataset.row && openMenu.id === ALL;
          const chip = make('span', 'chip');
          for (const [name, on] of [['lit', key], ['waiting', current?.drawing], ['failed', current?.error], ['open', open]])
            chip.classList.toggle(name, !!on);

          const flip = make('button', 'flip');
          const count = 1 + statesOf(row).switches.flatMap(s => s.positions).filter(p => p.key).length;
          flip.append(make('span', 'of', 'States'), make('span', '', count), make('span', 'caret'));
          chip.append(flip, cross());
          if (current?.differs) chip.append(make('span', 'dot'));
          if (current?.drawing) chip.append(make('span', 'drawing', 'drawing'));

          if (open) {
            const menu = make('div', 'menu all');
            menu.append(...groups(row));
            chip.append(menu);
          }
          return chip;
        }

        // Every position of every switch, in sight.
        function groups(row) {
          return statesOf(row).switches.map(sw => {
            const current = currentOf(row, sw);
            const group = make('span', sw.removed ? 'group gone' : 'group');
            group.dataset.switch = sw.id;
            group.append(make('span', 'of', sw.name), ...sw.positions.map(position => option(sw, position, current)));
            // A switch only the before pictures have has no usual position to click, so a cross goes back.
            if (sw.removed && current) group.append(cross());
            return group;
          });
        }

        // The cards of a whole-page picture by its address: a list, null when it has none, undefined while the file is on its way.
        const layouts = new Map();

        function cardsOf(src) {
          const file = src.replace(/\.png(\?|$)/, '.layout.json$1');
          if (layouts.has(file)) return layouts.get(file);
          layouts.set(file, undefined);
          fetch(file).then(r => r.ok ? r.json() : null).catch(() => null).then(cards => {
            layouts.set(file, Array.isArray(cards) ? cards : null);
            if (!document.getElementById('full').hidden) fullStrip();
          });
          return undefined;
        }

        // The enlarged view has room for every position of every switch, so it has no lists to open. A switch that names a card
        // of the picture on show hangs beside that card as its chip; the others stay here, every position in sight.
        function fullStrip() {
          const full = document.getElementById('full');
          const middle = full.querySelector('.middle');
          const holder = full.querySelector('.strip');
          const row = figureOf(fullTile)?.closest('.row[data-row]');
          const img = middle.querySelector(`.pictures .${state.when === 'before' ? 'before' : 'now'} img:not(.space)`);
          const named = row ? statesOf(row).switches.filter(s => s.card && img) : [];
          const cards = named.length ? cardsOf(img.getAttribute('src')) : null;
          const pins = named.flatMap(sw => { const card = cards?.find(c => c.Name === sw.card); return card ? [{ sw, card }] : []; });
          // Until the layout file is in, those switches wait, so they do not flash in the header.
          // A flip to a picture whose layout is still on its way keeps the rail and the header as they were until it lands,
          // but only a rail of this tile: another tile's rail is not kept.
          if (cards === undefined && middle.querySelector('.rail')?.dataset.tile === fullTile) return;
          const away = new Set(cards === undefined ? named.map(s => s.id) : pins.map(p => p.sw.id));

          holder.dataset.row = row?.dataset.row ?? '';
          holder.replaceChildren(...(row ? groups(row).filter(g => !away.has(g.dataset.switch)) : []));
          middle.querySelector('.rail')?.remove();
          middle.style.paddingRight = '';
          if (!pins.length) return;

          // A picture not yet loaded has no size to place them by.
          if (!img.naturalHeight) { img.addEventListener('load', fullStrip, { once: true }); return; }
          const rail = make('div', 'rail');
          rail.dataset.tile = fullTile;
          for (const { sw, card } of pins.sort((a, b) => a.card.Y - b.card.Y)) {
            const pin = make('div', 'pin strip');
            pin.dataset.row = row.dataset.row;
            pin.dataset.top = card.Y;
            pin.dataset.bottom = card.Y + card.Height;
            pin.append(chip(row, sw));
            rail.append(pin);
          }
          middle.append(rail);

          // The card rectangles are in the picture's pixels; the picture is shown at its own size or near it.
          const at = middle.getBoundingClientRect();
          const shown = img.getBoundingClientRect();
          const scale = shown.height / img.naturalHeight;
          const left = shown.right - at.left + 10;
          for (const pin of rail.children) {
            pin.style.left = left + 'px';
            pin.dataset.top = shown.top - at.top + pin.dataset.top * scale;
            pin.dataset.bottom = shown.top - at.top + pin.dataset.bottom * scale;
          }
          middle.style.paddingRight = Math.max(80, Math.max(...[...rail.children].map(p => p.offsetWidth)) + 24) + 'px';
          placePins();
        }

        // Each switch level with its card's top, held inside the view while its card is, and pushed down from the one above.
        function placePins() {
          const full = document.getElementById('full');
          const rail = full.querySelector('.rail');
          if (!rail) return;
          const at = full.querySelector('.middle').getBoundingClientRect();
          const free = full.querySelector('.bar').getBoundingClientRect().bottom + 6;
          let floor = -Infinity;
          for (const pin of rail.children) {
            const high = at.top + Number(pin.dataset.top);
            const low = at.top + Number(pin.dataset.bottom) - pin.offsetHeight;
            const y = Math.max(floor, high, Math.min(Math.max(high, free), low));
            pin.style.top = (y - at.top) + 'px';
            floor = y + pin.offsetHeight + 4;
          }
        }

        document.getElementById('full').addEventListener('scroll', placePins);

        // A list that opens or closes on a pinned switch is in the enlarged view too.
        function redraw(row) {
          strip(row);
          if (!document.getElementById('full').hidden && figureOf(fullTile)?.closest('.row') === row) fullStrip();
        }

        function closeMenu() {
          const row = openMenu && rowOf(openMenu.row);
          openMenu = null;
          if (row) redraw(row);
        }

        function pick(id, key) {
          if (key) state.flips[id] = key;
          else delete state.flips[id];
          closeMenu();
          save();
          const row = rowOf(id);
          if (row) apply(row);
          if (!document.getElementById('full').hidden) fill();
        }

        function stripClick(holder, button) {
          const id = holder.closest('.row')?.dataset.row ?? holder.dataset.row;
          const row = rowOf(id);
          if (!button || !row) return;
          if (button.classList.contains('option')) { pick(id, button.dataset.key); return; }
          if (button.classList.contains('x')) { pick(id, ''); return; }
          if (button.classList.contains('as-list')) {
            state.rowLists[id] = !listOn(row);
            openMenu = null;
            save();
            redraw(row);
            return;
          }

          // The folded strip's switch names none.
          const sw = button.dataset.switch ? switchOf(row, button.dataset.switch) : { id: ALL };
          if (!sw) return;
          if (sw.id === ALL || listed(sw)) {
            openMenu = openMenu?.row === id && openMenu.id === sw.id ? null : { row: id, id: sw.id };
            redraw(row);
            return;
          }
          const other = sw.positions[1];
          if (wanted(row) === other.key) pick(id, '');
          else if (!other.drawing) pick(id, other.key);
        }

        // The pointer coming onto a switch loads its positions' pictures, so a flip shows at once.
        function preload(holder) {
          const strip = holder.closest('.strip');
          const row = rowOf(strip.closest('.row')?.dataset.row ?? strip.dataset.row);
          if (!row) return;
          const switches = holder.dataset.switch ? [switchOf(row, holder.dataset.switch)].filter(Boolean) : statesOf(row).switches;
          for (const position of switches.flatMap(s => s.positions).filter(p => !p.drawing))
            for (const figure of row.querySelectorAll('figure')) viewOf(row, figure.dataset.id, position.key);
        }

        // The wheel over a switch steps through its positions; over the folded one, through all the row's states.
        let turned = 0;

        document.addEventListener('wheel', e => {
          const chip = e.target instanceof Element ? e.target.closest('.chip') : null;
          if (!chip || e.ctrlKey || !e.deltaY || e.target.closest('.menu')) return;
          e.preventDefault();
          if (e.timeStamp - turned < 80) return; // a touchpad sends a stream of these
          turned = e.timeStamp;

          const row = chip.closest('.row') ?? rowOf(chip.closest('.strip')?.dataset.row);
          if (!row) return;
          const sw = chip.dataset.switch ? switchOf(row, chip.dataset.switch) : null;
          const keys = sw
            ? [...(sw.removed ? [''] : []), ...sw.positions.filter(p => !p.drawing).map(p => p.key)]
            : keysOf(row);
          const at = Math.max(0, keys.indexOf(wanted(row)));
          pick(row.dataset.row, keys[(at + Math.sign(e.deltaY) + keys.length) % keys.length]);
        }, { passive: false });

        // The enlarged view: the tile's before picture, its now picture or both, as the choice says. It holds copies, so a live refresh leaves it as it is.
        let fullTile = '';

        function figureOf(id) { return [...document.querySelectorAll('figure')].find(f => f.dataset.id === id); }

        // Both are always put in, as on the page: the one not chosen is unseen and holds its place.
        function fill() {
          const box = document.querySelector('#full .pictures');
          box.replaceChildren();
          document.querySelector('#full .name').textContent = figureOf(fullTile)?.closest('.slot').dataset.name ?? '';

          for (const when of ['before', 'now']) {
            const figure = figureOf(when === 'before' ? 'before/' + fullTile : fullTile);
            if (!figure) continue;
            const item = document.createElement('div');
            item.className = when;
            item.append(figure.querySelector('figcaption').cloneNode(true));
            const picture = figure.querySelector('.box');
            if (picture) item.append(picture.cloneNode(true));
            box.append(item);
          }

          // After the pictures, which the switches hung beside their cards are placed by.
          fullStrip();
        }

        // The previous (-1) or next (1) picture of the open tab, in the order the tiles show; those the colours choice hides are skipped.
        function step(by) {
          const tiles = [...document.querySelectorAll('.page:not([hidden]) .slot')]
            .filter(slot => slot.getClientRects().length > 0)
            .map(slot => slot.querySelector('figure.now').dataset.id);
          const at = tiles.indexOf(fullTile);
          if (at < 0) return;
          fullTile = tiles[(at + by + tiles.length) % tiles.length];
          fill();
          document.getElementById('full').scrollTo(0, 0);
        }

        // The keys' row (cursor) is the one the pointer was last moved over, or the one a key moved to; '' is a row without switches.
        let pointerAt = '';

        function mark() {
          for (const row of document.querySelectorAll('.row[data-row]')) row.classList.toggle('current', row.dataset.row === cursor);
        }

        // In the enlarged view it is the row of the picture on show.
        function currentRow() {
          if (!document.getElementById('full').hidden) return figureOf(fullTile)?.closest('.row[data-row]') ?? null;
          const row = rowOf(cursor);
          return row && !row.closest('.page').hidden ? row : null;
        }

        // The open tab's rows with switches; those the colours choice empties are skipped.
        function rowsOnShow() {
          return [...document.querySelectorAll('.page:not([hidden]) .row[data-row]')]
            .filter(row => [...row.querySelectorAll('.slot')].some(slot => slot.getClientRects().length > 0));
        }

        // A row's states in one line: the usual one, then each switch's others. A position still being drawn is left out.
        function keysOf(row) {
          return ['', ...statesOf(row).switches.flatMap(s => s.positions).filter(p => p.key && !p.drawing).map(p => p.key)];
        }

        // Puts a row in a state. Going to another row brings it into view, and its picture into the enlarged view.
        function goTo(row, key, move) {
          const full = document.getElementById('full');
          cursor = row.dataset.row;
          if (move && !full.hidden && figureOf(fullTile)?.closest('.row') !== row) {
            const slot = [...row.querySelectorAll('.slot')].find(s => s.getClientRects().length > 0);
            fullTile = slot.querySelector('figure.now').dataset.id;
            full.scrollTo(0, 0);
          }
          pick(cursor, key);
          mark();
          if (!move) return;
          const top = document.querySelector('header').offsetHeight + 8;
          const box = row.getBoundingClientRect();
          if (box.top < top || box.bottom > innerHeight) window.scrollBy(0, box.top - top);
        }

        // The next (1) or previous (-1) state. Past a row's last it goes back to the usual one and on to the next row;
        // back from the usual one it goes to the row before, at its last.
        function stepState(by) {
          const row = currentRow();
          if (!row) return;
          const keys = keysOf(row);
          const at = Math.max(0, keys.indexOf(wanted(row))) + by;
          if (at >= 0 && at < keys.length) { goTo(row, keys[at], false); return; }

          const rows = rowsOnShow();
          const here = rows.indexOf(row);
          if (here < 0) return;
          const other = rows[(here + by + rows.length) % rows.length];
          if (by > 0) pick(row.dataset.row, '');
          goTo(other, by > 0 ? '' : keysOf(other).at(-1), other !== row);
        }

        // The next or previous state on the tab that is not as the before pictures have it.
        function jump(by) {
          const all = rowsOnShow().flatMap(row => keysOf(row).map(key => {
            const position = key ? positionOf(row, key) : null;
            return { row, key, changed: position ? position.differs || position.removed : statesOf(row).changed };
          }));
          const row = currentRow();
          let from = all.findIndex(s => s.row === row && s.key === wanted(row));
          if (from < 0) from = by > 0 ? -1 : all.length;

          for (let i = 1; i <= all.length; i++) {
            const next = all[(((from + by * i) % all.length) + all.length) % all.length];
            if (next.changed) { goTo(next.row, next.key, true); return; }
          }
        }

        function typing(target) {
          return target instanceof Element && !!target.closest('input:not([type=range]), textarea, select, [contenteditable]');
        }

        document.addEventListener('pointermove', e => {
          // Only the pointer really moving picks a row, not the page scrolling under it.
          const at = e.screenX + ' ' + e.screenY;
          if (at === pointerAt) return;
          pointerAt = at;
          const row = e.target instanceof Element ? e.target.closest('.row') : null;
          if (!row) return;
          cursor = row.dataset.row ?? '';
          mark();
        });

        document.addEventListener('click', e => {
          const from = e.target instanceof Element ? e.target : null;
          const tab = from?.closest('.tabs button');
          const look = from?.closest('.looks button');
          const when = from?.closest('.when button');
          const keepBefore = from?.closest('#save-before');
          const marks = from?.closest('#marks');
          const listAll = from?.closest('#list');
          const pull = from?.closest('#pull');
          const picture = from?.closest('.tile img');
          const full = document.getElementById('full');
          const arrow = from?.closest('#full .step');
          const switches = from?.closest('.strip');
          const button = from?.closest('button');

          // A click anywhere else closes a switch's list.
          if (openMenu && !from?.closest('.chip.open')) closeMenu();

          // A click on the switches flips, and leaves the enlarged view open.
          if (switches) stripClick(switches, button);
          else if (!full.hidden) {
            if (when) { state.when = when.dataset.when; save(); show(); fill(); }
            else if (arrow) step(Number(arrow.dataset.by));
            else full.hidden = true;
          }
          else if (tab) { state.tab = tab.dataset.tab; save(); show(); window.scrollTo(0, 0); }
          else if (look) { state.look = look.dataset.look; save(); show(); }
          else if (when) { state.when = when.dataset.when; save(); show(); }
          else if (marks) { state.marks = !state.marks; save(); show(); }
          else if (listAll) {
            // The tab's List takes over from each of its rows' own.
            state.lists[state.tab] = !state.lists[state.tab];
            for (const row of document.querySelectorAll('.page:not([hidden]) .row[data-row]')) delete state.rowLists[row.dataset.row];
            save();
            show();
          }
          else if (pull) { state.pull = !state.pull; save(); show(); }
          else if (keepBefore) saveBefore();
          else if (picture) { fullTile = picture.closest('figure').dataset.id.replace(/^before\//, ''); full.hidden = false; fill(); }
        });

        document.addEventListener('input', e => {
          if (e.target.id !== 'size') return;
          state.sizes[state.tab] = Number(e.target.value);
          save();
          show();
        });

        document.addEventListener('pointerover', e => {
          const holder = e.target instanceof Element ? e.target.closest('.chip, .group') : null;
          if (holder) preload(holder);
        });

        window.addEventListener('resize', () => { for (const row of document.querySelectorAll('.row[data-row]')) strip(row); placePins(); });

        document.addEventListener('keydown', e => {
          if (openMenu && /^[1-9]$/.test(e.key) && !e.ctrlKey && !e.altKey && !e.metaKey) {
            const row = rowOf(openMenu.row);
            const position = row && switchOf(row, openMenu.id)?.positions[Number(e.key) - 1];
            if (position && !position.drawing) { e.preventDefault(); pick(openMenu.row, position.key); }
          }
          else if (e.key === 'Escape' && openMenu) closeMenu();
          else if (e.key === 'Escape') document.getElementById('full').hidden = true;
          else if ((e.key === 'ArrowLeft' || e.key === 'ArrowRight') && !document.getElementById('full').hidden
            && !e.ctrlKey && !e.altKey && !e.metaKey) {
            e.preventDefault();
            step(e.key === 'ArrowLeft' ? -1 : 1);
          }
          // AltGr types [ and ] on some layouts, and Windows reports it as Ctrl and Alt together.
          else if (((e.ctrlKey || e.altKey) && !(e.ctrlKey && e.altKey && (e.key === '[' || e.key === ']'))) || e.metaKey || typing(e.target)) return;
          else if ((e.key === 'b' || e.key === 'B') && !e.repeat) {
            state.when = state.when === 'now' ? 'before' : 'now';
            save();
            show();
            if (!document.getElementById('full').hidden) fill();
          }
          else if (e.key === '[' || e.key === ']') { e.preventDefault(); stepState(e.key === ']' ? 1 : -1); }
          else if (e.key === '0') { const row = currentRow(); if (row) goTo(row, '', false); }
          else if (e.key === 'n' || e.key === 'N') { e.preventDefault(); jump(e.shiftKey ? -1 : 1); }
        });

        // The tool copies the pictures, then draws again, and the live refresh brings the new before pictures in.
        async function saveBefore() {
          if (!confirm('Replace the before pictures?')) return;
          try {
            const answer = await fetch('save-before', { method: 'POST' });
            if (answer.status === 409) { alert('The board is still drawing. Try again when it is done.'); return; }
            if (!answer.ok) throw new Error();
          } catch (e) { alert('Could not save the before pictures.'); }
        }

        async function refresh() {
          const html = await (await fetch('board.html?t=' + Date.now(), { cache: 'no-store' })).text();
          const doc = new DOMParser().parseFromString(html, 'text/html');
          if (doc.body.dataset.page !== document.body.dataset.page) { location.reload(); return; }
          const next = doc.getElementById('board');
          const before = new Map([...document.querySelectorAll('figure')].map(f => [f.dataset.id, f]));
          const loading = [];
          const keep = [];
          const load = from => {
            for (const img of from.querySelectorAll('img'))
              loading.push(new Promise(done => { const p = new Image(); p.onload = p.onerror = done; p.src = img.getAttribute('src'); }));
          };

          for (const figure of next.querySelectorAll('figure')) {
            const old = before.get(figure.dataset.id);
            const row = figure.closest('.row[data-row]');
            const key = row ? wanted(row) : '';
            // A flipped figure whose position is being drawn again stays as it is until the position is back.
            if (old && key && old.dataset.shown === key && positionOf(row, key).drawing) old.dataset.hash = figure.dataset.hash;
            if (old && old.dataset.hash === figure.dataset.hash) { keep.push([figure, old]); continue; }
            load(figure);
            const view = key && statesOf(row).views[figure.dataset.id]?.[key];
            if (view) {
              const apart = document.createElement('template');
              apart.innerHTML = view.html;
              load(apart.content);
            }
          }

          await Promise.all(loading);
          // A kept picture takes the new size and caption, which can change while its picture does not. A flipped one has its position's.
          for (const [figure, old] of keep) {
            if (!old.dataset.shown) {
              old.setAttribute('style', figure.getAttribute('style') || '');
              old.querySelector('figcaption').innerHTML = figure.querySelector('figcaption').innerHTML;
            }
            figure.replaceWith(old);
          }
          document.getElementById('board').replaceWith(next);
          version = doc.body.dataset.version;
          // A layout file that was missing or failed is asked for again: the draw that came now may have it.
          for (const [file, cards] of layouts) if (cards === null) layouts.delete(file);
          show();
        }

        async function poll() {
          try {
            const manifest = await (await fetch('manifest.json?t=' + Date.now() + '&tab=' + encodeURIComponent(state.tab), { cache: 'no-store' })).json();
            if (manifest.version !== version) await refresh();
          } catch (e) { /* the file is being written, or the tool is not running: try again */ }
          setTimeout(poll, 3000);
        }

        show();
        if (location.protocol.startsWith('http')) poll();
        </script>
        </body>
        </html>
        """;
}
