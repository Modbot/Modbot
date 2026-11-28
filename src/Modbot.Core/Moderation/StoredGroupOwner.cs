using System.Text.Json;

namespace Modbot.Core.Moderation;

/// <summary>
/// Who owns the VRChat group, read from the group info Modbot has stored.
/// </summary>
/// <remarks>
/// <para>
/// VRChat answered Forbidden to changing the group owner's roles, so whatever gives or takes group
/// roles leaves the owner out. With no stored group info nobody is known to be the owner, and nobody
/// is left out.
/// </para>
/// <para>
/// Reads the JSON in <c>Settings.GroupInfoSnapshot</c> rather than the type that writes it,
/// <c>GroupInfoSnapshot</c> in Modbot.VRChat, because the Discord project does not reference that
/// one. A project that does uses <c>GroupInfoSnapshot.IsOwner</c>.
/// </para>
/// </remarks>
public static class StoredGroupOwner
{
    /// <summary>The owner's VRChat id, or null when the stored group info does not say.</summary>
    public static string? ReadId(string? groupInfoJson)
    {
        if (string.IsNullOrWhiteSpace(groupInfoJson))
            return null;

        try
        {
            using var document = JsonDocument.Parse(groupInfoJson);

            return document.RootElement.ValueKind == JsonValueKind.Object
                   && document.RootElement.TryGetProperty("OwnerId", out var owner)
                   && owner.ValueKind == JsonValueKind.String
                   && owner.GetString() is { Length: > 0 } id
                ? id
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>True when this VRChat account is the owner. False when either id is not known.</summary>
    public static bool Owns(string? ownerId, string? vrchatUserId)
        => vrchatUserId is { Length: > 0 } && string.Equals(vrchatUserId, ownerId, StringComparison.Ordinal);
}
