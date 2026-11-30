using Modbot.Companion.CloudBackup;
using Modbot.Companion.Ingest;
using Modbot.Companion.Instances;
using Modbot.Companion.LogReading;
using Modbot.Companion.Pipeline;
using Modbot.Companion.Tests.CloudBackup;
using Modbot.Companion.Tests.LogReading;
using Modbot.Companion.Time;
using Modbot.TestSupport;

namespace Modbot.Companion.Tests.Pipeline;

/// <summary>
/// One log, several servers: the multi-server shape end to end, against the real fixture.
/// </summary>
public sealed class CompanionEngineTests : IDisposable
{
    private sealed class CapturingTransport : IIngestTransport
    {
        public Dictionary<string, List<CompanionEvent>> ByServer { get; } = new(StringComparer.Ordinal);

        public Task<IngestResult> SendAsync(ServerPairing pairing, EventBatch batch, CancellationToken ct)
        {
            if (!ByServer.TryGetValue(pairing.ServerId, out var events))
                ByServer[pairing.ServerId] = events = [];

            events.AddRange(batch.Events);
            return Task.FromResult(new IngestResult(IngestOutcome.Accepted, batch.Events.Count));
        }
    }

    private sealed class FixedTimeProbe(TimeSpan offset) : IServerTimeProbe
    {
        public int Calls { get; private set; }

        public Task<ClockSample?> MeasureAsync(ServerPairing pairing, CancellationToken ct)
        {
            Calls++;
            var now = DateTimeOffset.UnixEpoch;
            return Task.FromResult<ClockSample?>(new ClockSample(now, now + offset, now));
        }
    }

    /// <summary>What the backup, the voice or the notices were offered.</summary>
    private sealed class RecordingSink : IObservationSink
    {
        public List<ObservedPresence> Offered { get; } = [];

        public void Offer(IReadOnlyList<ObservedPresence> observations) => Offered.AddRange(observations);
    }

    private static readonly TimeZoneInfo Utc =
        TimeZoneInfo.CreateCustomTimeZone("Test/Utc", TimeSpan.Zero, "UTC", "UTC");

