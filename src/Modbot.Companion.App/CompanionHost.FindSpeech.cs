using Avalonia.Threading;
using Modbot.Companion.Dictation;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Views;

namespace Modbot.Companion.App;

/// <summary>
/// The Find box's speech button: a controller of its own on the shared microphone, whose words fill the
/// box and go nowhere else (not to AI Chat, which Dictate's controller feeds).
/// </summary>
/// <remarks>
/// Built the first time the button is pressed; nothing listens before that. What the microphone hears is
/// turned into words on this PC, as Dictate's is, and the words only fill the box, which then asks the
/// paired server for names as typing does.
/// </remarks>
internal sealed partial class CompanionHost
{
    private DictationController? _findSpeech;

    /// <summary>Redraws the speech button ten times a second while listening, so the level follows the voice.</summary>
    private readonly DispatcherTimer _findLevel = new() { Interval = TimeSpan.FromMilliseconds(100) };

    private DictationController FindSpeech => _findSpeech ??= MakeFindSpeech();

    private DictationController MakeFindSpeech()
    {
        var controller = MakeSpeechController("Find");

        controller.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            if (controller.State is DictationState.Listening)
                _findLevel.Start();

            ShowFindMic();
        });

        _findLevel.Tick += (_, _) =>
        {
            if (controller.State is not DictationState.Listening)
                _findLevel.Stop();

            ShowFindMic();
        };

        controller.Finished += text => Dispatcher.UIThread.Post(() => FindSpoken(text));

        return controller;
    }

    /// <summary>A press on the Find box's speech button, in the headset or the desktop window.</summary>
    private void ToggleFindSpeech() => FindSpeech.Toggle();

    /// <summary>
    /// What was said fills the box, without the full stop the speech engine puts after it, and searches as typed
    /// words do. A silence that came to nothing leaves the box as it was.
    /// </summary>
    private void FindSpoken(string text)
    {
        var words = text.Trim().TrimEnd('.', ',', '!', '?', ' ');
        if (words.Length == 0)
            return;

        if (words.Length > ListFilters.LongestName)
            words = words[..ListFilters.LongestName];

        _desktopOverlay?.SetFindText(words);
        _overlay?.SetFind(words);
    }

    /// <summary>Hands both panels what the Find box's speech button should say.</summary>
    private void ShowFindMic()
    {
        var mic = _findSpeech is { } controller
            ? ChatMicScreen.Of(controller)
            : new ChatMicScreen(DictateState.Idle);

        _overlayHost?.SetFindMic(mic);
        _desktopOverlay?.SetFindMic(mic);
    }
}
