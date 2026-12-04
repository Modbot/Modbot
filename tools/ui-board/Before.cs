namespace Modbot.UiBoard;

/// <summary>
/// The before pictures: a copy of an earlier draw in <c>before/</c> inside the board folder, with that
/// draw's <c>manifest.json</c> so pictures match tiles by name. A draw never writes into it; only
/// <see cref="Save"/> and the one-time <see cref="Seed"/> do.
/// </summary>
internal static class Before
{
    public const string Folder = "before";

    /// <summary>A copy of the pictures taken by hand, which becomes the first before pictures.</summary>
    private const string FirstCopy = "before-2026-12-04";

    /// <summary>When there are no before pictures yet and the hand-taken copy is there, copies it in and leaves it as it is.</summary>
    public static void Seed(string board)
    {
        var first = Path.Combine(board, FirstCopy);

        if (!Directory.Exists(Path.Combine(board, Folder)) && File.Exists(Path.Combine(first, "manifest.json")))
            Copy(first, Path.Combine(board, Folder));
    }

    /// <summary>Replaces the before pictures with the current ones. Throws when nothing has been drawn into <paramref name="board"/> yet.</summary>
    public static void Save(string board) => Copy(board, Path.Combine(board, Folder));

    /// <summary>Copies a draw's manifest and the pictures it names. Built beside the target first, so a copy that stops part-way leaves the old pictures.</summary>
    private static void Copy(string from, string to)
    {
        var tiles = Board.ReadManifest(from);
        var temp = to + ".tmp";

        if (Directory.Exists(temp))
            Directory.Delete(temp, recursive: true);

        Directory.CreateDirectory(temp);

        foreach (var (id, drawn) in tiles)
        {
            var picture = Path.Combine(from, id + ".png");

            // A tile that failed to draw may have an older picture lying beside it: that one is not current.
            if (drawn.Error is null && File.Exists(picture))
                File.Copy(picture, Path.Combine(temp, id + ".png"));
        }

        File.Copy(Path.Combine(from, "manifest.json"), Path.Combine(temp, "manifest.json"));

        if (Directory.Exists(to))
            Directory.Delete(to, recursive: true);

        Directory.Move(temp, to);
    }
}
