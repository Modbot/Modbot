using System.Net;
using System.Runtime.CompilerServices;
using NSubstitute;
using VRChat.API.Api;
using VRChat.API.Client;
using VRChat.API.Model;

namespace Modbot.VRChat.Tests.Fakes;

/// <summary>
/// The group calendar writes -- create, update, delete -- recorded in order, answering 200 unless a
/// test queues another status; and the group's list of events, which every create that went through
/// is added to.
/// </summary>
public sealed class FakeCalendar
{
    private readonly Queue<(HttpStatusCode Status, bool Saved, string Message)> _statuses = new();
    private int _nextId = 1;

    /// <summary>What the group's calendar holds, as the list call returns it.</summary>
    public List<CalendarEvent> OnVRChat { get; } = [];

    /// <summary>How many times the list was read.</summary>
    public int Lists { get; private set; }

    /// <summary>
    /// Repeating events as VRChat keeps them: the series, with its rule, which only a read of the one
    /// event returns. The list holds their dates instead.
    /// </summary>
    public List<CalendarEvent> Series { get; } = [];

    /// <summary>How many times one event was read on its own.</summary>
    public int Gets { get; private set; }

    /// <summary>What the list call answers with.</summary>
    public HttpStatusCode ListStatus { get; set; } = HttpStatusCode.OK;

    /// <summary>When set, the list answers this many rows a page, by offset, saying when more follow.</summary>
    public int? PageSize { get; set; }

    /// <summary>When set, the list answers only the events that start in the month asked for.</summary>
    public bool ListByMonth { get; set; }

    /// <summary>The month each read of the list asked for, in order.</summary>
    public List<DateTime?> ListedMonths { get; } = [];

    /// <summary>Every create body, in order.</summary>
    public List<CreateCalendarEventRequest> Creates { get; } = [];

    /// <summary>Every update: the VRChat event id and the body.</summary>
    public List<(string Id, UpdateCalendarEventRequest Body)> Updates { get; } = [];

    /// <summary>Every delete, by VRChat event id.</summary>
    public List<string> Deletes { get; } = [];

    /// <summary>Every write of any kind, in order, including ones answered with a failure.</summary>
    public int Calls { get; private set; }

    /// <summary>
    /// What VRChat makes of a create's title before it saves it. Seen 2026-10-01: an en dash
    /// dropped, and "." turned into a look-alike dot.
    /// </summary>
    public Func<string, string>? SavesTitleAs { get; set; }

    /// <summary>Makes the next write answer with this status instead of 200.</summary>
    public FakeCalendar Answer(HttpStatusCode status)
    {
        _statuses.Enqueue((status, false, "no"));
        return this;
    }

    /// <summary>
    /// Makes the next create save the event and still answer with this status, the way VRChat's
    /// 500 can.
    /// </summary>
    public FakeCalendar SaveButAnswer(HttpStatusCode status)
    {
        _statuses.Enqueue((status, true, "no"));
        return this;
    }

    /// <summary>Makes the next write answer with this status and VRChat's refusal body.</summary>
    public FakeCalendar Refuse(HttpStatusCode status, string message)
    {
        _statuses.Enqueue((status, false, message));
        return this;
    }

    public ICalendarApi Build()
    {
        var calendar = Substitute.For<ICalendarApi>();

        calendar
            .CreateGroupCalendarEventWithHttpInfoAsync(Arg.Any<string>(), Arg.Any<CreateCalendarEventRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                Calls++;
                var (status, saved, message) = NextStatus();
                var request = call.ArgAt<CreateCalendarEventRequest>(1);

                if (status != HttpStatusCode.OK && !saved)
                    return Task.FromResult(Failure<CalendarEvent>(status, message));

                Creates.Add(request);
                var created = Event($"cal_{_nextId++}", SavesTitleAs?.Invoke(request.Title) ?? request.Title, request.StartsAt);
                created.EndsAt = request.EndsAt;
                OnVRChat.Add(created);

                return Task.FromResult(status == HttpStatusCode.OK ? Ok(created) : Failure<CalendarEvent>(status, message));
            });

        calendar
            .UpdateGroupCalendarEventWithHttpInfoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<UpdateCalendarEventRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                Calls++;
                var (status, _, message) = NextStatus();
                if (status != HttpStatusCode.OK)
                    return Task.FromResult(Failure<CalendarEvent>(status, message));

