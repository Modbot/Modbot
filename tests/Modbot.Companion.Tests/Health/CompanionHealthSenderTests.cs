using Modbot.Companion.Health;
using Modbot.Companion.Ingest;
using Modbot.Companion.Instances;
using Modbot.Companion.Pipeline;
using Modbot.Companion.Presentation;
using Modbot.Companion.Time;
using Modbot.Shared.Companion;
using Modbot.TestSupport;

namespace Modbot.Companion.Tests.Health;

/// <summary>
/// When the companion tells a server how it is doing (companion health, issue #5): about once a
/// minute, sooner on a change but never within fifteen seconds, with backoff, nothing while paused
/// apart from one last note, and one last note each when the switch goes off or the client closes.
/// </summary>
public sealed class CompanionHealthSenderTests : IDisposable
{
    private sealed class FakeClient : ICompanionHealthClient
    {
        public List<(string ServerId, CompanionHealthReport Report)> Sent { get; } = [];

        public CompanionHealthOutcome Answer { get; set; } = CompanionHealthOutcome.Sent;

        public Task<CompanionHealthOutcome> SendAsync(
            ServerPairing pairing, CompanionHealthReport report, CancellationToken cancellationToken)
        {
            Sent.Add((pairing.ServerId, report));
            return Task.FromResult(Answer);
        }
    }

    private sealed class FakeErrors : IHealthErrorSource
    {
        public List<CompanionHealthError> Waiting { get; } = [];

        public IReadOnlyList<CompanionHealthError> TakeNew()
        {
            var taken = Waiting.ToList();
            Waiting.Clear();
            return taken;
        }
    }

    private sealed class NoTransport : IIngestTransport
    {
        public Task<IngestResult> SendAsync(ServerPairing pairing, EventBatch batch, CancellationToken ct)
            => Task.FromResult(new IngestResult(IngestOutcome.Accepted, batch.Events.Count));
    }

    private static readonly TimeZoneInfo Utc =
        TimeZoneInfo.CreateCustomTimeZone("Test/Utc", TimeSpan.Zero, "UTC", "UTC");

    private readonly string _directory = Directory.CreateTempSubdirectory("modbot-health-").FullName;
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeClient _client = new();
    private readonly FakeErrors _errors = new();
    private readonly List<ServerConnection> _connections = [];
    private readonly CompanionHealthSender _sender;
    private bool _enabled = true;
    private LogHealthStatus _log = LogHealthStatus.Healthy;

