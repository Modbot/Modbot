using System.Text.Json;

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
            .ToList();

        if (missing.Count > 0)
            throw new InvalidOperationException($"No current picture for: {string.Join(", ", missing)}.");

        Copy(board, Path.Combine(board, Folder));
    }

    /// <summary>Copies a draw's manifest and the pictures it names. The old pictures go only once the new ones are in their place.</summary>
    private static void Copy(string from, string to)
    {
        var temp = to + ".tmp";
        var old = to + ".old";

        PutBack(to);
        MustBeOwn(to);
        MustBeOwn(temp);
        MustBeOwn(old);

        var tiles = Board.ReadManifest(from);

        Remove(temp);
        Remove(old);
        Directory.CreateDirectory(temp);

        // First, so that a copy which stops part-way is still known as the tool's own.
        File.Copy(Path.Combine(from, Manifest), Path.Combine(temp, Manifest));

        foreach (var (id, drawn) in tiles)
        {
            var picture = Path.Combine(from, id + ".png");

            // A tile that failed to draw may have an older picture lying beside it: that one is not current.
            if (drawn is { Error: null } && File.Exists(picture))
                File.Copy(picture, Path.Combine(temp, id + ".png"));
        }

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
