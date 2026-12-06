using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Modbot.Companion.Listening;
using Modbot.Overlay.Views;

namespace Modbot.Companion.App;

/// <summary>
/// The Settings page's Listening card: saying the client's name, and then what you want.
/// </summary>
/// <remarks>
/// <para>The switch is the whole of the consent, and it is the biggest switch in this client: off
/// means no microphone is ever opened. Off is what a fresh install has, off is what an updated
/// install has, and nothing is listened to until somebody moves it — see the listening design spec,
/// §4, and <see cref="Modbot.Companion.App.Listening.PhraseListening"/> for what happens when they
/// do.</para>
/// <para>While the microphone is open the window says so at the top of every page, not only here,
/// because somebody who is looking at the Events list should not have to come back to this card to
/// find out. In the few seconds after the name has been heard it says that instead, and stops
/// saying it the moment the client would stop acting on anything.</para>
/// <para>Built once, like the Voice and Clips cards: the window redraws on a timer and a control
/// being pressed dies under a rebuild. Everything that changes reaches the card through
/// <see cref="RefreshListeningControls"/>. The list of microphones is asked for again every five
/// seconds while listening is on; that used to build the whole Settings page again each time and
/// close any list somebody had open, until the listener's state became one of the parts the page
/// ignores.</para>
/// </remarks>
public sealed partial class MainWindow
{
    private readonly CheckBox _listeningOn = new();
    private readonly TextBlock _listeningWhat = Ui.Text("", Ui.T.Density.TextSmall, Ui.T.TextBrush);
    private readonly Border _listeningPill = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _listeningLine = Ui.Faint("");
    private readonly TextBlock _listeningProblem = Ui.Faint("");

    /// <summary>
    /// How loud the open microphone is, as the Dictate button's eight bars, and the word beside
    /// them when it gives no sound. The bars are put in by <see cref="ShowListeningLevel"/>, which
    /// the host calls ten times a second while the microphone is open.
    /// </summary>
    private readonly Border _listeningMeter = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _listeningNoSound = Ui.Text("No sound from this microphone", Ui.T.Density.TextSmall, Ui.T.WarnBrush);
    private Control _listeningLevelField = new Border();
    private int _listeningShownLevel = -1;

    /// <summary>
    /// Which microphone to listen on. Built once, like the Voice card's list: the window redraws
    /// on a timer and a list being open dies under a rebuild.
    /// </summary>
    private readonly ComboBox _listeningMicrophone = new();
    private readonly List<string?> _listeningMicrophoneIds = [];

    /// <summary>Wires the Listening card. Called once, from the constructor.</summary>
    private void SetUpListening()
    {
        Ui.CardSwitch(_listeningOn, "Listening");
        _listeningOn.IsCheckedChanged += (_, _) => ListeningChanged();
        _listeningProblem.Foreground = Ui.T.DangerBrush;
        _listeningLevelField = Ui.Field("Level", Ui.WithStatus(_listeningMeter, _listeningNoSound));

        _listeningMicrophone.Height = Ui.T.Density.ControlHeight;
        _listeningMicrophone.MinWidth = 260;
        _listeningMicrophone.FontSize = Ui.T.Density.TextSmall;
        _listeningMicrophone.FontFamily = Ui.Sans;
        _listeningMicrophone.Background = Ui.T.BackgroundBrush;
        _listeningMicrophone.Foreground = Ui.T.TextBrush;
        _listeningMicrophone.BorderBrush = Ui.T.Border2Brush;
        _listeningMicrophone.BorderThickness = new Thickness(Ui.T.Density.Hairline);
        _listeningMicrophone.CornerRadius = new CornerRadius(Ui.T.Density.Radius);
        _listeningMicrophone.SelectionChanged += (_, _) => ListeningChanged();
    }

    /// <summary>What the Listening card's switch says right now, as one settings record.</summary>
    private void ListeningChanged()
    {
        if (Quiet)
            return;

        var index = _listeningMicrophone.SelectedIndex;
        var microphone = index >= 0 && index < _listeningMicrophoneIds.Count
            ? _listeningMicrophoneIds[index]
            : null;

        _actions.SetListening(_snapshot.ListeningOrNone.Settings with
        {
            On = _listeningOn.IsChecked == true,
            MicrophoneId = microphone,
        });
    }

