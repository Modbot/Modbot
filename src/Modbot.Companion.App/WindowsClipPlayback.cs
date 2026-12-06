using Modbot.Companion.Clips;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace Modbot.Companion.App;

/// <summary>
/// Plays a test clip back with the video library Windows already has: opens the file and takes every
/// picture and every stretch of sound out of it as Windows' own decoders turn them into pictures and
/// sound, to the end.
/// </summary>
/// <remarks>
/// It shows nothing on screen and makes no sound; what the test needs to know is that Windows can
/// play the clip, and a clip it can decode from the first picture to the last is one it can play.
/// It reads one file the caller names and writes nothing.
/// </remarks>
public sealed class WindowsClipPlayback : IClipPlayback
{
    public Task<ClipPlay> PlayAsync(string path, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            return Task.FromResult(Failed("Playing a clip only works on Windows."));

        if (!File.Exists(path))
            return Task.FromResult(Failed("The clip is gone."));

        return Task.Run(() => Play(path, ct), ct);
    }

    private static ClipPlay Play(string path, CancellationToken ct)
    {
        MediaFactory.MFStartup(true).CheckError();

        try
        {
            // Video processing lets the reader turn the stored picture into plain pixels.
            using var attributes = MediaFactory.MFCreateAttributes(1);
            attributes.Set(SourceReaderAttributeKeys.EnableVideoProcessing, 1u);

            using var reader = MediaFactory.MFCreateSourceReaderFromURL(path, attributes);

            var (video, audio) = WindowsClipCutter.FindStreams(reader);
            if (video < 0)
                return Failed("The clip has no picture.");

            reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
            reader.SetStreamSelection(video, true);
            using (var pixels = Wanted(MediaTypeGuids.Video, VideoFormatGuids.Rgb32))
                reader.SetCurrentMediaType(video, pixels);

            if (audio >= 0)
            {
                reader.SetStreamSelection(audio, true);
                using var sound = Wanted(MediaTypeGuids.Audio, AudioFormatGuids.Pcm);
                reader.SetCurrentMediaType(audio, sound);
            }

            return ReadThrough(reader, video, audio, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is SharpGenException or IOException or UnauthorizedAccessException)
        {
            return Failed("Windows could not play the clip.");
        }
        finally
        {
            MediaFactory.MFShutdown();
        }
    }

    /// <summary>The type to have the reader hand samples over as: plain pixels or plain sound.</summary>
    private static IMFMediaType Wanted(Guid major, Guid subtype)
    {
        var type = MediaFactory.MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, major);
        type.Set(MediaTypeAttributeKeys.Subtype, subtype);
        return type;
    }

    private static ClipPlay ReadThrough(IMFSourceReader reader, int video, int audio, CancellationToken ct)
    {
        var pictures = 0;
        var sounds = 0;
        var videoDone = false;
        var audioDone = audio < 0;

        while (!videoDone || !audioDone)
        {
            ct.ThrowIfCancellationRequested();

            using var sample = reader.ReadSample(
                (int)SourceReaderIndex.AnyStream, SourceReaderControlFlag.None,
                out var stream, out var flags, out _);

            if (flags.HasFlag(SourceReaderFlag.Error))
                return Failed("Windows stopped playing the clip part way.");

            if (flags.HasFlag(SourceReaderFlag.EndOfStream))
            {
                if (stream == video) videoDone = true;
                else if (stream == audio) audioDone = true;
                else videoDone = audioDone = true;
                continue;
            }

            if (sample is null)
                continue;

            if (stream == video) pictures++;
            else if (stream == audio) sounds++;
        }

        if (pictures == 0)
            return Failed("The clip played no picture.");

        return audio >= 0 && sounds == 0 ? Failed("The clip played no sound.") : new ClipPlay(true, null);
    }

    private static ClipPlay Failed(string why) => new(false, why);
}
