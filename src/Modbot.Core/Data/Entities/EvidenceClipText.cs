namespace Modbot.Core.Data.Entities;

/// <summary>
/// What was said in a clip, written out on the moderator's PC and sent here by their companion: one
/// row per clip, found by the clip's SHA-256.
/// </summary>
/// <remarks>
/// <para>Clips design spec §6 (the one upload the companion makes of its own): this text is the one
/// thing besides a fingerprint that a companion sends about a clip it saved, and it travels only to
/// the group's own server. The row is keyed on the clip's hash, the name the evidence store gives the
/// same bytes, so a case file that holds the clip shows the text under it whichever came first: the
/// text here, or the clip on the case file.</para>
/// <para>Only a clip the sending device's owner reported saved (an
/// <see cref="FactType.InstanceClipSaved"/> fact with this hash, credited to that owner) is
/// accepted, so a device cannot put words under a clip somebody else saved. The row goes when the
/// clip's bytes are destroyed.</para>
/// </remarks>
public class EvidenceClipText
{
    /// <summary>The most characters of text one clip may have: what the server takes and what a companion sends.</summary>
    public const int MostCharacters = 60_000;

    /// <summary>The clip's SHA-256, lowercase hex. Also its name in the evidence store.</summary>
    public string Hash { get; set; } = string.Empty;

    /// <summary>The words, one line per stretch of speech, each starting with where in the clip it was said. Hostile text; display only.</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>The Modbot account the sending device was paired to.</summary>
    public Guid SavedByUserId { get; set; }

    /// <summary>The companion device that sent it.</summary>
    public Guid DeviceId { get; set; }

    /// <summary>When the server took it.</summary>
    public DateTimeOffset StoredAt { get; set; }
}
