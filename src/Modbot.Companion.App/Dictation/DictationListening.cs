using Modbot.Companion.App.Listening;
using Modbot.Companion.Clips;
using Modbot.Companion.Dictation;
using Modbot.Companion.Listening;
using Modbot.Core.Time;
using SherpaOnnx;

namespace Modbot.Companion.App.Dictation;

/// <summary>
/// Dictate's microphone and its speech engine: the second, and last, file in Modbot's client that
/// opens a microphone, and the only one that writes speech out as text.
/// </summary>
/// <remarks>
/// <para><strong>This narrows a promise the client made on 2026-09-19</strong> (see
/// <c>PhraseListening</c>): that one file may open a microphone. It is now two, and the source
/// guard names both. The reason is Dictate, which lets a moderator speak a message to the AI chat
/// instead of typing it. The rules are the same ones, held to the same test: no other file the
/// client ships may name a recording API at all, and <c>CompanionSourceGuardTests</c> fails the
/// build if one learns to.</para>
/// <para><strong>Nothing is saved. Nothing is sent.</strong> Sound is gathered in memory only from
/// the moment somebody taps Dictate until they tap again (or one minute passes), or from "start
/// listening" until that session ends, handed to the speech engine as numbers, and dropped the
/// moment the text is out. No file is opened for writing
/// anywhere in this file, no sound is held after the text is written, and nothing here reaches the
/// network: this file opens no socket and has no upload path to reach. The only thing that goes
/// anywhere afterwards is the text, and that is the caller's to send, not this file's.
/// What leaves the machine: nothing.</para>
/// <para><strong>Only while asked.</strong> The microphone is opened by a tap and closed by the
/// next one, by the one-minute limit, or by the client quitting. A listening session opens it on
/// "start listening" and closes it on "stop listening", when VRChat closes, or when the client
/// quits; it has no time limit. It is never open here to wait for something to be said. The speech engine is loaded to write one recording out and let go of
/// straight afterwards, or for a listening session once for all of its pieces and let go of when it
/// ends, so nothing of it stays in memory between uses.</para>
/// <para><strong>The microphone is shared, never taken.</strong> It is opened by the same small
/// class phrase listening uses, which asks Windows for shared mode, the mode every voice chat
/// program asks for. Dictating while VRChat or Discord has the microphone open works, and the
/// exclusive mode that would lock them out is never asked for. If something else has taken the
/// microphone exclusively, opening it fails and the failure comes back as a sentence.</para>
/// <para><strong>Which microphone.</strong> The one picked in Settings for listening, or the
/// Windows default when none is. The caller works that out; this file is handed an id and asks
/// Windows for no list of devices.</para>
/// <para><strong>What this reads.</strong> The five files of the speech model, by the paths
/// <see cref="DictationModel"/> gives, when a recording is written out. Nothing else on the
/// disk.</para>
/// </remarks>
internal sealed class DictationListening : IDictationRecorder, IDictationRecognizer, IPieceRecognizer, IDisposable
{
    /// <summary>How much sound Windows collects before handing it over. A fifth of a second.</summary>
    private const int BufferMilliseconds = 200;

    private readonly DictationModel _model;
    private readonly string _folder;
    private readonly Func<Microphone?> _microphone;
    private readonly Action<string, Exception?> _log;

    private readonly Lock _gate = new();
    private readonly Resampler _resampler;
    private readonly List<float> _heard = [];

    private IDisposable? _open;
    private volatile float _level;
    private float[] _mono = new float[4_096];
    private bool _limitRaised;
    private volatile bool _flowingRaised;
    private volatile int _round;

    /// <param name="model">The pinned model.</param>
    /// <param name="folder">The companion's <c>dictation</c> folder.</param>
    /// <param name="microphone">Asked for at every start: the microphone to open, or null for the Windows default.</param>
    /// <param name="log">One-line notes: a failure.</param>
    public DictationListening(
        DictationModel model,
        string folder,
        Func<Microphone?> microphone,
        Action<string, Exception?> log)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(microphone);
        ArgumentNullException.ThrowIfNull(log);

