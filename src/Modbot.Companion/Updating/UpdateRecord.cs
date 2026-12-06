using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Modbot.Companion.Updating;

/// <summary>
/// What the client remembers about its last update, so the next start can tell an update that did
/// not install from a new version that will not start.
/// </summary>
/// <remarks>
/// <para><strong>What is written to your disk.</strong> <c>%APPDATA%\Modbot\update-record.json</c>,
/// next to the settings, so an update keeps it: the version this client was on before the update
/// (<see cref="From"/>), the version it was updating to (<see cref="To"/>), how often it tried, how
/// often that version has started, and the version it can go back to. Version names and a date; no
/// names, no pairings, nothing about VRChat. Nothing in it is sent anywhere.</para>
/// <para>Read before the window opens and written when an update is about to be installed, when a
/// version starts, and once a version has run for a minute with its window open.</para>
/// </remarks>
public sealed record UpdateRecord
{
    /// <summary>The file layout this client writes. A file with a higher number came from a newer client and is left alone.</summary>
    public const int CurrentFormat = 1;

    /// <summary>The file layout this record was read from or will be written as.</summary>
    [JsonPropertyName("format")]
    public int Format { get; init; } = CurrentFormat;

    /// <summary>The version this client was running when the update was asked for or started.</summary>
    [JsonPropertyName("from")]
    public string From { get; init; } = "";

    /// <summary>The version the update was for.</summary>
    [JsonPropertyName("to")]
    public string To { get; init; } = "";

    /// <summary>How many times installing <see cref="To"/> has been tried. Zero means it was asked for and has not been tried yet.</summary>
    [JsonPropertyName("tries")]
    public int Tries { get; init; }

    /// <summary>True when <see cref="To"/> is an older version the moderator asked to go back to.</summary>
    [JsonPropertyName("back")]
    public bool Back { get; init; }

    /// <summary>How many times <see cref="To"/> has started without being confirmed.</summary>
    [JsonPropertyName("starts")]
    public int Starts { get; init; }

    /// <summary>True once <see cref="To"/> has run for a minute with its window open.</summary>
    [JsonPropertyName("confirmed")]
    public bool Confirmed { get; init; }

    /// <summary>A version the update check must not offer again, because the moderator went back from it.</summary>
    [JsonPropertyName("skip")]
    public string? Skip { get; init; }

    /// <summary>The version before the one that is running, which Go back returns to. Null when there is none.</summary>
    [JsonPropertyName("previous")]
    public string? Previous { get; init; }

    /// <summary>When the running version was confirmed. Go back is offered for 14 days from here.</summary>
    [JsonPropertyName("at")]
    public DateTimeOffset? At { get; init; }
}

/// <summary>The record's file. Reading never throws; writing replaces the file in one step.</summary>
/// <param name="path">The file, normally <c>update-record.json</c> in the data folder.</param>
public sealed class UpdateRecordFile(string path)
{
    /// <summary>The file's name in the data folder.</summary>
    public const string FileName = "update-record.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>The record file in a data folder.</summary>
    public static UpdateRecordFile In(string dataFolder) => new(Path.Combine(dataFolder, FileName));

    /// <summary>The record, or null when there is none, the file cannot be read, or it came from a newer client.</summary>
    public UpdateRecord? Read()
    {
        try
        {
            if (!File.Exists(path))
                return null;

            var record = JsonSerializer.Deserialize<UpdateRecord>(File.ReadAllText(path), Json);
            return record is { Format: <= UpdateRecord.CurrentFormat } ? record : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Writes the record. A disk that will not take it is not the moderator's problem, so this says whether it worked instead of throwing.</summary>
    public bool Write(UpdateRecord record)
    {
        var temporary = path + ".tmp";
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);

            File.WriteAllText(temporary, JsonSerializer.Serialize(record, Json), new UTF8Encoding(false));
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
