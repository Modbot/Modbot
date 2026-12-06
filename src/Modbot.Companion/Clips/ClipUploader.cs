using Modbot.Companion.Ingest;

namespace Modbot.Companion.Clips;

/// <summary>How an upload or an answer ended.</summary>
public enum ClipUploadResult
{
    /// <summary>The server took it.</summary>
    Accepted,

    /// <summary>The server says the request is not open (closed, answered, or not this device's). Nothing more to do.</summary>
    NotOpen,

    /// <summary>It did not get through: no connection, a server error or a refusal.</summary>
    Failed,

    /// <summary>
    /// Only from <see cref="IClipUploader.AnswerAsync"/>: the server does not take that word
    /// (a 400), as a server older than the word does. The request is still open.
    /// </summary>
    WordRefused,
}

/// <summary>Sends the clip for a request, or the word that there is none.</summary>
public interface IClipUploader
{
    /// <summary>
    /// Sends the file at <paramref name="path"/> as the answer to one request. When it ends
    /// <see cref="ClipUploadResult.Failed"/>, <paramref name="failed"/> is called with a few plain words
    /// saying how (a status, no connection, timed out): never the token, the address or a path.
    /// </summary>
    Task<ClipUploadResult> UploadAsync(
        ServerPairing pairing, Guid requestId, string path, CancellationToken ct, Action<string>? failed = null);

    /// <summary>
    /// Answers one request with a word instead of a file (see <c>ClipRequestWire</c>), and
    /// <paramref name="reason"/>, a few plain words saying why, when there is one.
    /// </summary>
    Task<ClipUploadResult> AnswerAsync(
        ServerPairing pairing, Guid requestId, string outcome, string? reason, CancellationToken ct);
}
