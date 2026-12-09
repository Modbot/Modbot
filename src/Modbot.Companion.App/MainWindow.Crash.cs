using Avalonia;
using Avalonia.Controls;

namespace Modbot.Companion.App;

/// <summary>
/// The sidebar's crash details button, under Bugs and feedback: it copies what a report to
/// VRChat about a crasher needs.
/// </summary>
/// <remarks>
/// <para><strong>The one file that touches the clipboard, and it only writes.</strong> Pressing
/// <strong>Copy crash details</strong> puts one block of text on the clipboard: the instance, who
/// was in it and the avatar each was last seen wearing, and VRChat's own <c>[Behaviour]</c> log
/// lines from the last ten minutes (<c>CrashDetails</c>, in the engine). Nothing is ever read from
/// the clipboard — not here, not anywhere in the client — and <c>CompanionSourceGuardTests</c>
/// fails the build if this file learns to, or if a second file names the clipboard at all.</para>
/// <para><strong>Nothing is sent.</strong> The text is made on this PC from VRChat's log and the
/// companion's own memory of the instance, and goes onto this PC's clipboard. Where it goes after
/// that is wherever the moderator pastes it — a report to VRChat is what it is for.</para>
/// <para>Built once with the sidebar, so "Copied" survives the window's once-a-second
/// redraw.</para>
/// </remarks>
public sealed partial class MainWindow
{
    private readonly Button _crashCopy = Ui.Button("Copy crash details");

    // Shown only while VRChat has closed in a group instance. Pressed after Copy crash details,
    // because starting VRChat again starts a new log.
    private readonly Button _crashRejoin = Ui.Button("Rejoin instance");
    private readonly TextBlock _crashLine = Ui.Faint("");

    /// <summary>
    /// The button, and under it what the last press did: the sidebar is too narrow for the two side
    /// by side. Built once.
    /// </summary>
    private Control CrashDetailsFoot()
    {
        _crashCopy.Click += async (_, _) => await CrashGuard.RunAsync("copying crash details", CopyCrashDetailsAsync);
        _crashLine.IsVisible = false;
        _crashRejoin.IsVisible = false;
        _crashRejoin.Click += async (_, _) => await CrashGuard.RunAsync("rejoining VRChat", async () => await _actions.RejoinAsync());

        return new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(0, 2, 0, 0),
            Children = { _crashCopy, _crashRejoin, _crashLine },
        };
    }

    private async Task CopyCrashDetailsAsync()
    {
        var text = _actions.CrashDetails();
        if (text is null)
        {
            SayAboutCrashDetails("Nothing to copy yet");
            return;
        }

        if (GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            SayAboutCrashDetails("Could not reach the clipboard");
            return;
        }

        await clipboard.SetTextAsync(text);
        SayAboutCrashDetails("Copied");
    }

    /// <summary>What a press of the button came to, under it. Internal so the UI board can show each line.</summary>
    internal void SayAboutCrashDetails(string words)
    {
        _crashLine.Text = words;
        _crashLine.IsVisible = true;
    }
}
