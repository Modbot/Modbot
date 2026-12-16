using System.Text.RegularExpressions;

namespace Modbot.Companion.Listening;

/// <summary>One thing one side said in a listening session.</summary>
/// <param name="Speaker">Whose voice it is.</param>
/// <param name="Start">The sample it starts at, counted from the start of the session.</param>
/// <param name="Text">The words.</param>
public sealed record SessionLine(SessionSpeaker Speaker, long Start, string Text);

/// <summary>What a listening session does with words once it has them. It reads and keeps nothing.</summary>
public static partial class SessionText
{
    /// <summary>
    /// The lines in the order they were said, one to a line, each starting "You:" or "Game:".
    /// </summary>
    /// <param name="lines">What was written out, in any order.</param>
    /// <param name="saidStop">
    /// Whether the session ended because the moderator said so, in which case the words that ended
    /// it are taken off the end of what they said.
    /// </param>
    public static string Transcript(IEnumerable<SessionLine> lines, bool saidStop)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var ordered = lines.OrderBy(l => l.Start).ThenBy(l => l.Speaker).ToList();

        if (saidStop)
            TakeOffTheStopPhrase(ordered);

        return string.Join('\n', ordered.Select(l => $"{l.Speaker}: {l.Text}"));
    }

    /// <summary>
    /// The last two things the moderator said are looked at together, because a long session is
    /// written out in pieces and the cut between two can fall inside "Modbot, stop listening".
    /// </summary>
    private static void TakeOffTheStopPhrase(List<SessionLine> lines)
    {
        var last = lines.FindLastIndex(l => l.Speaker == SessionSpeaker.You);
        if (last < 0)
            return;

        var before = last == 0 ? -1 : lines.FindLastIndex(last - 1, l => l.Speaker == SessionSpeaker.You);

        var head = before < 0 ? string.Empty : lines[before].Text + "\n";
        var joined = head + lines[last].Text;

        var said = StopPhrase().Match(joined);
        if (!said.Success)
            return;

        var keep = joined[..said.Index].TrimEnd(' ', ',', '-', '\n');

        if (keep.Length > head.Length)
        {
            lines[last] = lines[last] with { Text = keep[head.Length..] };
            return;
        }

        lines.RemoveAt(last);

        if (before < 0)
            return;

        if (keep.Length == 0)
            lines.RemoveAt(before);
        else
            lines[before] = lines[before] with { Text = keep };
    }

    /// <summary>
    /// "Modbot, stop listening" as speech-to-text tends to write it, at or very near the end. The
    /// name is not a word it knows, so it comes out as "mod bot", "mudbot" and the like.
    /// </summary>
    [GeneratedRegex(
        @"(?:\b(?:mod|mud|mad|mot)[\s-]*b\w{0,5}[\s,.!?-]*)?\bstop[\s,-]+listening\b.{0,20}$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StopPhrase();

    /// <summary>
    /// <paramref name="text"/> in pieces of at most <paramref name="most"/> characters, cut between
    /// lines where it can, between words where it cannot. No words are left out.
    /// </summary>
    public static IReadOnlyList<string> Split(string text, int most)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(most, 2);

        var pieces = new List<string>();
        var rest = text.Trim();

        while (rest.Length > most)
        {
            // Searched from one past the most, so a break that falls exactly there is used.
            var cut = rest.LastIndexOf('\n', most);

            if (cut <= 0)
                cut = rest.LastIndexOf(' ', most);

            if (cut <= 0)
                cut = char.IsHighSurrogate(rest[most - 1]) ? most - 1 : most;

            pieces.Add(rest[..cut].TrimEnd());
            rest = rest[cut..].TrimStart();
        }

        if (rest.Length > 0)
            pieces.Add(rest);

        return pieces;
    }

    /// <summary>
    /// What to file for one draft: itself, or, when it is too long for one feedback item, several
    /// with their number after the title.
    /// </summary>
    public static IReadOnlyList<(string Title, string Details)> Items(string? title, string details, int mostTitle, int mostDetails)
    {
        ArgumentNullException.ThrowIfNull(details);

        var pieces = Split(details, mostDetails);
        var heading = title?.Trim() ?? string.Empty;

        if (pieces.Count <= 1)
            return [.. pieces.Select(p => (Cut(heading, mostTitle), p))];

        if (heading.Length == 0)
            heading = details.Trim().Split('\n')[0].Trim();

        return
        [
            .. pieces.Select((piece, index) =>
            {
                var number = $" ({index + 1}/{pieces.Count})";
                return (Cut(heading, mostTitle - number.Length).TrimEnd() + number, piece);
            }),
        ];
    }

    private static string Cut(string text, int most) => text.Length <= most ? text : text[..most];
}
