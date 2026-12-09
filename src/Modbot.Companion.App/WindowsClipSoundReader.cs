using System.Runtime.InteropServices;
using Modbot.Companion.App.Listening;
using Modbot.Companion.Clips;
using Modbot.Companion.Dictation;
using Modbot.Companion.Listening;
using Vortice.MediaFoundation;

namespace Modbot.Companion.App;

/// <summary>
/// Hands over the sound of a saved clip, as Windows' own decoders turn it into plain sound, folded
/// to one channel and brought to the rate the speech model hears at.
/// </summary>
/// <remarks>
/// <para><strong>What this reads.</strong> The one clip file it is handed, to its end, with the video
/// library Windows already has; the picture is never selected and so never decoded. It opens no
/// microphone and records nothing: the sound is what is already in the file.</para>
/// <para><strong>What leaves the machine: nothing.</strong> The sound is held in memory for the
/// caller and dropped with it. This file writes nothing and has no way to reach the network.</para>
/// </remarks>
public sealed class WindowsClipSoundReader : IClipSoundReader
{
    public float[]? Read(string clipPath, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        MediaFactory.MFStartup(true).CheckError();

        try
        {
            using var reader = MediaFactory.MFCreateSourceReaderFromURL(clipPath, null);

            var (_, audio) = WindowsClipCutter.FindStreams(reader);
            if (audio < 0)
                return null;

            reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
            reader.SetStreamSelection(audio, true);

            using (var wanted = MediaFactory.MFCreateMediaType())
            {
                wanted.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
                wanted.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Pcm);
                reader.SetCurrentMediaType(audio, wanted);
            }

            return ReadThrough(reader, audio, ct);
        }
        finally
        {
            MediaFactory.MFShutdown();
        }
    }

    private static float[] ReadThrough(IMFSourceReader reader, int audio, CancellationToken ct)
    {
        var resampler = new Resampler(DictationModel.Default.SampleRate);
        var heard = new List<float>();
        var (rate, channels, bits) = FormatOf(reader, audio);
        var mono = new float[4_096];

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            using var sample = reader.ReadSample(
                audio, SourceReaderControlFlag.None, out _, out var flags, out _);

            if (flags.HasFlag(SourceReaderFlag.Error))
                throw new IOException("Windows stopped reading the clip's sound part way.");

            if (flags.HasFlag(SourceReaderFlag.CurrentMediaTypeChanged))
                (rate, channels, bits) = FormatOf(reader, audio);

            if (flags.HasFlag(SourceReaderFlag.EndOfStream))
                break;

            if (sample is null)
                continue;

            using var buffer = sample.ConvertToContiguousBuffer();
            buffer.Lock(out var data, out _, out var length);

            try
            {
                var bytes = new byte[length];
                Marshal.Copy(data, bytes, 0, length);
                Fold(bytes, rate, channels, bits, resampler, heard, ref mono);
            }
            finally
            {
                buffer.Unlock();
            }
        }

        return [.. heard];
    }

    private static (int Rate, int Channels, int Bits) FormatOf(IMFSourceReader reader, int audio)
    {
        using var type = reader.GetCurrentMediaType(audio);
        return (
            (int)type.GetUInt32(MediaTypeAttributeKeys.AudioSamplesPerSecond),
            (int)type.GetUInt32(MediaTypeAttributeKeys.AudioNumChannels),
            (int)type.GetUInt32(MediaTypeAttributeKeys.AudioBitsPerSample));
    }

    /// <summary>Folds the channels to one, as Dictate does for the microphone, and brings the result to the model's rate.</summary>
    private static void Fold(
        ReadOnlySpan<byte> bytes, int rate, int channels, int bits, Resampler resampler, List<float> into, ref float[] mono)
    {
        var bytesPerSample = bits / 8;
        if (bytesPerSample <= 0 || channels <= 0 || rate <= 0)
            return;

        var frames = bytes.Length / (bytesPerSample * channels);
        if (frames <= 0)
            return;

        if (mono.Length < frames)
            mono = new float[frames];

        for (var frame = 0; frame < frames; frame++)
        {
            var total = 0f;
            for (var channel = 0; channel < channels; channel++)
            {
                var at = ((frame * channels) + channel) * bytesPerSample;
                total += PhraseListening.One(bytes.Slice(at, bytesPerSample), bits, isFloat: false);
            }

            mono[frame] = total / channels;
        }

        resampler.Add(mono.AsSpan(0, frames), rate, into);
    }
}