        _model = model;
        _folder = folder;
        _microphone = microphone;
        _log = log;
        _resampler = new Resampler(model.SampleRate);
    }

    /// <inheritdoc />
    public event Action? LimitReached;

    /// <inheritdoc />
    public event Action? Flowing;

    /// <inheritdoc />
    public float Level => _level;

    /// <inheritdoc />
    public string? Start()
    {
        if (!OperatingSystem.IsWindows())
            return "Dictate only works on Windows.";

        lock (_gate)
        {
            _heard.Clear();
            _resampler.Reset();
            _limitRaised = false;
            _flowingRaised = false;
            _round++;
            _level = 0;
        }

        try
        {
            var wanted = _microphone();
            _open = new PhraseListening.SharedMicrophone(Arrived, BufferMilliseconds, wanted?.Id, Flowed);
            _log($"listening started (microphone: {wanted?.Name ?? "the Windows default"})", null);
            return null;
        }
        catch (Exception ex)
        {
            _log("The microphone could not be opened for Dictate; nothing else is affected.", ex);
            return "The microphone could not be opened. Another program may have taken it for itself, "
                + $"or this PC may have none: {ex.Message}";
        }
    }

    /// <inheritdoc />
    public float[] Stop()
    {
        Close();

        lock (_gate)
        {
            var heard = _heard.ToArray();
            _heard.Clear();
            return heard;
        }
    }

    /// <summary>
    /// Writes the recording out as text. Loads the engine, uses it once and lets go of it, so a
    /// client that is not being dictated to holds none of it.
    /// </summary>
    public string Recognize(float[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);

        return RecognizeAll([samples])[0];
    }

    /// <inheritdoc />
    public IDictationRecognizer KeepLoaded() => new Loaded(this);

    /// <summary>
    /// Writes each of a saved clip's pieces out as text. The engine is loaded once for all of them
    /// and let go of straight afterwards, so a clip of several minutes does not load it again for
    /// every piece. The sound comes from a clip already saved on this PC, never from a microphone.
    /// </summary>
    public IReadOnlyList<string> RecognizeAll(IReadOnlyList<float[]> pieces)
    {
        ArgumentNullException.ThrowIfNull(pieces);

        using var recognizer = Load();

        return [.. pieces.Select(samples => Written(recognizer, samples))];
    }

    private OfflineRecognizer Load()
    {
        var config = new OfflineRecognizerConfig();
        config.ModelConfig.Moonshine.Preprocessor = _model.PathOf(_folder, DictationModel.PreprocessorFile);
        config.ModelConfig.Moonshine.Encoder = _model.PathOf(_folder, DictationModel.EncoderFile);
        config.ModelConfig.Moonshine.UncachedDecoder = _model.PathOf(_folder, DictationModel.UncachedDecoderFile);
        config.ModelConfig.Moonshine.CachedDecoder = _model.PathOf(_folder, DictationModel.CachedDecoderFile);
        config.ModelConfig.Tokens = _model.PathOf(_folder, DictationModel.TokensFile);
        config.ModelConfig.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        config.ModelConfig.Provider = "cpu";
        config.ModelConfig.Debug = 0;

        return new OfflineRecognizer(config);
    }

    private string Written(OfflineRecognizer recognizer, float[] samples)
    {
        using var stream = recognizer.CreateStream();

        stream.AcceptWaveform(_model.SampleRate, samples);
        recognizer.Decode(stream);

        return stream.Result.Text?.Trim() ?? string.Empty;
    }

    public void Dispose() => Close();

    /// <summary>The engine for one listening session: loaded at its first piece, gone when disposed.</summary>
    private sealed class Loaded(DictationListening owner) : IDictationRecognizer, IDisposable
    {
        private OfflineRecognizer? _engine;

        public string Recognize(float[] samples) => owner.Written(_engine ??= owner.Load(), samples);

        public void Dispose()
        {
            _engine?.Dispose();
            _engine = null;
        }
    }

    /// <summary>Closes the microphone, once, whichever thread gets here first.</summary>
    private void Close()
    {
        var microphone = Interlocked.Exchange(ref _open, null);

        try
        {
            microphone?.Dispose();
        }
        catch (Exception ex)
        {
            _log("The microphone could not be closed cleanly.", ex);
        }
    }

    /// <summary>
    /// A buffer from Windows, silent or not, on Windows' own thread: the first one of a recording says
    /// the microphone is running. Raised from another thread, as the limit is, for the same reason.
    /// </summary>
    private void Flowed()
    {
        if (_flowingRaised)
            return;

        _flowingRaised = true;
        var round = _round;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            // Not if the recording it was for has ended and another begun.
            if (round == _round)
                Flowing?.Invoke();
        });
    }

    /// <summary>
    /// Sound from Windows, on Windows' own thread: folded to mono, brought to the model's rate and
    /// added to the recording in memory. Nothing is written anywhere.
    /// </summary>
    private void Arrived(ReadOnlySpan<byte> bytes, int sampleRate, int channels, int bits, bool isFloat)
    {
        if (bytes.Length == 0 || channels <= 0 || sampleRate <= 0)
            return;

        var bytesPerSample = bits / 8;
        if (bytesPerSample <= 0)
            return;

        var frames = bytes.Length / (bytesPerSample * channels);
        if (frames <= 0)
            return;

        if (_mono.Length < frames)
            _mono = new float[frames];

        var mono = _mono.AsSpan(0, frames);
        for (var frame = 0; frame < frames; frame++)
        {
            var total = 0f;
            for (var channel = 0; channel < channels; channel++)
            {
                var at = ((frame * channels) + channel) * bytesPerSample;
                total += PhraseListening.One(bytes.Slice(at, bytesPerSample), bits, isFloat);
            }

            mono[frame] = total / channels;
        }

        var peak = 0f;
        foreach (var sample in mono)
            peak = Math.Max(peak, Math.Abs(sample));

        _level = peak;

        var raise = false;

        lock (_gate)
        {
            if (_limitRaised)
                return;

            _resampler.Add(mono, sampleRate, _heard);

            if (_heard.Count >= _model.MostSamples)
            {
                _heard.RemoveRange(_model.MostSamples, _heard.Count - _model.MostSamples);
                _limitRaised = raise = true;
            }
        }

        // Stopping closes the microphone, which waits on this very thread, so it is raised from another one.
        if (raise)
            ThreadPool.QueueUserWorkItem(_ => LimitReached?.Invoke());
    }
}

