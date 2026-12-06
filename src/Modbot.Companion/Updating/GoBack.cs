namespace Modbot.Companion.Updating;

/// <summary>One file a release lists: a version, and whether it is the whole program or a patch on an older one.</summary>
/// <param name="Version">The version name, like <c>2026.9.2</c> or <c>2026.9.2-preview.1</c>.</param>
/// <param name="IsFull">True for the whole program, false for a patch.</param>
public sealed record ReleaseFile(string Version, bool IsFull);

/// <summary>The file Go back installs.</summary>
/// <param name="File">The whole-program file of the version to go back to.</param>
/// <param name="IsDowngrade">True when that version is older than the one running, which the installer must be told.</param>
public sealed record GoBackChoice(ReleaseFile File, bool IsDowngrade);

/// <summary>Picks the file Go back installs out of what a release feed lists. Pure.</summary>
/// <remarks>
/// What this reads: nothing from your disk and nothing from the network, only the list it is given.
/// Nothing leaves the machine and nothing is written to your disk from here.
/// </remarks>
public static class GoBack
{
    /// <summary>
    /// The whole-program file of <paramref name="wanted"/>, or null when the feed does not list one.
    /// A patch is never chosen: it only works on top of the version it was cut from, which is not
    /// the one running.
    /// </summary>
    /// <param name="files">What the feed lists.</param>
    /// <param name="wanted">The version to go back to.</param>
    /// <param name="running">The version that is running.</param>
    public static GoBackChoice? Choose(IEnumerable<ReleaseFile> files, string wanted, string running)
    {
        ArgumentNullException.ThrowIfNull(files);

        var file = files.FirstOrDefault(f => f.IsFull && UpdateVersion.Same(f.Version, wanted));
        return file is null ? null : new GoBackChoice(file, UpdateVersion.Compare(file.Version, running) < 0);
    }
}