    public CompanionHealthSenderTests()
    {
        _connections.Add(Connection("cats"));

        // A first failure waits two minutes, so the backoff is longer than the usual minute.
        _sender = new CompanionHealthSender(
            _client,
            _clock,
            Snapshot,
            () => _connections,
            () => _enabled,
            _errors,
            new BackoffPolicy(TimeSpan.FromSeconds(240), TimeSpan.FromMinutes(5), 2.0, () => 0.0));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ServerConnection Connection(string serverId)
    {
        var pairing = new ServerPairing(serverId, new Uri("https://modbot.example"), "token", "grp_" + serverId);
        var serverClock = new ServerClock(_clock);

        return new ServerConnection(
            pairing,
            new FileEventBuffer(Path.Combine(_directory, serverId + ".jsonl"), _clock),
            new PresenceEventMapper(new LogTimestampConverter(Utc), serverClock),
            serverClock,
            new NoTransport(),
            _clock,
            companionVersion: "2026.12.0");
    }

    private CompanionAppSnapshot Snapshot()
        => new(
            Servers: [.. _connections.Select(c => new ServerRow(
                c.ServerId, "modbot.example", c.ManagedGroupId, c.Name, null, c.State, c.IsPaused, c.Pending, 0, 0, string.Empty, "Live"))],
            Events: [],
            LogStatus: _log,
            LogDetail: string.Empty,
            LinesRead: 0,
            BehaviourLines: 0,
            RecognisedEvents: 0,
            Warnings: [],
            LastPairing: null,
            PairingPage: "https://modbot.example/pair");

    private Task Tick() => _sender.TickAsync(Ct);

    private void Wait(int seconds) => _clock.Advance(TimeSpan.FromSeconds(seconds));

    [Fact]
    public async Task The_first_report_goes_at_once_and_then_one_a_minute()
    {
        await Tick();
        Assert.Single(_client.Sent);

        Wait(30);
        await Tick();
        Assert.Single(_client.Sent);

        Wait(31);
        await Tick();
        Assert.Equal(2, _client.Sent.Count);
        Assert.Equal("live", _client.Sent[1].Report.LiveLink);
    }

    [Fact]
    public async Task A_change_goes_sooner_but_never_within_fifteen_seconds()
    {
        await Tick();

        Wait(5);
        _log = LogHealthStatus.Quiet;
        await Tick();
        Assert.Single(_client.Sent);

        Wait(11);
        await Tick();
        Assert.Equal(2, _client.Sent.Count);
        Assert.Equal("quiet", _client.Sent[1].Report.LogReading);
    }

    [Fact]
    public async Task An_error_line_is_sent_once_and_sooner_than_a_minute()
    {
        await Tick();
        _errors.Waiting.Add(new CompanionHealthError(_clock.UtcNow, "error", "clips", "Could not save the clip", "IOException", 1));

        Wait(16);
        await Tick();
        Assert.Equal(2, _client.Sent.Count);
        Assert.Equal("Could not save the clip", Assert.Single(_client.Sent[1].Report.Errors!).What);

        Wait(61);
        await Tick();
        Assert.Equal(3, _client.Sent.Count);
        Assert.Empty(_client.Sent[2].Report.Errors!);
    }

    [Fact]
    public async Task A_failed_send_waits_out_the_backoff_and_loses_no_error_line()
    {
        _errors.Waiting.Add(new CompanionHealthError(_clock.UtcNow, "error", "clips", "Could not save the clip", null, 1));
        _client.Answer = CompanionHealthOutcome.Failed;
        await Tick();
        Assert.Single(_client.Sent);

        Wait(90);
        await Tick();
        Assert.Single(_client.Sent);

        _client.Answer = CompanionHealthOutcome.Sent;
        Wait(31);
        await Tick();
        Assert.Equal(2, _client.Sent.Count);
        Assert.Equal("Could not save the clip", Assert.Single(_client.Sent[1].Report.Errors!).What);
    }

    [Fact]
    public async Task A_refused_token_stops_it_for_good()
    {
        _connections.Add(Connection("dogs"));
        _client.Answer = CompanionHealthOutcome.Refused;
        await Tick();
        Assert.Equal(2, _client.Sent.Count);

        _client.Answer = CompanionHealthOutcome.Sent;
        Wait(600);
        await Tick();

        // Both were refused on their first report, so neither is told anything more.
        Assert.Equal(2, _client.Sent.Count);
    }

    [Fact]
    public async Task An_older_server_with_no_such_route_stops_it_quietly()
    {
        _client.Answer = CompanionHealthOutcome.NotSupported;
        await Tick();

        _client.Answer = CompanionHealthOutcome.Sent;
        Wait(600);
        await Tick();

        Assert.Single(_client.Sent);
    }

    [Fact]
    public async Task Too_many_reports_is_not_retried_at_once_and_keeps_the_error_lines()
    {
        _errors.Waiting.Add(new CompanionHealthError(_clock.UtcNow, "error", "clips", "Could not save the clip", null, 1));
        _client.Answer = CompanionHealthOutcome.TooSoon;
        await Tick();

        Wait(2);
        await Tick();
        Assert.Single(_client.Sent);

        _client.Answer = CompanionHealthOutcome.Sent;
        Wait(16);
        await Tick();
        Assert.Equal(2, _client.Sent.Count);
        Assert.Single(_client.Sent[1].Report.Errors!);
    }

    [Fact]
    public async Task A_paused_server_gets_one_last_note_and_then_nothing_until_it_is_resumed()
    {
        await Tick();
        _connections[0].IsPaused = true;

        Wait(20);
        await Tick();
        Assert.Equal(2, _client.Sent.Count);
        Assert.True(_client.Sent[1].Report.Paused);

        Wait(300);
        await Tick();
        Assert.Equal(2, _client.Sent.Count);

        _connections[0].IsPaused = false;
        await Tick();
        Assert.Equal(3, _client.Sent.Count);
        Assert.False(_client.Sent[2].Report.Paused);
    }

    [Fact]
    public async Task A_server_paused_from_the_start_is_told_so_once()
    {
        _connections[0].IsPaused = true;

        await Tick();
        Wait(300);
        await Tick();

        var only = Assert.Single(_client.Sent);
        Assert.True(only.Report.Paused);
    }

    [Fact]
    public async Task Turning_the_switch_off_sends_one_last_note_and_then_nothing_until_it_is_back_on()
    {
        _connections.Add(Connection("dogs"));
        _connections[1].IsPaused = true;
        await Tick();
        _client.Sent.Clear();

        _enabled = false;
        await Tick();

        // The paused server was already told "paused" and hears nothing about the switch.
        var note = Assert.Single(_client.Sent);
        Assert.Equal("cats", note.ServerId);
        Assert.True(note.Report.TurnedOff);

        Wait(600);
        await Tick();
        Assert.Single(_client.Sent);

        _enabled = true;
        await Tick();
        Assert.Equal(2, _client.Sent.Count);
        Assert.False(_client.Sent[1].Report.TurnedOff);
    }

    [Fact]
    public async Task A_switch_that_was_off_from_the_start_sends_nothing()
    {
        _enabled = false;

        await Tick();
        Wait(600);
        await Tick();

        Assert.Empty(_client.Sent);
    }

    [Fact]
    public async Task Closing_sends_one_last_note_to_each_server_that_is_not_paused()
    {
        _connections.Add(Connection("dogs"));
        _connections[1].IsPaused = true;

        await _sender.CloseAsync(Ct);

        var note = Assert.Single(_client.Sent);
        Assert.Equal("cats", note.ServerId);
        Assert.True(note.Report.Closing);
        Assert.Equal("stopped", note.Report.LiveLink);
    }

    [Fact]
    public async Task Closing_with_the_switch_off_sends_nothing()
    {
        _enabled = false;

        await _sender.CloseAsync(Ct);

        Assert.Empty(_client.Sent);
    }

    [Fact]
    public async Task Each_server_keeps_its_own_error_lines()
    {
        _connections.Add(Connection("dogs"));
        _errors.Waiting.Add(new CompanionHealthError(_clock.UtcNow, "error", "clips", "Could not save the clip", null, 1));

        // Both servers are offered the line, each from its own list.
        await Tick();
        Assert.All(_client.Sent, s => Assert.Single(s.Report.Errors!));
    }
}
