using System.Text.Json;
using System.Text.Json.Nodes;

namespace Modbot.Core.Data.Entities;

/// <summary>
/// The fields on a client-reported fact that say which client reported it.
/// </summary>
/// <remarks>
/// Written by the companion ingest endpoint and read by the Live page, the audit log and the team
/// figures. The names live here so those four agree on them by construction rather than by four
/// string literals agreeing by luck.
/// </remarks>
public static class ClientReport
{
    /// <summary>The paired device, which the server puts there itself.</summary>
    public const string DeviceIdKey = "deviceId";

    /// <summary>
    /// The VRChat account the reporting client was signed in as, as the app sent it. It tells apart
    /// several VRChat clients on one paired PC. Absent when the app sent none.
    /// </summary>
    public const string SignedInAsKey = "signedInAs";

    /// <summary>
    /// True on an "already here" report the app sent while another VRChat client on the same PC was
    /// already reporting from the instance. That list may leave out people the PC has told of, so it
    /// only ever adds people. Absent otherwise.
    /// </summary>
    public const string OtherClientHereKey = "otherClientHere";

    /// <summary>The client named on a fact's payload, or null when it names none.</summary>
    public static Guid? DeviceIdOf(JsonObject? data)
        => data is not null
            && data.TryGetPropertyValue(DeviceIdKey, out var value)
            && value?.GetValueKind() == JsonValueKind.String
            && Guid.TryParse(value.GetValue<string>(), out var parsed)
                ? parsed
                : null;

    /// <summary>
    /// The same, from a payload still in its stored form. A payload that will not parse names no
    /// client, rather than taking the write that is reading it down.
    /// </summary>
    public static Guid? DeviceIdOf(string? storedData)
    {
        if (storedData is not { Length: > 2 })
            return null;

        try
        {
            using var document = JsonDocument.Parse(storedData);

            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(DeviceIdKey, out var value)
                && value.ValueKind == JsonValueKind.String
                && Guid.TryParse(value.GetString(), out var parsed)
                    ? parsed
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
