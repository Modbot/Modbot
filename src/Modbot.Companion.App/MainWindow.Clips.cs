using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Modbot.Companion.Clips;

namespace Modbot.Companion.App;

/// <summary>
/// The Settings page's Clips card: keeping the last few minutes and their sound, and saving them.
/// </summary>
/// <remarks>
/// <para>The switch is the whole of the consent. Off is what a fresh install has, off is what an
/// updated install has, and nothing is recorded until somebody moves it — see the clips design
/// spec, §2, and <see cref="ScreenRecording"/> for what is recorded when they do.</para>
/// <para>The switch says <em>with VRChat's sound</em> because that is what it does. Since
/// 2026-09-19 a clip carries what people said in the instance, which is a different thing to keep
/// on somebody's disk from a silent picture, and the one place a moderator decides about it is
/// this line of text. Discord's sound is the second box and is off until somebody ticks it; there
/// is no third sound box, and nothing else the machine is playing can be recorded at all.</para>
/// <para><strong>Tell the group's Modbot when I save a clip</strong> is the third box, and it is
/// off. Ticked, saving a clip in a group's instance tells that group's paired server when and
/// where, with the file's fingerprint, so the clip can be recognised when it is attached to a case
/// in a browser. The clip itself still goes nowhere.</para>
/// <para>Built once, like the Voice and Sound cards: the window redraws on a timer and a
/// slider being dragged or a folder being typed into dies under a rebuild. Everything that changes
/// reaches the card through <see cref="RefreshClipControls"/>, and the recorder's state is one of
/// the parts the Settings page ignores when it decides whether to build itself again.</para>
/// </remarks>
public sealed partial class MainWindow
{
    private readonly CheckBox _clipsOn = new();
    private readonly CheckBox _clipsDiscordSound = new();
    private readonly CheckBox _clipsTellServer = new();
    private readonly CheckBox _clipsSendForActions = new();
    private readonly CheckBox _clipsSaveOnCrash = new();
    private readonly CheckBox _clipsSaveOnHelp = new();

    private readonly SliderRow _clipsMinutes = new(
        ClipSettings.MinMinutes, ClipSettings.MaxMinutes, 1, v => $"{(int)v}", buttonStep: 1);
    // One for each program: how loud it is in a clip, turned down from what it was playing at.
    private readonly SliderRow _clipsVRChatVolume = new(
        ClipSettings.MinVolume, ClipSettings.MaxVolume, 1, v => $"{Math.Round(v):0}%", buttonStep: 5);
    private readonly SliderRow _clipsDiscordVolume = new(
        ClipSettings.MinVolume, ClipSettings.MaxVolume, 1, v => $"{Math.Round(v):0}%", buttonStep: 5);
    // Made in SetUpClips: it needs the window, which a field cannot name yet.
    private FolderField _clipsFolder = null!;
    private readonly Button _clipsSave = ClipsSaveButton();
    private readonly Button _clipsTest = Ui.Button("Test clip");
    private readonly Border _clipsPill = new() { VerticalAlignment = VerticalAlignment.Center };
    // The switch names what it does, sound included. A moderator turning this on is turning on a
    // recording of what people say in the instance, and finding that out afterwards would be the
    // wrong way round. The switch itself is in the card's header and says On.
    private readonly TextBlock _clipsWhat = Ui.Text(
        "Keep the last few minutes, with VRChat's sound", Ui.T.Density.TextSmall, Ui.T.TextBrush);
    private readonly TextBlock _clipsLine = Ui.Faint("");
    private readonly TextBlock _clipsProblem = Ui.Faint("");
    private readonly TextBlock _clipsTestFailure = Ui.Faint("");