                var id = call.ArgAt<string>(1);
                Updates.Add((id, call.ArgAt<UpdateCalendarEventRequest>(2)));
                return Task.FromResult(Ok(Event(id)));
            });

        calendar
            .DeleteGroupCalendarEventWithHttpInfoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                Calls++;
                var (status, _, message) = NextStatus();
                if (status != HttpStatusCode.OK)
                    return Task.FromResult(Failure<Success>(status, message));

                var id = call.ArgAt<string>(1);
                Deletes.Add(id);
                OnVRChat.RemoveAll(e => e.Id == id);
                return Task.FromResult(new ApiResponse<Success>(HttpStatusCode.OK, new Multimap<string, string>(), new Success(), "{}"));
            });

        calendar
            .GetGroupCalendarEventsWithHttpInfoAsync(
                Arg.Any<string>(), Arg.Any<DateTime?>(), Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<int?>(),
                Arg.Any<DateTime?>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                Lists++;
                var date = call.ArgAt<DateTime?>(1);
                ListedMonths.Add(date);

                if (ListStatus != HttpStatusCode.OK)
                    return Task.FromResult(Failure<PaginatedCalendarEventList>(ListStatus));

                var page = (PaginatedCalendarEventList)RuntimeHelpers.GetUninitializedObject(typeof(PaginatedCalendarEventList));
                List<CalendarEvent> rows = ListByMonth && date is { } month
                    ? [.. OnVRChat.Where(e => e.StartsAt.Year == month.Year && e.StartsAt.Month == month.Month)]
                    : OnVRChat;

                if (PageSize is { } size)
                {
                    var offset = call.ArgAt<int?>(3) ?? 0;
                    page.Results = [.. rows.Skip(offset).Take(size)];
                    page.HasNext = offset + size < rows.Count;
                }
                else
                {
                    page.Results = [.. rows];
                }
                return Task.FromResult(new ApiResponse<PaginatedCalendarEventList>(HttpStatusCode.OK, new Multimap<string, string>(), page, "{}"));
            });

        calendar
            .GetGroupCalendarEventWithHttpInfoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                Gets++;
                if (ListStatus != HttpStatusCode.OK)
                    return Task.FromResult(Failure<CalendarEvent>(ListStatus));

                var id = call.ArgAt<string>(1);
                var found = Series.Concat(OnVRChat).FirstOrDefault(e => e.Id == id);

                return Task.FromResult(found is null ? Failure<CalendarEvent>(HttpStatusCode.NotFound) : Ok(found));
            });

        return calendar;
    }

    /// <summary>
    /// An event as VRChat's calendar returns it, with the fields Modbot reads; built without the
    /// SDK's many required ones.
    /// </summary>
    public static CalendarEvent Made(
        string id,
        string title,
        DateTimeOffset startsAt,
        TimeSpan length,
        DateTimeOffset updatedAt,
        CalendarEventOccurrenceKind kind = CalendarEventOccurrenceKind.Single,
        string? seriesId = null,
        CalendarEventRecurrence? recurrence = null,
        bool featured = false)
    {
        var body = (CalendarEvent)RuntimeHelpers.GetUninitializedObject(typeof(CalendarEvent));
        body.Id = id;
        body.Title = title;
        body.Description = "Made on vrchat.com";
        body.StartsAt = startsAt.UtcDateTime;
        body.EndsAt = (startsAt + length).UtcDateTime;
        body.DurationInMs = (long)length.TotalMilliseconds;
        body.UpdatedAt = updatedAt.UtcDateTime;
        body.CreatedAt = updatedAt.UtcDateTime;
        body.OccurrenceKind = kind;
        body.SeriesId = seriesId!;
        body.Recurrence = recurrence!;
        body.AccessType = CalendarEventAccess.Public;
        body.Category = CalendarEventCategory.FilmMedia;
        body.Languages = [];
        body.Platforms = [];
        body.Tags = [];
        body.Featured = featured;
        body.HostEarlyJoinMinutes = 60;
        body.GuestEarlyJoinMinutes = 5;
        body.CloseInstanceAfterEndMinutes = 5;
        body.ImageId = "file_picture";
        body.ImageUrl = "https://api.vrchat.cloud/api/1/file/file_picture/1/file";
        return body;
    }

    private (HttpStatusCode Status, bool Saved, string Message) NextStatus() =>
        _statuses.Count > 0 ? _statuses.Dequeue() : (HttpStatusCode.OK, false, "no");

    private static ApiResponse<CalendarEvent> Ok(CalendarEvent body) =>
        new(HttpStatusCode.OK, new Multimap<string, string>(), body, "{}");

    private static ApiResponse<T> Failure<T>(HttpStatusCode status, string message = "no") =>
        new(status, new Multimap<string, string>(), default!, $"{{\"error\":{{\"message\":\"{message}\"}}}}");

    /// <summary>A calendar event with only what the tests read, built without its many required fields.</summary>
    private static CalendarEvent Event(string id, string? title = null, DateTime startsAt = default)
    {
        var body = (CalendarEvent)RuntimeHelpers.GetUninitializedObject(typeof(CalendarEvent));
        body.Id = id;
        body.Title = title!;
        body.StartsAt = startsAt;
        return body;
    }
}
