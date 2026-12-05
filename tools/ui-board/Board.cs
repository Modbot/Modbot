using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Modbot.UiBoard;

/// <summary>
/// Draws every tile in <see cref="Names"/> into a folder and writes the board page and
/// <c>manifest.json</c> beside the pictures. The manifest is written last, so a page that sees a new
/// version finds every picture in place.
/// </summary>
internal static class Board
{
    internal sealed record Drawn(int Width, int Height, string Hash, string? Error);

    private sealed record Manifest(Dictionary<string, Drawn> Tiles);

    /// <summary>A file in the board folder while a draw is under way: left behind, the pictures and the manifest may not match.</summary>
    public const string Unfinished = "drawing.unfinished";

    /// <summary>The tiles a draw's <c>manifest.json</c> in <paramref name="folder"/> names.</summary>
    public static Dictionary<string, Drawn> ReadManifest(string folder)
        => JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(folder, "manifest.json")), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })?.Tiles
            ?? throw new JsonException("The manifest names no tiles.");

    /// <summary>
    /// Draws every tile. A tile that fails shows why on the board instead of a picture; the rest still draw. Returns how many failed.
    /// With <paramref name="saveBefore"/> the pictures just drawn then become the before pictures; when they cannot, it says why
    /// and returns at least 1.
    /// </summary>
    public static int Render(string folder, bool saveBefore)
    {
        Directory.CreateDirectory(folder);
        Before.Seed(folder);

        var draws = Surfaces.All();
        var drawn = new Dictionary<string, Drawn>();
        var failed = 0;
        var unfinished = Path.Combine(folder, Unfinished);

        File.WriteAllText(unfinished, "");

        foreach (var tile in Names.Tiles)
        {
            var path = Path.Combine(folder, tile.Id + ".png");

            try
            {
                using var picture = draws[tile.Id]();
                using var bytes = new MemoryStream();
                picture.Save(bytes);
                var data = bytes.ToArray();

                // Written only when it changed, so a file watcher or a browser sees nothing for an unchanged picture.
                if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(data))
                    File.WriteAllBytes(path, data);

                drawn[tile.Id] = new Drawn(picture.PixelSize.Width, picture.PixelSize.Height, Convert.ToHexString(SHA256.HashData(data))[..12], null);
                Console.WriteLine($"  {tile.Id}.png {picture.PixelSize.Width}x{picture.PixelSize.Height}");
            }
            catch (Exception ex)
            {
                failed++;
                drawn[tile.Id] = new Drawn(0, 0, "error-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ex.Message)))[..8], ex.GetType().Name + ": " + ex.Message);
                Console.Error.WriteLine($"  {tile.Id} failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        var version = WritePage(folder, drawn);
        var notSaved = false;

        File.Delete(unfinished);

        // The before pictures are a copy of what was just written, and the page then shows them: written again.
        if (saveBefore)
        {
            try
            {
                Before.Save(folder);
                version = WritePage(folder, drawn);
            }
            catch (Exception ex)
            {
                notSaved = true;
                Console.Error.WriteLine($"Could not save the before pictures: {ex.Message}");
            }
        }

        Console.WriteLine($"Board {version}: {drawn.Count - failed} of {drawn.Count} pictures drawn into {folder}");
        return notSaved ? Math.Max(failed, 1) : failed;
    }

    /// <summary>Writes <c>board.html</c>, then <c>manifest.json</c>, and returns the version both carry.</summary>
    private static string WritePage(string folder, Dictionary<string, Drawn> drawn)
    {
        // The page is part of the version, so a change to a tab, a size or the page's own script shows too.
        var body = Body(folder, drawn);
        var version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join('|', Names.Tiles.Select(t => $"{t.Id}={drawn[t.Id].Hash}")) + body + Template)))[..12];

        WriteAtomic(Path.Combine(folder, "board.html"), Template.Replace("%BODY%", body).Replace("%VERSION%", version).Replace("%PAGE%", PageId));
        WriteAtomic(Path.Combine(folder, "manifest.json"), JsonSerializer.Serialize(new
        {
            version,
            tiles = drawn.ToDictionary(p => p.Key, p => new { p.Value.Width, p.Value.Height, p.Value.Hash, p.Value.Error }),
        }));

        return version;
    }

    private static void WriteAtomic(string path, string text)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>The page inside <c>#board</c>: the header (tabs, colours switch, before switch, size slider) and one page per tab. The live refresh swaps all of it.</summary>
    private static string Body(string folder, Dictionary<string, Drawn> drawn)
    {
        var body = new StringBuilder();
        var beforeFolder = Path.Combine(folder, Before.Folder);
        var before = ReadBefore(beforeFolder);

        body.Append("<header><h1>Modbot UI board</h1><span class=\"version\">Version <span id=\"version\">%VERSION%</span></span>\n<nav class=\"tabs\">");

        foreach (var tab in Names.Tabs)
            body.Append("<button type=\"button\" data-tab=\"").Append(Slug(tab.Name)).Append("\">").Append(Html(tab.Name)).Append("</button>");

        body.Append("</nav>\n<nav class=\"looks\">")
            .Append("<button type=\"button\" data-look=\"modbot\">").Append(Html(Names.ModbotColours)).Append("</button>")
            .Append("<button type=\"button\" data-look=\"vrchat\">").Append(Html(Names.VRChatColours)).Append("</button>")
            .Append("<button type=\"button\" data-look=\"both\">Both</button></nav>\n")
            .Append("<nav class=\"when\">")
            .Append("<button type=\"button\" data-when=\"before\">Before</button>")
            .Append("<button type=\"button\" data-when=\"now\">Now</button>")
            .Append("<button type=\"button\" data-when=\"both\">Both</button></nav>\n")
            .Append("<button type=\"button\" id=\"save-before\">Save as before</button>\n")
            .Append("<label class=\"size\">Size <input id=\"size\" type=\"range\" min=\"20\" max=\"200\" step=\"5\"> <output id=\"percent\"></output></label></header>\n");

        foreach (var tab in Names.Tabs)
        {
            body.Append("<section class=\"page\" data-tab=\"").Append(Slug(tab.Name)).Append("\" data-percent=\"").Append(tab.DefaultPercent).Append("\">\n");

            foreach (var row in tab.Rows)
            {
                body.Append("<section class=\"row\"><h3>").Append(Html(row.Name)).Append("</h3><div class=\"tiles\">\n");

                // The tiles of one colour set stay together, so the VR picture and the desktop one of a surface are side by side.
                foreach (var pair in row.Tiles.GroupBy(t => t.Colours))
                {
                    body.Append("<div class=\"pair\" data-look=\"").Append(ColoursKey(pair.Key)).Append("\">");

                    foreach (var tile in pair)
                    {
                        // A picture named in the before manifest but missing, or one that had failed to draw, counts as none.
                        var old = before.TryGetValue(tile.Id, out var o) && o is { Error: null } &&File.Exists(Path.Combine(beforeFolder, tile.Id + ".png")) ? o : null;

                        BeforeFigure(body, tile, tab.Panel, old, drawn[tile.Id]);
                        Figure(body, tile, tab.Panel, drawn[tile.Id]);
                    }

                    body.Append("</div>\n");
                }

                body.Append("</div></section>\n");
            }

            body.Append("</section>\n");
        }

        return body.ToString();
    }

    /// <summary>The before pictures' tiles. None when there are none, or their manifest cannot be read: the draw carries on.</summary>
    private static Dictionary<string, Drawn> ReadBefore(string folder)
    {
        if (!File.Exists(Path.Combine(folder, "manifest.json")))
            return [];

        try
        {
            return ReadManifest(folder);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not read the before pictures: {ex.Message}");
            return [];
        }
    }

    private static void Figure(StringBuilder body, Tile tile, Panel panel, Drawn d)
    {
        var size = d.Width > 0 ? $"{d.Width}x{d.Height}" : "not drawn";

        OpenFigure(body, tile, "now", tile.Id, d.Hash, "--w:" + Shown(tile, panel, d.Width), "Now", size);

        if (d.Error is { } error)
            body.Append("<p class=\"error\">").Append(Html(error)).Append("</p>");

        if (d.Error is null)
            Picture(body, tile, $"{tile.Id}.png?h={d.Hash}");

        body.Append("</figure>\n");
    }

    /// <summary>The tile's before picture, or a "New" box as big as the picture it has now when there is none.</summary>
    private static void BeforeFigure(StringBuilder body, Tile tile, Panel panel, Drawn? old, Drawn now)
    {
        var id = $"{Before.Folder}/{tile.Id}";

        if (old is null)
        {
            var style = "--w:" + Shown(tile, panel, now.Width) + (now.Height > 0 ? $";--ratio:{now.Width}/{now.Height}" : "");

            OpenFigure(body, tile, "before", id, "new", style, "Before", "");
            body.Append("<p class=\"new\">New</p></figure>\n");
            return;
        }

        OpenFigure(body, tile, "before", id, old.Hash, "--w:" + Shown(tile, panel, old.Width), "Before", $"{old.Width}x{old.Height}");
        Picture(body, tile, $"{id}.png?h={old.Hash}");
        body.Append("</figure>\n");
    }

    /// <summary>A figure's start and caption. <paramref name="label"/> (Before or Now) shows only when both are up.</summary>
    private static void OpenFigure(StringBuilder body, Tile tile, string when, string id, string hash, string style, string label, string size)
    {
        var side = tile.Side switch { Side.Vr => "VR", Side.Desktop => "Desktop", _ => "Companion app" };
        var caption = string.Join(" · ", new[] { side, tile.Colours, size }.Where(s => s.Length > 0));

        body.Append("<figure class=\"tile ").Append(tile.Side.ToString().ToLowerInvariant()).Append(' ').Append(when).Append("\" data-id=\"").Append(Html(id))
            .Append("\" data-hash=\"").Append(hash).Append("\" style=\"").Append(style).Append("\">")
            .Append("<figcaption><span class=\"label\">").Append(label).Append(" · </span>").Append(Html(caption)).Append("</figcaption>");
    }

    private static void Picture(StringBuilder body, Tile tile, string src)
        => body.Append("<img src=\"").Append(src).Append("\" alt=\"").Append(Html(tile.Name)).Append("\">");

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
        .new { display: flex; align-items: center; justify-content: center; box-sizing: border-box; width: calc(var(--w) * var(--scale) * 1px); aspect-ratio: var(--ratio); min-width: 60px; min-height: 40px; margin: 0; border: 1px solid #444; color: #888; }
        body[data-when="now"] .tile.before, body[data-when="before"] .tile.now { display: none; }
        figcaption .label { display: none; }
        body[data-when="both"] figcaption .label { display: inline; }
        .error { color: #ff7a7a; max-width: 480px; margin: 4px 0; }
        #full { position: fixed; inset: 0; z-index: 10; display: flex; flex-direction: column; overflow: auto; background: rgba(0, 0, 0, 0.88); cursor: zoom-out; }
        #full[hidden] { display: none; }
        #full .when { position: sticky; top: 0; left: 0; align-self: flex-start; padding: 10px 24px; }
        #full .pictures { display: flex; gap: 16px; align-items: flex-start; margin: auto; padding: 0 24px 24px; }
        #full .pictures > div { flex: none; }
        #full img { display: block; max-width: none; }
        </style>
        </head>
        <body data-version="%VERSION%" data-page="%PAGE%">
        <div id="board">
        %BODY%</div>
        <div id="full" hidden>
        <nav class="when"><button type="button" data-when="before">Before</button><button type="button" data-when="now">Now</button><button type="button" data-when="both">Both</button></nav>
        <div class="pictures"></div>
        </div>
        <script>
        let version = document.body.dataset.version;

        // The tab, the colours choice, the before choice and each tab's size are kept in the browser; the live refresh swaps #board only, and show() puts them back on it.
        const KEY = 'modbot-ui-board';
        const LOOKS = ['modbot', 'vrchat', 'both'];
        const WHENS = ['before', 'now', 'both'];
        const state = { tab: '', look: 'vrchat', when: 'now', sizes: {} };

        try {
          const saved = JSON.parse(localStorage.getItem(KEY) || '{}');
          if (typeof saved.tab === 'string') state.tab = saved.tab;
          if (LOOKS.includes(saved.look)) state.look = saved.look;
          if (WHENS.includes(saved.when)) state.when = saved.when;
          if (saved.sizes && typeof saved.sizes === 'object') state.sizes = saved.sizes;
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
          document.body.style.setProperty('--scale', percent / 100);
          document.getElementById('size').value = percent;
          document.getElementById('percent').textContent = percent + '%';
        }

        // The enlarged view: the tile's before picture, its now picture or both, as the choice says. It holds copies, so a live refresh leaves it as it is.
        let fullTile = '';

        function figureOf(id) { return [...document.querySelectorAll('figure')].find(f => f.dataset.id === id); }

        function fill() {
          const box = document.querySelector('#full .pictures');
          const now = figureOf(fullTile)?.querySelector('img');
          box.replaceChildren();

          for (const when of state.when === 'both' ? ['before', 'now'] : [state.when]) {
            const figure = figureOf(when === 'before' ? 'before/' + fullTile : fullTile);
            if (!figure) continue;
            const item = document.createElement('div');
            const img = figure.querySelector('img');
            const none = figure.querySelector('.new')?.cloneNode(true);
            item.append(figure.querySelector('figcaption').cloneNode(true));
            if (img) { const copy = new Image(); copy.src = img.getAttribute('src'); copy.alt = img.alt; item.append(copy); }
            else if (none) { none.style.cssText = 'width:' + (now?.naturalWidth || 200) + 'px;height:' + (now?.naturalHeight || 120) + 'px'; item.append(none); }
            box.append(item);
          }
        }

        document.addEventListener('click', e => {
          const from = e.target instanceof Element ? e.target : null;
          const tab = from?.closest('.tabs button');
          const look = from?.closest('.looks button');
          const when = from?.closest('.when button');
          const keepBefore = from?.closest('#save-before');
          const picture = from?.closest('.tile img');
          const full = document.getElementById('full');

          if (!full.hidden) {
            if (when) { state.when = when.dataset.when; save(); show(); fill(); }
            else full.hidden = true;
          }
          else if (tab) { state.tab = tab.dataset.tab; save(); show(); window.scrollTo(0, 0); }
          else if (look) { state.look = look.dataset.look; save(); show(); }
          else if (when) { state.when = when.dataset.when; save(); show(); }
          else if (keepBefore) saveBefore();
          else if (picture) { fullTile = picture.closest('figure').dataset.id.replace(/^before\//, ''); fill(); full.hidden = false; }
        });

        document.addEventListener('input', e => {
          if (e.target.id !== 'size') return;
          state.sizes[state.tab] = Number(e.target.value);
          save();
          show();
        });

        document.addEventListener('keydown', e => {
          if (e.key === 'Escape') document.getElementById('full').hidden = true;
          else if ((e.key === 'b' || e.key === 'B') && !e.ctrlKey && !e.altKey && !e.metaKey && !e.repeat
            && !(e.target instanceof Element && e.target.closest('input:not([type=range]), textarea, select, [contenteditable]'))) {
            state.when = state.when === 'now' ? 'before' : 'now';
            save();
            show();
            if (!document.getElementById('full').hidden) fill();
          }
        });

        // The tool copies the pictures, then draws again, and the live refresh brings the new before pictures in.
        async function saveBefore() {
          if (!confirm('Replace the before pictures?')) return;
          try {
            if (!(await fetch('save-before', { method: 'POST' })).ok) throw new Error();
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

          for (const figure of next.querySelectorAll('figure')) {
            const old = before.get(figure.dataset.id);
            if (old && old.dataset.hash === figure.dataset.hash) { keep.push([figure, old]); continue; }
            const img = figure.querySelector('img');
            if (img) loading.push(new Promise(done => { const p = new Image(); p.onload = p.onerror = done; p.src = img.getAttribute('src'); }));
          }

          await Promise.all(loading);
          // A kept picture takes the new size and caption, which can change while its picture does not.
          for (const [figure, old] of keep) {
            old.setAttribute('style', figure.getAttribute('style') || '');
            old.querySelector('figcaption').innerHTML = figure.querySelector('figcaption').innerHTML;
            figure.replaceWith(old);
          }
          document.getElementById('board').replaceWith(next);
          version = doc.body.dataset.version;
          show();
        }

        async function poll() {
          try {
            const manifest = await (await fetch('manifest.json?t=' + Date.now(), { cache: 'no-store' })).json();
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