    /// <summary>The card's save button: an open clapperboard, then <strong>Clip</strong>.</summary>
    private static Button ClipsSaveButton()
    {
        var button = Ui.Button("Clip", primary: true);
        var icon = new Avalonia.Controls.Shapes.Path
        {
            // Lucide's clapperboard: the striped arm lifted off the board.
            Data = Geometry.Parse(
                "M20.2 6 3 11l-.9-2.4c-.3-1.1.3-2.2 1.3-2.5l13.5-4c1.1-.3 2.2.3 2.5 1.3Z " +
                "M6.2 5.3l3.1 3.9 M12.4 3.4l3.1 4 M3 11h18v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Z"),
            Stroke = Ui.T.AccentForegroundBrush,
            StrokeThickness = 1.6,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Stretch = Stretch.Uniform,
            Width = 16,
            Height = 16,
            VerticalAlignment = VerticalAlignment.Center,
        };
        // The label is already the button's child; let go of it before it joins the row.
        var label = (Control)button.Content!;
        button.Content = null;
        button.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { icon, label },
        };
        AutomationProperties.SetName(button, "Clip");
        return button;
    }

    /// <summary>Wires the Clips card. Called once, from the constructor.</summary>
    private void SetUpClips()
    {
        Ui.CardSwitch(_clipsOn, "Clips");
        _clipsOn.IsCheckedChanged += (_, _) => ClipsChanged();

        _clipsDiscordSound.Content = Ui.Text("Discord's sound too", Ui.T.Density.TextSmall, Ui.T.TextBrush);
        _clipsDiscordSound.IsCheckedChanged += (_, _) => ClipsChanged();

        // Its own box, off until ticked, because it is the one thing on this card that sends
        // anything anywhere: one line to the group's own server saying a clip was saved, with its
        // fingerprint. Never the clip (clips design spec §16).
        _clipsTellServer.Content = Ui.Text("Tell the group's Modbot when I save a clip", Ui.T.Density.TextSmall, Ui.T.TextBrush);
        _clipsTellServer.IsCheckedChanged += (_, _) => ClipsChanged();

        _clipsSendForActions.Content = Ui.Text("Send clips for my actions automatically", Ui.T.Density.TextSmall, Ui.T.TextBrush);
        _clipsSendForActions.IsCheckedChanged += (_, _) => ClipsChanged();

        // Each one presses Clip for the moderator at the moment it names; both do nothing while
        // the Clips switch is off.
        _clipsSaveOnCrash.Content = Ui.Text("Save a clip on a possible crash", Ui.T.Density.TextSmall, Ui.T.TextBrush);
        _clipsSaveOnCrash.IsCheckedChanged += (_, _) => ClipsChanged();

        _clipsSaveOnHelp.Content = Ui.Text("Save a clip when I ask for help", Ui.T.Density.TextSmall, Ui.T.TextBrush);
        _clipsSaveOnHelp.IsCheckedChanged += (_, _) => ClipsChanged();

        _clipsMinutes.Slider.ValueChanged += (_, _) => ClipsChanged();
        _clipsVRChatVolume.Slider.ValueChanged += (_, _) => ClipsChanged();
        _clipsDiscordVolume.Slider.ValueChanged += (_, _) => ClipsChanged();

        _clipsFolder = new FolderField(
            () => Quiet,
            typed => _actions.SetClips(_snapshot.ClipsOrNone.Settings with { Folder = typed }),
            () => _actions.SetClips(_snapshot.ClipsOrNone.Settings with { Folder = null }));

        _clipsSave.Click += (_, _) => _actions.SaveClip();
        _clipsTest.Click += (_, _) => _actions.TestClip();

        _clipsProblem.Foreground = Ui.T.DangerBrush;
        _clipsTestFailure.Foreground = Ui.T.DangerBrush;
    }

    /// <summary>What the Clips card's switch and slider say right now, as one settings record.</summary>
    private void ClipsChanged()
    {
        if (Quiet)
            return;

        _actions.SetClips(_snapshot.ClipsOrNone.Settings with
        {
            On = _clipsOn.IsChecked == true,
            Minutes = (int)_clipsMinutes.Slider.Value,
            DiscordSound = _clipsDiscordSound.IsChecked == true,
            TellServer = _clipsTellServer.IsChecked == true,
            SendForActions = _clipsSendForActions.IsChecked == true,
            SaveOnCrash = _clipsSaveOnCrash.IsChecked == true,
            SaveOnHelp = _clipsSaveOnHelp.IsChecked == true,
            VRChatVolume = (int)_clipsVRChatVolume.Slider.Value,
            DiscordVolume = (int)_clipsDiscordVolume.Slider.Value,
        });
    }

    /// <summary>Puts the snapshot into the card's controls without any of them answering back.</summary>
    private void RefreshClipControls(ClipsStatus clips)
    {
        _clipsOn.IsChecked = clips.Settings.On;
        _clipsDiscordSound.IsChecked = clips.Settings.DiscordSound;
        _clipsTellServer.IsChecked = clips.Settings.TellServer;
        _clipsSendForActions.IsChecked = clips.Settings.SendForActions;
        _clipsSaveOnCrash.IsChecked = clips.Settings.SaveOnCrash;
        _clipsSaveOnHelp.IsChecked = clips.Settings.SaveOnHelp;

        _clipsMinutes.Follow(ClipSettings.ClampMinutes(clips.Settings.Minutes));
        _clipsVRChatVolume.Follow(ClipSettings.ClampVolume(clips.Settings.VRChatVolume));
        _clipsDiscordVolume.Follow(ClipSettings.ClampVolume(clips.Settings.DiscordVolume));

        // Only refilled while nobody is typing in it: the window redraws on a timer.
        _clipsFolder.Show(clips.Settings.Folder, clips.Folder.Path);

        _clipsSave.IsEnabled = clips.CanSave;
        _clipsTest.IsEnabled = clips.CanSave;
        _clipsPill.Child = StatePill(clips.State);
        _clipsLine.Text = Describe(clips);
        _clipsLine.IsVisible = _clipsLine.Text.Length > 0;

        // A machine that cannot record says so and its switch does nothing, rather than reading
        // "Off" like a choice somebody made.
        _clipsOn.IsEnabled = clips.Supported;
        _clipsDiscordSound.IsEnabled = clips.Supported;
        _clipsTellServer.IsEnabled = clips.Supported;
        _clipsSendForActions.IsEnabled = clips.Supported;
        _clipsSaveOnCrash.IsEnabled = clips.Supported;
        _clipsSaveOnHelp.IsEnabled = clips.Supported;
        _clipsMinutes.Slider.IsEnabled = clips.Supported;
        _clipsVRChatVolume.Slider.IsEnabled = clips.Supported;
        _clipsDiscordVolume.Slider.IsEnabled = clips.Supported;
        _clipsFolder.IsEnabled = clips.Supported;

        // A label names a control and an error says what failed; this card's sentences are the
        // folder's problem, the last thing that went wrong, and why it cannot record here at all.
        _clipsProblem.Text = clips.Unsupported ?? clips.Folder.Problem ?? clips.LastProblem ?? "";
        _clipsProblem.IsVisible = _clipsProblem.Text.Length > 0;

        // What failed beside the Test clip button, as an error says it and nothing more.
        _clipsTestFailure.Text = clips.TestFailure ?? "";
        _clipsTestFailure.IsVisible = _clipsTestFailure.Text.Length > 0;
    }

    /// <summary>
    /// The Clips card under its header: what the switch keeps, Clip, how many minutes, and where
    /// clips go.
    /// </summary>
    private Control ClipsCard()
    {
        foreach (var control in new Control[]
        {
            _clipsWhat, _clipsDiscordSound, _clipsTellServer, _clipsSendForActions,
            _clipsSaveOnCrash, _clipsSaveOnHelp,
            _clipsSave, _clipsTest, _clipsTestFailure, _clipsLine, _clipsProblem,
        })
        {
            DetachFromParent(control);
        }

        // Everything that changes — the header's pill, the line beside the button, the problem
        // line, what can be pressed — is put in by RefreshClipControls, which runs after every
        // build as well.
        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                _clipsWhat,
                Ui.WithStatus(_clipsSave, _clipsLine),
                _clipsTest,
                _clipsTestFailure,
                _clipsDiscordSound,
                _clipsTellServer,
                _clipsSendForActions,
                _clipsSaveOnCrash,
                _clipsSaveOnHelp,
                _clipsMinutes.Build("Minutes"),
                _clipsVRChatVolume.Build("VRChat volume"),
                _clipsDiscordVolume.Build("Discord volume"),
                new StackPanel
                {
                    Spacing = 8,
                    Children = { _clipsFolder.Build(), _clipsFolder.Usual },
                },
                _clipsProblem,
            },
        };
    }

    /// <summary>The header's pill: what the recorder is doing, and nothing more.</summary>
    private static Control StatePill(ClipRecordingState state) => state switch
    {
        ClipRecordingState.Off => Ui.Pill("Off", Ui.T.Palette.TextFaint, Ui.T.Palette.Surface2),
        ClipRecordingState.Waiting => Ui.Pill("Waiting for VRChat", Ui.T.Palette.Info, Ui.T.Palette.InfoDim),
        ClipRecordingState.Recording => Ui.Pill("Recording", Ui.T.Palette.Ok, Ui.T.Palette.OkDim),
        ClipRecordingState.RecordingOlderWay => Ui.Pill("Using the older way", Ui.T.Palette.Ok, Ui.T.Palette.OkDim),
        ClipRecordingState.VRChatMinimised or ClipRecordingState.MinimisedNothingRecordedYet =>
            Ui.Pill("VRChat is minimised", Ui.T.Palette.Info, Ui.T.Palette.InfoDim),
        ClipRecordingState.NoWindow => Ui.Pill("Waiting for VRChat's window", Ui.T.Palette.Info, Ui.T.Palette.InfoDim),
        ClipRecordingState.NothingRecordedYet => Ui.Pill("Nothing recorded yet", Ui.T.Palette.Info, Ui.T.Palette.InfoDim),
        ClipRecordingState.NotOnThisMachine =>
            Ui.Pill("Not available on this machine", Ui.T.Palette.Info, Ui.T.Palette.InfoDim),
        ClipRecordingState.FolderUnusable =>
            Ui.Pill("The folder cannot be used", Ui.T.Palette.Danger, Ui.T.Palette.DangerDim),
        _ => Ui.Pill("Stopped", Ui.T.Palette.Danger, Ui.T.Palette.DangerDim),
    };

    /// <summary>The line beside the button: what the pill does not say, which is the last clip.</summary>
    private static string Describe(ClipsStatus clips)
        => ClipRecordingRule.IsKeeping(clips.State) && clips.LastSaved is { } saved ? $"Last clip: {saved}" : "";
}
