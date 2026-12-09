using System.Text.RegularExpressions;
using Modbot.Companion.Health;
using Modbot.Shared.Companion;
using Serilog.Core;
using Serilog.Events;

namespace Modbot.Companion.App;

/// <summary>
/// Keeps the companion's own warnings and errors for the health report (companion health, issue #5),
/// reduced at the source: the fixed wording of the log message with its values taken out, the log's
/// area, and the type name of the exception. Never the rendered message, the exception's text or its stack.
/// </summary>
/// <remarks>
/// <para>The same line twice in a row, before it has been taken, counts up <c>Times</c> instead of
/// repeating; once it has been taken, the same line again starts a new one. Twenty are kept; the oldest
/// is dropped past that.</para>
/// <para>A message template that holds a path or an address (a log call that built its text by hand
/// instead of passing values) is kept as a fixed stand-in, so a path never reaches the wire.</para>
/// </remarks>
public sealed partial class ErrorLineSink : ILogEventSink, IHealthErrorSource
{
    /// <summary>Stands in for wording that looked like it held a path or an address.</summary>
    public const string Withheld = "Wording withheld";

    /// <summary>The area of a line whose log call named none.</summary>
    public const string DefaultArea = "companion";

    private readonly object _gate = new();
    private readonly List<Line> _lines = [];

    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);

        if (logEvent.Level < LogEventLevel.Warning)
            return;

        var level = logEvent.Level >= LogEventLevel.Error ? CompanionHealthWords.Error : CompanionHealthWords.Warning;
        var area = AreaOf(logEvent);
        var what = Reduce(logEvent.MessageTemplate.Text);
        var kind = KindOf(logEvent.Exception);

        lock (_gate)
        {
            if (_lines.Count > 0
                && _lines[^1] is { } last
                && last.Level == level && last.Area == area && last.What == what && last.Kind == kind)
            {
                last.Times++;
                last.At = logEvent.Timestamp;
                return;
            }

            _lines.Add(new Line(logEvent.Timestamp, level, area, what, kind));

            if (_lines.Count > CompanionHealthWords.MaxErrorsPerReport)
                _lines.RemoveAt(0);
        }
    }

    /// <summary>The lines logged since the last call, oldest first. Each is returned once.</summary>
    public IReadOnlyList<CompanionHealthError> TakeNew()
    {
        lock (_gate)
        {
            var taken = _lines
                .Select(l => new CompanionHealthError(l.At, l.Level, l.Area, l.What, l.Kind, l.Times))
                .ToList();
            _lines.Clear();
            return taken;
        }
    }

    /// <summary>The message template with its <c>{Placeholders}</c> taken out and the spaces closed up.</summary>
    public static string Reduce(string? template)
    {
        var text = Placeholder().Replace(template ?? string.Empty, string.Empty);
        text = Spaces().Replace(text, " ").Trim().TrimEnd(':', ',', ';', '-', ' ');

        if (text.Length == 0)
            return Withheld;

        if (text.Contains('\\') || text.Contains('/') || text.Contains("://", StringComparison.Ordinal))
            return Withheld;

        return text.Length <= CompanionHealthWords.MaxWhat ? text : text[..CompanionHealthWords.MaxWhat];
    }

    private static string? KindOf(Exception? exception)
    {
        var name = exception?.GetType().Name;
        return name is { Length: > CompanionHealthWords.MaxKind } ? name[..CompanionHealthWords.MaxKind] : name;
    }

    private static string AreaOf(LogEvent logEvent)
    {
        if (logEvent.Properties.TryGetValue("SourceContext", out var value) && value is ScalarValue { Value: string context })
        {
            var name = context[(context.LastIndexOf('.') + 1)..].ToLowerInvariant();

            if (name.Length > 0)
                return name.Length <= CompanionHealthWords.MaxArea ? name : name[..CompanionHealthWords.MaxArea];
        }

        return DefaultArea;
    }

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private sealed class Line(DateTimeOffset at, string level, string area, string what, string? kind)
    {
        public DateTimeOffset At { get; set; } = at;

        public string Level { get; } = level;

        public string Area { get; } = area;

        public string What { get; } = what;

        public string? Kind { get; } = kind;

        public int Times { get; set; } = 1;
    }
}
