using System.Runtime.InteropServices;
using Modbot.Companion.Clips;
using Modbot.Companion.Listening;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace Modbot.Companion.App;

/// <summary>
/// Reads the sound out of a saved clip with the video library Windows already has, as the numbers
/// the speech model listens to.
/// </summary>
/// <remarks>
/// It opens one file the caller names, turns its sound into plain 16-bit numbers as Windows' own
/// decoder does, folds them to mono and brings them to the model's rate. It writes nothing, shows
/// nothing and sends nothing; the sound is handed on in memory a block at a time.
/// </remarks>
internal sealed class WindowsClipSound : IClipSound
{
    private const int BitsPerSample = 16;

    public IEnumerable<float[]> Read(string clipPath, int sampleRate, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            yield break;

        MediaFactory.MFStartup(true).CheckError();

        try
        {
            using var reader = MediaFactory.MFCreateSourceReaderFromURL(clipPath, null);

            var (_, audio) = WindowsClipCutter.FindStreams(reader);
            if (audio < 0)
                yield break;

            reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
            reader.SetStreamSelection(audio, true);

            using (var wanted = MediaFactory.MFCreateMediaType())
            {
                wanted.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
                wanted.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Pcm);
                wanted.Set(MediaTypeAttributeKeys.AudioBitsPerSample, (uint)BitsPerSample);
                reader.SetCurrentMediaType(audio, wanted);
            }

            // What Windows really hands over, which is the clip's own rate and channels.
            int channels;
            int rate;

            using (var given = reader.GetCurrentMediaType(audio))
            {
                channels = (int)given.GetUInt32(MediaTypeAttributeKeys.AudioNumChannels);
                rate = (int)given.GetUInt32(MediaTypeAttributeKeys.AudioSamplesPerSecond);
            }

            if (channels <= 0 || rate <= 0)
                yield break;

            var resampler = new Resampler(sampleRate);
            var brought = new List<float>();

            while (true)
            {
                ct.ThrowIfCancellationRequested();

                using var sample = reader.ReadSample(
                    (int)SourceReaderIndex.AnyStream, SourceReaderControlFlag.None,
                    out _, out var flags, out _);

                if (flags.HasFlag(SourceReaderFlag.Error))
                    throw new IOException("Windows could not read the clip's sound.");

                if (flags.HasFlag(SourceReaderFlag.EndOfStream))
                    yield break;

                if (sample is null)
                    continue;

                brought.Clear();
                resampler.Add(Mono(sample, channels), rate, brought);

                if (brought.Count > 0)
                    yield return brought.ToArray();
            }
        }
        finally
        {
            MediaFactory.MFShutdown();
        }
    }

    /// <summary>One sample's 16-bit sound, with the channels averaged into one.</summary>
    private static float[] Mono(IMFSample sample, int channels)
    {
        using var buffer = sample.ConvertToContiguousBuffer();

        buffer.Lock(out var pointer, out _, out var length);

        try
        {
            var bytes = new byte[length];
            Marshal.Copy(pointer, bytes, 0, length);

            var frames = length / (sizeof(short) * channels);
            var mono = new float[frames];

            for (var frame = 0; frame < frames; frame++)
            {
                var total = 0f;

                for (var channel = 0; channel < channels; channel++)
                    total += BitConverter.ToInt16(bytes, ((frame * channels) + channel) * sizeof(short)) / 32768f;

                mono[frame] = total / channels;
            }

            return mono;
        }
        finally
        {
            buffer.Unlock();
        }
    }
}