/// <summary>
/// The moderator's own side of a listening session, from the same microphone Dictate uses, opened in
/// the same shared mode. Nothing is saved: the sound goes to the session, which writes it out as
/// words on this PC and drops it.
/// </summary>
internal sealed class SessionMicrophone : ISessionSound
{
    private const int BufferMilliseconds = 200;

    private const string CouldNotHear = "The microphone stopped being heard.";

    private readonly Func<Microphone?> _microphone;
    private readonly IModbotClock _clock;
    private readonly Action<string, Exception?> _log;

    private IDisposable? _open;
    private SessionFeed? _feed;

    /// <param name="microphone">Asked at every start: the microphone to open, or null for the Windows default.</param>
    public SessionMicrophone(Func<Microphone?> microphone, IModbotClock clock, Action<string, Exception?> log)
    {
        ArgumentNullException.ThrowIfNull(microphone);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(log);

        _microphone = microphone;
        _clock = clock;
        _log = log;
    }

    /// <inheritdoc />
    public string? Start(Action<float[]> heard, Action<string> lost)
    {
        if (!OperatingSystem.IsWindows())
            return "Listening only works on Windows.";

        Stop();

        try
        {
            var feed = _feed = new SessionFeed(_clock, heard);

            _open = new PhraseListening.SharedMicrophone(
                feed.Arrived,
                BufferMilliseconds,
                _microphone()?.Id,
                died: ex =>
                {
                    _log("the microphone of a listening session stopped without being asked to", ex);
                    lost(CouldNotHear);
                });

            return null;
        }
        catch (Exception ex)
        {
            _log("The microphone could not be opened for a listening session.", ex);
            Stop();
            return "The microphone could not be opened. Another program may have taken it for itself, "
                + $"or this PC may have none: {ex.Message}";
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        _feed?.Dispose();
        _feed = null;

        var open = _open;
        _open = null;

        if (open is not null && OperatingSystem.IsWindows())
            open.Dispose();
    }
}