    /// <summary>Puts the snapshot into the card's controls without any of them answering back.</summary>
    private void RefreshListeningControls(ListeningStatus listening)
    {
        _listeningOn.IsChecked = listening.Settings.On;

        var ids = new List<string?> { null };
        var names = new List<string> { OperatingSystem.IsWindows() ? "Windows default" : "System default" };
        foreach (var microphone in listening.MicrophonesOrNone)
        {
            ids.Add(microphone.Id);
            names.Add(microphone.Name);
        }

        // A picked microphone that is not plugged in right now still has to be selectable, or the
        // list would silently show the default while the file says otherwise.
        if (listening.Settings.MicrophoneId is { } wanted && !ids.Contains(wanted))
        {
            ids.Add(wanted);
            names.Add("Not connected");
        }

        if (!_listeningMicrophone.IsDropDownOpen && !ids.SequenceEqual(_listeningMicrophoneIds))
        {
            _listeningMicrophoneIds.Clear();
            _listeningMicrophoneIds.AddRange(ids);
            _listeningMicrophone.ItemsSource = names;
        }

        if (!_listeningMicrophone.IsDropDownOpen)
        {
            _listeningMicrophone.SelectedIndex =
                Math.Max(0, _listeningMicrophoneIds.IndexOf(listening.Settings.MicrophoneId));
        }

        // The card's first line says what the switch in its header does, and says the word out
        // loud, because "Listen for a phrase" would leave somebody guessing which phrase. Its own
        // name is the whole of what it listens for until that name is heard.
        _listeningWhat.Text = $"Listen for “{listening.Called}”";

        // A machine that cannot listen says so and its switch does nothing, rather than reading
        // "Off" like a choice somebody made.
        _listeningOn.IsEnabled = listening.Supported;
        _listeningMicrophone.IsEnabled = listening.Supported;

        _listeningPill.Child = StatePill(listening);
        _listeningLine.Text = Describe(listening);
        _listeningLine.IsVisible = _listeningLine.Text.Length > 0;

        // Only while the microphone is open: a level for a microphone nobody is listening to
        // would be a meter that is always flat.
        _listeningLevelField.IsVisible = listening.IsListening;
        ShowListeningLevel(listening.Level, listening.NoSound);

        // A label names a control and an error says what failed; this card's sentences are why it
        // cannot listen here at all, that a picked microphone is not plugged in, and the last
        // thing that went wrong.
        _listeningProblem.Text = listening.Unsupported ?? Missing(listening) ?? listening.LastProblem ?? "";
        _listeningProblem.IsVisible = _listeningProblem.Text.Length > 0;
    }

    /// <summary>
    /// Puts how loud the microphone is into the card's bars, and shows or hides the word for a
    /// microphone that gives no sound. Does nothing when neither has changed.
    /// </summary>
    internal void ShowListeningLevel(int level, bool noSound)
    {
        _listeningNoSound.IsVisible = noSound;

        if (level == _listeningShownLevel)
            return;

        _listeningShownLevel = level;
        _listeningMeter.Child = ButtonView.Meter(level, Ui.T.OkBrush, Ui.T.Surface3Brush, 6, 14);
    }

    /// <summary>
    /// The Listening card under its header: what the switch does, what was last heard, which
    /// microphone, and how loud it is.
    /// </summary>
    private Control ListeningCard()
    {
        foreach (var control in new Control[]
        {
            _listeningWhat, _listeningLine, _listeningMicrophone, _listeningLevelField, _listeningProblem,
        })
        {
            DetachFromParent(control);
        }

        // Everything that changes — the header's pill, the lines, the problem line, the list — is
        // put in by RefreshListeningControls, which runs after every build as well.
        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                _listeningWhat,
                _listeningLine,
                Ui.Field("Microphone", _listeningMicrophone),
                _listeningLevelField,
                _listeningProblem,
            },
        };
    }

    /// <summary>
    /// What the card says when a picked microphone is not plugged in, or null.
    /// </summary>
    private static string? Missing(ListeningStatus listening)
        => listening.MicrophoneMissing ? MicrophoneChoice.NotConnected : null;

    /// <summary>The header's pill: what the listener is doing, and nothing more.</summary>
    /// <remarks>
    /// "Listening for what to do" is only ever said while the client would actually act on one,
    /// because the snapshot works that out from the same clock the wait itself is worked out from.
    /// A screen that said it a second late would be a screen a moderator learns not to believe.
    /// </remarks>
    private static Control StatePill(ListeningStatus listening) => listening.State switch
    {
        ListeningState.Off => Ui.Pill("Off", Ui.T.Palette.TextFaint, Ui.T.Palette.Surface2),
        ListeningState.NotOnThisMachine =>
            Ui.Pill("Not available on this machine", Ui.T.Palette.Info, Ui.T.Palette.InfoDim),
        ListeningState.Getting => Ui.Pill("Downloading", Ui.T.Palette.Info, Ui.T.Palette.InfoDim),
        ListeningState.NoModel => Ui.Pill("Not downloaded", Ui.T.Palette.Warn, Ui.T.Palette.WarnDim),
        ListeningState.Waiting => Ui.Pill("Waiting for VRChat", Ui.T.Palette.Info, Ui.T.Palette.InfoDim),
        ListeningState.NoMicrophone =>
            Ui.Pill("Waiting for the microphone", Ui.T.Palette.Warn, Ui.T.Palette.WarnDim),
        _ when listening.IsWaitingForCommand =>
            Ui.Pill("Listening for what to do", Ui.T.Palette.Ok, Ui.T.Palette.OkDim),
        _ => Ui.Pill("Listening", Ui.T.Palette.Ok, Ui.T.Palette.OkDim),
    };

    /// <summary>
    /// The line under the switch's words: what the pill does not say, which is how far the
    /// download is, or what was last heard. What was last heard is there for as long as the
    /// microphone is open, "nothing yet" included, so a moderator whose phrase did nothing can see
    /// that nothing was heard.
    /// </summary>
    private static string Describe(ListeningStatus listening) => listening.State switch
    {
        ListeningState.Getting =>
            $"Downloading {listening.ModelBytes / (1024.0 * 1024):N0} MB — {listening.Progress:P0}",
        ListeningState.Off or ListeningState.NotOnThisMachine or ListeningState.NoModel
            or ListeningState.Waiting or ListeningState.NoMicrophone => "",
        _ => $"Last heard: {listening.LastHeard ?? "nothing yet"}",
    };
}
