using System.Globalization;

namespace Modbot.Companion.Updating;

/// <summary>
/// Compares the version names a release carries: <c>2026.9.3</c>, or <c>2026.9.3-preview.2</c> for
/// a preview.
/// </summary>
/// <remarks>
/// Kept here, beside the decision that needs it, so the decision and its tests do not depend on the
/// installer's own version type. A name this cannot read compares as plain text, so an odd name
/// never throws.
/// </remarks>
public static class UpdateVersion
{
    /// <summary>Whether two names are the same version.</summary>
    public static bool Same(string? a, string? b)
        => a is not null && b is not null && Compare(a, b) == 0;

    /// <summary>Negative when <paramref name="a"/> is older than <paramref name="b"/>, zero when they are the same, positive when newer.</summary>
    public static int Compare(string a, string b)
    {
        if (!TryRead(a, out var left) || !TryRead(b, out var right))
            return Math.Sign(string.CompareOrdinal(a.Trim(), b.Trim()));

        for (var i = 0; i < left.Numbers.Length; i++)
        {
            var difference = left.Numbers[i].CompareTo(right.Numbers[i]);
            if (difference != 0)
                return Math.Sign(difference);
        }

        // A preview is older than the release it leads up to.
        if (left.Preview.Length == 0 || right.Preview.Length == 0)
            return left.Preview.Length == right.Preview.Length ? 0 : left.Preview.Length == 0 ? 1 : -1;

        return ComparePreview(left.Preview, right.Preview);
    }

    private static int ComparePreview(string[] left, string[] right)
    {
        for (var i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            var leftIsNumber = long.TryParse(left[i], NumberStyles.None, CultureInfo.InvariantCulture, out var leftNumber);
            var rightIsNumber = long.TryParse(right[i], NumberStyles.None, CultureInfo.InvariantCulture, out var rightNumber);

            var difference = (leftIsNumber, rightIsNumber) switch
            {
                (true, true) => leftNumber.CompareTo(rightNumber),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(left[i], right[i]),
            };

            if (difference != 0)
                return Math.Sign(difference);
        }

        return Math.Sign(left.Length - right.Length);
    }

    private static bool TryRead(string text, out (long[] Numbers, string[] Preview) version)
    {
        version = default;

        var name = text.Trim();
        if (name.StartsWith('v') || name.StartsWith('V'))
            name = name[1..];

        var plus = name.IndexOf('+');
        if (plus >= 0)
            name = name[..plus];

        var dash = name.IndexOf('-');
        var core = dash >= 0 ? name[..dash] : name;
        var preview = dash >= 0 ? name[(dash + 1)..].Split('.') : [];

        var parts = core.Split('.');
        if (parts.Length is < 1 or > 4)
            return false;

        var numbers = new long[4];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                return false;
        }

        version = (numbers, preview);
        return true;
    }
}
