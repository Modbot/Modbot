using System.Globalization;
using System.Text.RegularExpressions;

namespace Modbot.Backups;

/// <summary>
/// What a backup file is called, and how one is recognised.
/// </summary>
/// <remarks>
/// <c>modbot-backup-20261215-030000-20261215202851_AddBackups.dump.age</c>: the UTC time it was
/// started, then the newest database migration in it, so the name alone says which Modbot can
/// restore it. Names sort by time, and pruning only ever deletes a name that matches this pattern,
/// so nothing else in the folder or the bucket can be touched.
/// </remarks>
public static partial class BackupNames
{
    private const string TimeFormat = "yyyyMMdd-HHmmss";

    public static string For(DateTimeOffset startedAt, string? migrationId)
    {
        var migration = string.IsNullOrWhiteSpace(migrationId) ? "none" : Safe().Replace(migrationId, "_");
        return $"modbot-backup-{startedAt.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture)}-{migration}.dump.age";
    }

    /// <summary>Whether a file name is a backup's.</summary>
    public static bool IsBackup(string? name) => name is not null && Pattern().IsMatch(name);

    /// <summary>When a backup was started, read from its name.</summary>
    public static DateTimeOffset? StartedAt(string name)
    {
        var match = Pattern().Match(name);

        return match.Success && DateTime.TryParseExact(
            match.Groups[1].Value, TimeFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)
            ? new DateTimeOffset(at, TimeSpan.Zero)
            : null;
    }

    /// <summary>Backups first to last by the time in their names.</summary>
    public static IEnumerable<string> OldestFirst(IEnumerable<string> names)
        => names.Where(IsBackup).OrderBy(n => n, StringComparer.Ordinal);

    [GeneratedRegex(@"^modbot-backup-(\d{8}-\d{6})-([A-Za-z0-9_]+)\.dump\.age$")]
    private static partial Regex Pattern();

    [GeneratedRegex("[^A-Za-z0-9_]")]
    private static partial Regex Safe();
}