    private readonly string _directory = Directory.CreateTempSubdirectory("modbot-engine-").FullName;
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 9, 12, 20, 0, 0, TimeSpan.Zero));
    private readonly CapturingTransport _transport = new();

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string LogDirectory => Path.Combine(_directory, "logs");

    private PresenceObserver Observer()
    {
        Directory.CreateDirectory(LogDirectory);
        return new PresenceObserver(new VRChatLogTail(LogDirectory), _clock);
    }

    private ServerConnection Connection(string serverId, string managedGroupId)
    {
        var pairing = new ServerPairing(
            serverId, new Uri($"https://{serverId}.example"), $"token-{serverId}", managedGroupId);
        var serverClock = new ServerClock(_clock);

        return new ServerConnection(
            pairing,
            new FileEventBuffer(Path.Combine(_directory, $"{serverId}.jsonl"), _clock),
            new PresenceEventMapper(new LogTimestampConverter(Utc), serverClock),
            serverClock,
            _transport,
            _clock,
            companionVersion: "2026.9.0");
    }

    private void CopyFixture()
        => File.Copy(LogFixture.Path, Path.Combine(LogDirectory, "output_log_2026-09-03_20-26-45.txt"));

    private void AppendLive(params string[] lines)
        => File.AppendAllLines(Path.Combine(LogDirectory, "output_log_2026-09-03_20-26-45.txt"), lines);

    private async Task DrainAsync(CompanionEngine engine)
    {
        await engine.TickAsync(TestContext.Current.CancellationToken);
        _clock.Advance(ServerConnection.DefaultBatchInterval);
        await engine.TickAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task OneLogFeedsEveryServerWithoutBeingReadTwice()
    {
        var observer = Observer();
        CopyFixture();

        var cats = Connection("cats", LogFixture.GroupId);
        var dogs = Connection("dogs", "grp_dogs");
        var engine = new CompanionEngine(observer, _clock, [cats, dogs]);

        // Prime on the history, then produce something live in the group instance.
        await engine.TickAsync(TestContext.Current.CancellationToken);
        AppendLive(
            "2026.09.03 21:00:00 Debug      -  [Behaviour] Joining " + LogFixture.GroupLocation,
            "2026.09.03 21:00:01 Debug      -  [Behaviour] OnPlayerJoined roster (usr_roster)",
            "2026.09.03 21:00:02 Debug      -  [Behaviour] OnPlayerJoined bin¹ (" + LogFixture.LocalUserId + ")",
            "2026.09.03 21:00:30 Debug      -  [Behaviour] OnPlayerJoined newcomer (usr_newcomer)");

        await DrainAsync(engine);

        Assert.Equal(3, _transport.ByServer["cats"].Count);
        Assert.False(_transport.ByServer.ContainsKey("dogs"));
    }

    [Fact]
    public async Task WhatTheLogCompletesInAPlainInstanceIsOfferedToAListenerAndStillSentToNobody()
    {
        var observer = Observer();
        CopyFixture();

        var cats = Connection("cats", LogFixture.GroupId);
        var engine = new CompanionEngine(observer, _clock, [cats]);

        var offered = new List<ObservedPresence>();
        engine.Observed += observed => offered.AddRange(observed);

        await engine.TickAsync(TestContext.Current.CancellationToken);
        AppendLive(
            "2026.09.03 21:00:00 Debug      -  [Behaviour] Joining wrld_w:777~region(use)",
            "2026.09.03 21:00:01 Debug      -  [Behaviour] OnPlayerJoined roster (usr_roster)",
            "2026.09.03 21:00:02 Debug      -  [Behaviour] OnPlayerJoined bin¹ (" + LogFixture.LocalUserId + ")",
            "2026.09.03 21:00:30 Debug      -  [Behaviour] OnPlayerJoined newcomer (usr_newcomer)");

        await engine.TickAsync(TestContext.Current.CancellationToken);

        // The overlay's list for an instance no group owns is made from these, and from the names
        // the engine holds; the router still drops all of it, so no server hears of it.
        //
        // Five come out of this turn, not three. The three lines written here are three in the new
        // instance. The first live line after the replay also restates, once, who the fixture's
        // log left standing in its last instance ("already here", c9463c9e): the friends-only
        // Popcorn Palace, with -winter~ and the moderator in it. That is deliberate, and it is
        // what the overlay's Audit Log shows as "Already here" (f9dc763b), so it is offered too.
        Assert.Equal(5, offered.Count);
        Assert.All(offered, o => Assert.False(o.Instance.IsGroupInstance));

        var inTheNewInstance = offered.Where(o => o.Instance.WorldId == "wrld_w").ToList();
        Assert.Equal(3, inTheNewInstance.Count);

        var alreadyThere = offered.Except(inTheNewInstance).ToList();
        Assert.Equal(2, alreadyThere.Count);
        Assert.All(alreadyThere, o => Assert.Equal(PresenceKind.PresenceObserved, o.Kind));
        Assert.Contains(alreadyThere, o => o.DisplayName == "-winter~");

        Assert.Contains(engine.PeopleHere, p => p.UserId == "usr_newcomer" && p.DisplayName == "newcomer");
        Assert.Contains(engine.PeopleHere, p => p.UserId == "usr_roster");

        await DrainAsync(engine);
        Assert.False(_transport.ByServer.ContainsKey("cats"));
    }

    [Fact]
    public async Task AModeratorsOwnPrivateWorldsAreNeverSentToAnybody()
    {
        var observer = Observer();
        CopyFixture();

        var cats = Connection("cats", LogFixture.GroupId);
        var engine = new CompanionEngine(observer, _clock, [cats]);
        await engine.TickAsync(TestContext.Current.CancellationToken);

        AppendLive(
            "2026.09.03 21:00:00 Debug      -  [Behaviour] Joining wrld_private:1~private(usr_friend)~nonce(SECRET)",
            "2026.09.03 21:00:01 Debug      -  [Behaviour] OnPlayerJoined bin¹ (" + LogFixture.LocalUserId + ")",
            "2026.09.03 21:00:30 Debug      -  [Behaviour] OnPlayerJoined someone (usr_someone)");

        var tick = await engine.TickAsync(TestContext.Current.CancellationToken);
        await DrainAsync(engine);

        Assert.Equal(0, tick.Routed);
        Assert.Equal(tick.Observed, tick.Dropped);
        Assert.False(_transport.ByServer.ContainsKey("cats"));
    }

    /// <summary>
    /// One run of a client with the Cloud backup on: the fixture, then two group instances in turn.
    /// Returns what Modbot Cloud was sent and what the paired server, if any, was sent.
    /// </summary>
    private static async Task<(List<string> Cloud, List<CompanionEvent> Server)> RunWithCloudAsync(string directory, bool paired)
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new FakeClock(new DateTimeOffset(2026, 9, 12, 20, 0, 0, TimeSpan.Zero));
        var logs = Directory.CreateDirectory(Path.Combine(directory, "logs")).FullName;
        var logFile = Path.Combine(logs, "output_log_2026-09-03_20-26-45.txt");
        File.Copy(LogFixture.Path, logFile);

        var transport = new CapturingTransport();
        List<ServerConnection> connections = [];
        if (paired)
        {
            var serverClock = new ServerClock(clock);
            connections.Add(new ServerConnection(
                new ServerPairing("cats", new Uri("https://cats.example"), "token-cats", "grp_cats"),
                new FileEventBuffer(Path.Combine(directory, "cats.jsonl"), clock),
                new PresenceEventMapper(new LogTimestampConverter(Utc), serverClock),
                serverClock,
                transport,
                clock,
                companionVersion: "2026.9.0"));
        }

        var cloud = new FakeCloudClient();
        var backup = new CloudEventBackup(new CloudBackupOptions(
            Path.Combine(directory, "cloud"),
            clock,
            cloud,
            new MemoryInstallStore(),
            "2026.9.0",
            TimeZone: Utc,
            Ids: new CountingIds()));

        var engine = new CompanionEngine(new PresenceObserver(new VRChatLogTail(logs), clock), clock, connections, backup: backup);
        await engine.TickAsync(ct);

        File.AppendAllLines(logFile,
        [
            "2026.09.03 21:00:00 Debug      -  [Behaviour] Joining wrld_a:1~group(grp_cats)~region(use)",
            "2026.09.03 21:00:01 Debug      -  [Behaviour] OnPlayerJoined bin¹ (" + LogFixture.LocalUserId + ")",
            "2026.09.03 21:00:05 Debug      -  [Behaviour] OnPlayerJoined cat person (usr_cat)",
            "2026.09.03 21:00:10 Debug      -  [Behaviour] OnLeftRoom",
            "2026.09.03 21:00:20 Debug      -  [Behaviour] Joining wrld_b:2~group(grp_dogs)~region(use)",
            "2026.09.03 21:00:21 Debug      -  [Behaviour] OnPlayerJoined bin¹ (" + LogFixture.LocalUserId + ")",
            "2026.09.03 21:00:25 Debug      -  [Behaviour] OnPlayerJoined dog person (usr_dog)",
        ]);

        await engine.TickAsync(ct);
        clock.Advance(ServerConnection.DefaultBatchInterval);
        await engine.TickAsync(ct);

        await backup.PumpAsync(ct);
        clock.Advance(CloudOutbox.MaxBatchAge);
        while (await backup.PumpAsync(ct))
        {
        }

        var sentToCloud = cloud.Sent
            .SelectMany(s => s.Body.RootElement.GetProperty("events").EnumerateArray())
            .Select(e => e.GetRawText())
            .ToList();

        return (sentToCloud, transport.ByServer.GetValueOrDefault("cats") ?? []);
    }

    [Fact]
    public async Task CloudGetsTheSameEventsWhetherOrNotAnythingIsPaired()
    {
        // Two separate flows from one read: every instance to Modbot Cloud, and each group's own
        // events to its own paired server. Pairing changes the second and never the first.
        var unpaired = await RunWithCloudAsync(Path.Combine(_directory, "unpaired"), paired: false);
        var paired = await RunWithCloudAsync(Path.Combine(_directory, "paired"), paired: true);

        Assert.NotEmpty(unpaired.Cloud);
        Assert.Equal(unpaired.Cloud, paired.Cloud);
        Assert.Contains(paired.Cloud, e => e.Contains("usr_cat", StringComparison.Ordinal));
        Assert.Contains(paired.Cloud, e => e.Contains("usr_dog", StringComparison.Ordinal));

        Assert.Empty(unpaired.Server);
        Assert.Contains(paired.Server, e => e.SubjectId == "usr_cat");
        Assert.All(paired.Server, e => Assert.Equal("grp_cats", e.GroupId));
        Assert.DoesNotContain(paired.Server, e => e.SubjectId == "usr_dog");
    }

    [Fact]
    public async Task TwoGroupsOnOneMachineStaySeparate()
    {
        var observer = Observer();
        CopyFixture();

        var cats = Connection("cats", "grp_cats");
        var dogs = Connection("dogs", "grp_dogs");
        var engine = new CompanionEngine(observer, _clock, [cats, dogs]);
        await engine.TickAsync(TestContext.Current.CancellationToken);

        AppendLive(
            "2026.09.03 21:00:00 Debug      -  [Behaviour] Joining wrld_a:1~group(grp_cats)~region(use)",
            "2026.09.03 21:00:01 Debug      -  [Behaviour] OnPlayerJoined bin¹ (" + LogFixture.LocalUserId + ")",
            "2026.09.03 21:00:05 Debug      -  [Behaviour] OnPlayerJoined cat person (usr_cat)",
            "2026.09.03 21:00:10 Debug      -  [Behaviour] OnLeftRoom",
            "2026.09.03 21:00:20 Debug      -  [Behaviour] Joining wrld_b:2~group(grp_dogs)~region(use)",
            "2026.09.03 21:00:21 Debug      -  [Behaviour] OnPlayerJoined bin¹ (" + LogFixture.LocalUserId + ")",
            "2026.09.03 21:00:25 Debug      -  [Behaviour] OnPlayerJoined dog person (usr_dog)");

        await DrainAsync(engine);

        Assert.All(_transport.ByServer["cats"], e => Assert.Equal("grp_cats", e.GroupId));
        Assert.All(_transport.ByServer["dogs"], e => Assert.Equal("grp_dogs", e.GroupId));
        Assert.DoesNotContain(_transport.ByServer["cats"], e => e.SubjectId == "usr_dog");
        Assert.DoesNotContain(_transport.ByServer["dogs"], e => e.SubjectId == "usr_cat");
    }

    [Fact]
    public async Task PausingOneServerDoesNotPauseTheOther()
    {
        var observer = Observer();
        CopyFixture();

        var cats = Connection("cats", "grp_shared");
        var dogs = Connection("dogs", "grp_shared");
        var engine = new CompanionEngine(observer, _clock, [cats, dogs]);
        await engine.TickAsync(TestContext.Current.CancellationToken);

        cats.IsPaused = true;

        AppendLive(
            "2026.09.03 21:00:00 Debug      -  [Behaviour] Joining wrld_a:1~group(grp_shared)",
            "2026.09.03 21:00:01 Debug      -  [Behaviour] OnPlayerJoined bin¹ (" + LogFixture.LocalUserId + ")",
            "2026.09.03 21:00:05 Debug      -  [Behaviour] OnPlayerJoined somebody (usr_somebody)");

        await DrainAsync(engine);

        Assert.False(_transport.ByServer.ContainsKey("cats"));
        Assert.NotEmpty(_transport.ByServer["dogs"]);
    }

    [Fact]
    public async Task EachServerGetsItsOwnIdempotencyKeysForTheSameEvent()
    {
        // Two servers, one observation. Different pairings, different idempotency scopes.
        var observer = Observer();
        CopyFixture();

        var cats = Connection("cats", "grp_shared");
        var dogs = Connection("dogs", "grp_shared");
        var engine = new CompanionEngine(observer, _clock, [cats, dogs]);
        await engine.TickAsync(TestContext.Current.CancellationToken);

        AppendLive(
            "2026.09.03 21:00:00 Debug      -  [Behaviour] Joining wrld_a:1~group(grp_shared)",
            "2026.09.03 21:00:01 Debug      -  [Behaviour] OnPlayerJoined bin¹ (" + LogFixture.LocalUserId + ")",
            "2026.09.03 21:00:05 Debug      -  [Behaviour] OnPlayerJoined somebody (usr_somebody)");

        await DrainAsync(engine);

        var catIds = _transport.ByServer["cats"].Select(e => e.CompanionEventId);
        var dogIds = _transport.ByServer["dogs"].Select(e => e.CompanionEventId);

        Assert.Empty(catIds.Intersect(dogIds, StringComparer.Ordinal));
    }

    [Fact]
    public async Task EachServerAppliesItsOwnClockOffset()
    {
        var observer = Observer();
        CopyFixture();

        var cats = Connection("cats", "grp_shared");
        var dogs = Connection("dogs", "grp_shared");
        cats.ServerClock.Add(new ClockSample(_clock.UtcNow, _clock.UtcNow + TimeSpan.FromMinutes(1), _clock.UtcNow));

        var engine = new CompanionEngine(observer, _clock, [cats, dogs]);
        await engine.TickAsync(TestContext.Current.CancellationToken);

        AppendLive(
            "2026.09.03 21:00:00 Debug      -  [Behaviour] Joining wrld_a:1~group(grp_shared)",
            "2026.09.03 21:00:01 Debug      -  [Behaviour] OnPlayerJoined bin¹ (" + LogFixture.LocalUserId + ")",
            "2026.09.03 21:00:05 Debug      -  [Behaviour] OnPlayerJoined somebody (usr_somebody)");

        await DrainAsync(engine);

        var catTime = _transport.ByServer["cats"].First(e => e.SubjectId == "usr_somebody").OccurredAt;
        var dogTime = _transport.ByServer["dogs"].First(e => e.SubjectId == "usr_somebody").OccurredAt;

        Assert.Equal(TimeSpan.FromMinutes(1), catTime - dogTime);
    }

    [Fact]
    public async Task TheClockIsResyncedPeriodicallyRatherThanPerBatch()
    {
        var observer = Observer();
        CopyFixture();

        var probe = new FixedTimeProbe(TimeSpan.FromSeconds(5));
        var cats = Connection("cats", LogFixture.GroupId);
        var engine = new CompanionEngine(observer, _clock, [cats], probe);

        await engine.TickAsync(TestContext.Current.CancellationToken);
        await engine.TickAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, probe.Calls);

        _clock.Advance(CompanionEngine.ClockCheckInterval + TimeSpan.FromMinutes(1));
        await engine.TickAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, probe.Calls);
        Assert.Equal(TimeSpan.FromSeconds(5), cats.ServerClock.Offset);
    }

    [Fact]
    public async Task AQuietTickDoesNothing()
    {
        var observer = Observer();
        CopyFixture();
        var engine = new CompanionEngine(observer, _clock, [Connection("cats", LogFixture.GroupId)]);
        await engine.TickAsync(TestContext.Current.CancellationToken);

        var tick = await engine.TickAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new EngineTick(0, 0, 0, 0), tick);
    }

    [Fact]
    public async Task UnpairingLeavesNothingOfThatGroupsDataOnDisk()
    {
        var observer = Observer();
        CopyFixture();

        var buffer = new FileEventBuffer(Path.Combine(_directory, "cats.jsonl"), _clock);
        var serverClock = new ServerClock(_clock);
        var cats = new ServerConnection(
            new ServerPairing("cats", new Uri("https://cats.example"), "t", "grp_cats"),
            buffer,
            new PresenceEventMapper(new LogTimestampConverter(Utc), serverClock),
            serverClock,
            _transport,
            _clock,
            "2026.9.0");

        var engine = new CompanionEngine(observer, _clock, [cats]);
        await engine.TickAsync(TestContext.Current.CancellationToken);

        AppendLive(
            "2026.09.03 21:00:00 Debug      -  [Behaviour] Joining wrld_a:1~group(grp_cats)",
            "2026.09.03 21:00:01 Debug      -  [Behaviour] OnPlayerJoined bin¹ (" + LogFixture.LocalUserId + ")",
            "2026.09.03 21:00:05 Debug      -  [Behaviour] OnPlayerJoined somebody (usr_somebody)");
        await engine.TickAsync(TestContext.Current.CancellationToken);
        Assert.True(cats.Pending > 0);

        engine.Remove(cats, buffer);

        Assert.Equal(0, buffer.Count);
        Assert.Empty(File.ReadAllText(Path.Combine(_directory, "cats.jsonl")).Trim());
    }

    [Fact]
    public async Task AQuietReportReachesTheServer_ButNotTheBackupTheVoiceOrTheNotices()
    {
        Directory.CreateDirectory(LogDirectory);
        var observer = new PresenceObserver(new VRChatLogTail(LogDirectory, heldByWriter: _ => true), _clock);
        var cats = Connection("cats", "grp_cats");
        var backup = new RecordingSink();
        var voice = new RecordingSink();
        var notices = new RecordingSink();
        var engine = new CompanionEngine(observer, _clock, [cats], backup: backup, voice: voice, notices: notices);

        var observed = new List<ObservedPresence>();
        engine.Observed += offered => observed.AddRange(offered);
        await engine.TickAsync(TestContext.Current.CancellationToken);

        var first = Path.Combine(LogDirectory, "output_log_2026-09-03_20-26-45.txt");
        var second = Path.Combine(LogDirectory, "output_log_2026-09-03_20-40-00.txt");
        const string Joining = "2026.09.03 21:00:00 Debug      -  [Behaviour] Joining wrld_a:1~group(grp_cats)~region(use)";

        static string In(string time, string text) => $"2026.09.03 {time} Debug      -  [Behaviour] {text}";

        // Two clients in one group instance: each says it is here, quietly.
        File.AppendAllLines(first,
        [
            Joining, In("21:00:01", "OnPlayerJoined mod (usr_mod)"), In("21:00:01", "Initialized PlayerAPI \"mod\" is local"),
            In("21:00:02", "OnPlayerJoined alt (usr_alt)"),
        ]);
        File.AppendAllLines(second,
        [
            Joining, In("21:00:02", "OnPlayerJoined mod (usr_mod)"), In("21:00:02", "OnPlayerJoined alt (usr_alt)"),
            In("21:00:02", "Initialized PlayerAPI \"alt\" is local"),
        ]);
        await DrainAsync(engine);

        // The second goes silent, and the first leaves a few minutes later: a quiet stop for it.
        for (var minute = 0; minute < 3; minute++)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            File.AppendAllLines(first, ["2026.09.03 21:03:00 Debug      -  [IK Debug Log] fps"]);
            await engine.TickAsync(TestContext.Current.CancellationToken);
        }

        File.AppendAllLines(first, [In("21:04:00", "OnLeftRoom"), In("21:04:00", "OnPlayerLeft mod (usr_mod)")]);
        await DrainAsync(engine);

        // Both kinds of quiet report were completed, and the listener heard them.
        Assert.Equal(2, observed.Count(o => o.Kind is PresenceKind.ClientHere && o.Quiet));
        Assert.Single(observed, o => o.Kind is PresenceKind.LogStopped && o.Quiet);

        // The backup, the voice and the notices were given everything else, and nothing quiet.
        var loud = observed.Where(o => !o.Quiet).ToList();
        Assert.Contains(loud, o => o.Kind is PresenceKind.Left && o.SubjectId == "usr_mod");
        Assert.All([backup, voice, notices], sink => Assert.Equal(loud, sink.Offered));

        // The server is sent them, each in the account's own name.
        var sent = _transport.ByServer["cats"];
        Assert.Equal(
            [("usr_alt", "usr_alt"), ("usr_mod", "usr_mod")],
            sent.Where(e => e.Type is CompanionEventType.ClientHere)
                .Select(e => (e.SubjectId, e.SignedInAs!))
                .OrderBy(e => e.SubjectId, StringComparer.Ordinal));
        var stop = Assert.Single(sent, e => e.Type is CompanionEventType.LogStopped);
        Assert.Equal(("usr_alt", "usr_alt"), (stop.SubjectId, stop.SignedInAs));
    }
}
