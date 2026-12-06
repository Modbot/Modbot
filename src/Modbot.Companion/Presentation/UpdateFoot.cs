using Modbot.Companion.Updating;

namespace Modbot.Companion.Presentation;

/// <summary>
/// What the sidebar's foot shows about updates: the line under the version, and which of its
/// buttons are there. The window draws it; nothing here touches a control.
/// </summary>
/// <param name="Line">The line under the version, or empty for none.</param>
/// <param name="IsProblem">True when the line says something went wrong, which the window draws in the danger colour.</param>
/// <param name="ShowRestart">Restart to update.</param>
/// <param name="ShowTryAgain">Try again.</param>
/// <param name="GoBackTo">The version Go back returns to, or null when there is no Go back button.</param>
/// <param name="ShowCheck">Check for updates.</param>
public sealed record UpdateFoot(
    string Line,
    bool IsProblem,
    bool ShowRestart,
    bool ShowTryAgain,
    string? GoBackTo,
    bool ShowCheck)
{
    /// <summary>The Go back button's caption, or empty when it is not shown.</summary>
    public string GoBackCaption => GoBackTo is { } version ? $"Go back to {version}" : "";

    /// <summary>
    /// The foot for what the updater and the update record have said. An update that is downloading
    /// or ready takes the line, because the thing to do then is wait or restart; the failure comes
    /// back if that update fails too.
    /// </summary>
    public static UpdateFoot From(CompanionAppSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var ready = snapshot.UpdateReady is not null;
        var busy = ready || snapshot.UpdateFound is not null;

        var (line, problem) = (snapshot.UpdateReady, snapshot.UpdateFound, snapshot.UpdateTrouble) switch
        {
            ({ } downloaded, _, _) => ($"Update {downloaded} is ready", false),
            (null, { } found, _) => ($"Downloading update {found}", false),
            (null, null, { } trouble) => (trouble.Line, true),
            _ => ("", false),
        };

        return new UpdateFoot(
            line,
            problem,
            ShowRestart: ready,
            ShowTryAgain: !busy && snapshot.UpdateTrouble is { Kind: UpdateTroubleKind.InstallFailed or UpdateTroubleKind.GoBackFailed },
            GoBackTo: snapshot.GoBackTo,
            ShowCheck: snapshot.CanCheckForUpdates && !busy);
    }
}
