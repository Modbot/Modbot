using Modbot.Shared.Companion;
using Serilog.Events;
using Serilog.Parsing;

namespace Modbot.Companion.App.Tests;

/// <summary>
/// What leaves the PC about the companion's own errors (companion health, issue #5): the fixed
/// wording of the message and nothing the values or the exception carried.
/// </summary>
public class ErrorLineSinkTests
{
    private static readonly MessageTemplateParser Parser = new();

    private static readonly DateTimeOffset At = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private static LogEvent Event(
        LogEventLevel level, string template, Exception? exception = null, string? context = null)
    {
        var properties = new List<LogEventProperty>();

        if (context is not null)
            properties.Add(new LogEventProperty("SourceContext", new ScalarValue(context)));

        return new LogEvent(At, level, exception, Parser.Parse(template), properties);
    }

    [Fact]
    public void Keeps_the_wording_without_its_values_and_the_last_part_of_the_area()
    {
        var sink = new ErrorLineSink();

        sink.Emit(Event(LogEventLevel.Error, "Could not save the clip {Reason}", context: "Modbot.Companion.Clips.Saver"));

        var line = Assert.Single(sink.TakeNew());
        Assert.Equal("Could not save the clip", line.What);
        Assert.Equal(CompanionHealthWords.Error, line.Level);
        Assert.Equal("saver", line.Area);
        Assert.Equal(1, line.Times);
        Assert.Equal(At, line.At);
    }

    [Fact]
    public void Closes_up_the_spaces_a_removed_placeholder_leaves()
    {
        Assert.Equal("Could not reach the server", ErrorLineSink.Reduce("Could not reach {Server} the {Kind} server"));
        Assert.Equal("Could not reach the server", ErrorLineSink.Reduce("Could not reach the server: {Reason}"));
    }

    [Fact]
    public void A_warning_is_marked_as_one_and_an_area_defaults_to_companion()
    {
        var sink = new ErrorLineSink();

        sink.Emit(Event(LogEventLevel.Warning, "Something slipped"));

        var line = Assert.Single(sink.TakeNew());
        Assert.Equal(CompanionHealthWords.Warning, line.Level);
        Assert.Equal(ErrorLineSink.DefaultArea, line.Area);
    }

    [Fact]
    public void Sends_the_type_of_the_exception_and_never_its_text()
    {
        var sink = new ErrorLineSink();

        sink.Emit(Event(
            LogEventLevel.Warning,
            "Could not write a file",
            new IOException(@"Access to C:\Users\Rin\Videos is denied")));

        var line = Assert.Single(sink.TakeNew());
        Assert.Equal("IOException", line.Kind);
        Assert.DoesNotContain("Rin", line.What);
        Assert.DoesNotContain("Rin", line.Kind);
    }

    [Theory]
    [InlineData(@"Could not open C:\Users\Rin\log.txt")]
    [InlineData("Could not open /home/rin/log.txt")]
    [InlineData("Could not reach https://modbot.example/api")]
    [InlineData("{Everything}")]
    public void Withholds_wording_that_holds_a_path_an_address_or_nothing_at_all(string template)
    {
        var sink = new ErrorLineSink();

        sink.Emit(Event(LogEventLevel.Error, template));

        Assert.Equal(ErrorLineSink.Withheld, Assert.Single(sink.TakeNew()).What);
    }

    [Fact]
    public void Cuts_the_wording_and_the_area_to_the_length_the_server_keeps()
    {
        var sink = new ErrorLineSink();

        sink.Emit(Event(LogEventLevel.Error, new string('a', 300), context: "Modbot.Companion." + new string('b', 80)));

        var line = Assert.Single(sink.TakeNew());
        Assert.Equal(CompanionHealthWords.MaxWhat, line.What!.Length);
        Assert.Equal(CompanionHealthWords.MaxArea, line.Area!.Length);
    }

    [Fact]
    public void Counts_a_repeat_that_has_not_been_taken_instead_of_adding_a_line()
    {
        var sink = new ErrorLineSink();

        sink.Emit(Event(LogEventLevel.Warning, "Live link dropped {Why}"));
        sink.Emit(Event(LogEventLevel.Warning, "Live link dropped {Why}"));

        Assert.Equal(2, Assert.Single(sink.TakeNew()).Times);
    }

    [Fact]
    public void A_repeat_after_the_line_was_taken_starts_a_new_line()
    {
        var sink = new ErrorLineSink();

        sink.Emit(Event(LogEventLevel.Warning, "Live link dropped"));
        Assert.Single(sink.TakeNew());

        sink.Emit(Event(LogEventLevel.Warning, "Live link dropped"));
        Assert.Equal(1, Assert.Single(sink.TakeNew()).Times);
    }

    [Fact]
    public void Ignores_anything_below_a_warning_and_gives_each_line_once()
    {
        var sink = new ErrorLineSink();

        sink.Emit(Event(LogEventLevel.Information, "Started"));
        sink.Emit(Event(LogEventLevel.Warning, "Something slipped"));

        Assert.Single(sink.TakeNew());
        Assert.Empty(sink.TakeNew());
    }

    [Fact]
    public void Keeps_the_newest_twenty_and_drops_the_oldest()
    {
        var sink = new ErrorLineSink();

        for (var i = 0; i < 30; i++)
            sink.Emit(Event(LogEventLevel.Error, $"Problem {i}"));

        var lines = sink.TakeNew();
        Assert.Equal(CompanionHealthWords.MaxErrorsPerReport, lines.Count);
        Assert.Equal("Problem 10", lines[0].What);
    }
}
