using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Api.Features.DiscordChannels;
using Modbot.Api.Tests.Features.Audit;
using Modbot.Core.Calendar;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Discord;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.Features.DiscordChannels;

/// <summary>
/// The Discord channel, message and event routes: each needs its own permission, a category with
/// channels in it is not deleted, a permission the bot lacks is a 409 that names it, and an event
/// Modbot sent is set beside what Discord holds.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class DiscordChannelTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly PostgresFixture _db;

    public DiscordChannelTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DiscordChannelView Channel(string id, string name, string kind = DiscordChannelTypes.Text)
        => new(id, name, kind, null, null, 0, $"https://discord.com/channels/1/{id}", []);

    private sealed class FakeChannelActions : IDiscordChannelActions
    {
        public DiscordCall<DiscordChannelView>? Answer { get; set; }

        public List<string> Calls { get; } = [];

        public List<DiscordOverwriteSet> LastSet { get; } = [];

        private DiscordCall<DiscordChannelView> Reply(string call, string id)
        {
            Calls.Add(call);
            return Answer ?? DiscordCall<DiscordChannelView>.Ok(Channel(id, "made"));
        }

        public Task<DiscordCall<DiscordChannelView>> CreateAsync(DiscordChannelMake make, string reason, CancellationToken ct = default)
            => Task.FromResult(Reply("create", "10"));

        public Task<DiscordCall<DiscordChannelView>> ChangeAsync(string channelId, DiscordChannelChange change, string reason, CancellationToken ct = default)
            => Task.FromResult(Reply("change", channelId));

        public Task<DiscordCall<DiscordChannelView>> DeleteAsync(string channelId, string reason, CancellationToken ct = default)
            => Task.FromResult(Reply("delete", channelId));

        public Task<DiscordCall<DiscordChannelView>> SetPermissionsAsync(
            string channelId, IReadOnlyList<DiscordOverwriteSet> set, string reason, CancellationToken ct = default)
        {
            LastSet.Clear();
            LastSet.AddRange(set);
            return Task.FromResult(Reply("permissions", channelId));
        }

        public DiscordCall<DiscordLiveMessage>? MessageAnswer { get; set; }

        public DiscordCall<DiscordLiveEvent>? EventAnswer { get; set; }

        public Task<DiscordCall<DiscordLiveMessage>> DeleteMessageAsync(
            string channelId, string messageId, string reason, CancellationToken ct = default)
        {
            Calls.Add($"delete message {channelId}/{messageId}");
            return Task.FromResult(MessageAnswer ?? DiscordCall<DiscordLiveMessage>.Ok(LiveMessage(messageId, channelId, "hello")));
        }

        public Task<DiscordCall<DiscordLiveEvent>> DeleteEventAsync(string eventId, string reason, CancellationToken ct = default)
        {
            Calls.Add($"delete event {eventId}");
            var now = new DateTimeOffset(2027, 1, 5, 20, 0, 0, TimeSpan.Zero);
            return Task.FromResult(EventAnswer ?? DiscordCall<DiscordLiveEvent>.Ok(LiveEvent(eventId, "Karaoke", now, now.AddHours(1))));
        }
    }

    private static DiscordLiveMessage LiveMessage(string id, string channelId, string text, string? embedTitle = null)
    {
        var made = new DateTimeOffset(2026, 12, 31, 8, 0, 0, TimeSpan.Zero);
        List<DiscordLiveEmbed> embeds = [];

        if (embedTitle is not null)
            embeds.Add(new DiscordLiveEmbed("rich", embedTitle, null, null, null, null, null, null, null, null, null, null, []));

        return new DiscordLiveMessage(
            id,
            channelId,
            new DiscordLiveAuthor("person", "7", "Someone"),
            text,
            embeds,
            [],
            made,
            null,
            $"https://discord.com/channels/1/{channelId}/{id}",
            "default",
            [],
            false,
            null,
            new DiscordLiveMentions([], [], [], false),
            [],
            [],
            null,
            []);
    }

    private sealed class FakeLiveReads : IDiscordLiveReads
    {
        public List<DiscordLiveEvent> Events { get; } = [];

        public DiscordCall<IReadOnlyList<DiscordLiveMessage>>? MessagesAnswer { get; set; }

        public List<DiscordLiveMessage> Messages { get; } = [];

        public Task<DiscordCall<IReadOnlyList<DiscordLiveMessage>>> ReadMessagesAsync(
            string channelId, int limit, string? beforeId, string? afterId, CancellationToken ct = default)
            => Task.FromResult(MessagesAnswer ?? DiscordCall<IReadOnlyList<DiscordLiveMessage>>.Ok([.. Messages]));

        public Task<DiscordCall<DiscordLiveMessage>> ReadMessageAsync(string channelId, string messageId, CancellationToken ct = default)
            => Task.FromResult(Messages.FirstOrDefault(m => m.Id == messageId) is { } found
                ? DiscordCall<DiscordLiveMessage>.Ok(found)
                : DiscordCall<DiscordLiveMessage>.Missing("No such message."));

        public Task<DiscordCall<IReadOnlyList<DiscordLiveEvent>>> ReadEventsAsync(CancellationToken ct = default)
            => Task.FromResult(DiscordCall<IReadOnlyList<DiscordLiveEvent>>.Ok([.. Events]));

        public Task<DiscordCall<DiscordLiveEvent>> ReadEventAsync(string eventId, CancellationToken ct = default)
        {
            var found = Events.FirstOrDefault(e => e.Id == eventId);
            return Task.FromResult(found is null
                ? DiscordCall<DiscordLiveEvent>.Missing("No such event.")
                : DiscordCall<DiscordLiveEvent>.Ok(found));
        }
    }

    /// <summary>What the calendar would send: the event's title and times, in a place called Hall.</summary>
    private sealed class FakePreview : ICalendarDiscordPreview
    {
        public CalendarDiscordPreview Preview(CalendarEvent calendarEvent, VRChatWorld? world, CalendarPreviewContext context)
            => new(
                new CalendarDiscordEventPreview(
                    calendarEvent.Title,
                    calendarEvent.Description,
                    calendarEvent.StartsAt,
                    calendarEvent.EndsAt,
                    "Hall",
                    null),
                new CalendarChannelPostPreview(null, calendarEvent.Title, null, null, 0, [], null, null, []));
    }

    private static async Task<(ReadSurfaceTestHost Host, FakeChannelActions Channels, FakeLiveReads Reads)> StartAsync(PostgresFixture db)
    {
        var channels = new FakeChannelActions();
        var reads = new FakeLiveReads();
        var host = await ReadSurfaceTestHost.StartAsync(
            db,
            configure: s =>
            {
                s.AddSingleton<IDiscordChannelActions>(channels);
                s.AddSingleton<IDiscordLiveReads>(reads);
                s.AddSingleton<ICalendarDiscordPreview>(new FakePreview());
            });

        await host.ResetAsync(Ct);
        return (host, channels, reads);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        ReadSurfaceTestHost host, HttpMethod method, string path, object? body, string cookie)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", cookie);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response)
        => await response.Content.ReadFromJsonAsync<JsonElement>(Json, Ct);

    [Fact]
    public async Task EveryRoute_RefusesAnAccountWithoutItsOwnPermission()
    {
        var (host, channels, _) = await StartAsync(_db);
        await using var _ = host;

        var other = await host.SignedInAsync(ModbotPermissions.ViewAnalytics, Ct);
        var manager = await host.SignedInAsync(ModbotPermissions.ManageDiscordChannels, Ct);

        // Each pair is a route and the permission it asks for; the account holds neither.
        var writes = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Post, "/api/discord/channels", new { name = "news", kind = "text" }),
            (HttpMethod.Patch, "/api/discord/channels/10", new { name = "news" }),
            (HttpMethod.Delete, "/api/discord/channels/10", null),
            (HttpMethod.Put, "/api/discord/channels/10/permissions", Array.Empty<object>()),
            (HttpMethod.Delete, "/api/discord/channels/10/messages/20", null),
            (HttpMethod.Delete, "/api/discord/events/30", null),
        };

        foreach (var (method, path, body) in writes)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(host, method, path, body, other)).StatusCode);
        }

        Assert.Empty(channels.Calls);

        // The messages and the events are not Manage Discord channels' to read.
        Assert.Equal(HttpStatusCode.Forbidden, (await host.GetAsync("/api/discord/channels/10/messages", manager, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.GetAsync("/api/discord/channels/10/messages/20", manager, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.GetAsync("/api/discord/events", manager, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.GetAsync("/api/discord/events/30", manager, Ct)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await host.GetAsync($"/api/calendar/events/{Guid.NewGuid()}/discord-check", manager, Ct)).StatusCode);

        // And the permission of each does let it through.
        var reader = await host.SignedInAsync(ModbotPermissions.ReadDiscordMessages, Ct);
        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/api/discord/channels/10/messages", reader, Ct)).StatusCode);

        var calendar = await host.SignedInAsync(ModbotPermissions.ViewCalendar, Ct);
        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/api/discord/events", calendar, Ct)).StatusCode);

        // Reading a message or the calendar is not the right to delete one.
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(host, HttpMethod.Delete, "/api/discord/channels/10/messages/20", null, reader)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(host, HttpMethod.Delete, "/api/discord/events/30", null, calendar)).StatusCode);
        Assert.Empty(channels.Calls);
    }

    [Fact]
    public async Task EveryRoute_RefusesASignedOutVisitor()
    {
        var (host, _, _) = await StartAsync(_db);
        await using var _ = host;

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync("/api/discord/events", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync("/api/discord/channels/10/messages", Ct)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await host.Client.PostAsJsonAsync("/api/discord/channels", new { name = "news", kind = "text" }, Ct)).StatusCode);
    }

    [Fact]
    public async Task ACategoryWithChannelsIn_IsNotDeleted_AndTheAnswerNamesWhatIsInIt()
    {
        var (host, channels, _) = await StartAsync(_db);
        await using var _ = host;
        var cookie = await host.SignedInAsync(ModbotPermissions.ManageDiscordChannels, Ct);

        channels.Answer = DiscordCall<DiscordChannelView>.Holds(
            "The category still has channels in it.", ["general", "voice lounge"]);

        var response = await SendAsync(host, HttpMethod.Delete, "/api/discord/channels/50", null, cookie);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        var body = await BodyAsync(response);
        var contents = body.GetProperty("contents").EnumerateArray().Select(c => c.GetString()).ToList();
        Assert.Equal(["general", "voice lounge"], contents);

        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        Assert.Empty(await ChannelChangesAsync(context));
    }

    [Fact]
    public async Task AMissingBotPermission_IsA409ThatNamesIt_NeverA500()
    {
        var (host, channels, _) = await StartAsync(_db);
        await using var _ = host;
        var cookie = await host.SignedInAsync(ModbotPermissions.ManageDiscordChannels, Ct);

        channels.Answer = DiscordCall<DiscordChannelView>.Refused("The bot needs the Manage Channels permission.");

        var made = await SendAsync(host, HttpMethod.Post, "/api/discord/channels", new { name = "news", kind = "text" }, cookie);
        Assert.Equal(HttpStatusCode.Conflict, made.StatusCode);
        Assert.Contains("Manage Channels", (await BodyAsync(made)).GetProperty("error").GetString(), StringComparison.Ordinal);

        channels.Answer = DiscordCall<DiscordChannelView>.Refused("The bot needs the Manage Roles permission.");

        var set = await SendAsync(host, HttpMethod.Put, "/api/discord/channels/10/permissions", Array.Empty<object>(), cookie);
        Assert.Equal(HttpStatusCode.Conflict, set.StatusCode);
        Assert.Contains("Manage Roles", (await BodyAsync(set)).GetProperty("error").GetString(), StringComparison.Ordinal);

        var reader = await host.SignedInAsync(ModbotPermissions.ReadDiscordMessages, Ct);
        var reads = host.Services.GetRequiredService<IDiscordLiveReads>() as FakeLiveReads;
        reads!.MessagesAnswer = DiscordCall<IReadOnlyList<DiscordLiveMessage>>.Refused("The bot needs the Read Message History permission.");

        var messages = await host.GetAsync("/api/discord/channels/10/messages", reader, Ct);
        Assert.Equal(HttpStatusCode.Conflict, messages.StatusCode);
        Assert.Contains("Read Message History", (await BodyAsync(messages)).GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMessage_CarriesItsFooterColourAndButtons_AndEveryOtherPartDiscordGives()
    {
        var (host, _, reads) = await StartAsync(_db);
        await using var _ = host;
        var cookie = await host.SignedInAsync(ModbotPermissions.ReadDiscordMessages, Ct);

        var made = new DateTimeOffset(2026, 12, 31, 8, 0, 0, TimeSpan.Zero);
        var button = new DiscordLiveComponent(
            "button", "Join", "link", new DiscordLiveEmoji("🎉", null, false), "https://example.test/join", null, true,
            null, null, null, [], []);

        reads.Messages.Add(new DiscordLiveMessage(
            "500",
            "10",
            new DiscordLiveAuthor("bot", "7", "Modbot"),
            "",
            [
                new DiscordLiveEmbed(
                    "rich",
                    "Watch Party",
                    "Tonight",
                    "https://example.test/event",
                    "#e74c3c",
                    made,
                    new DiscordLiveEmbedFooter("Cancelled", "https://example.test/footer.png"),
                    new DiscordLiveEmbedAuthor("Modbot", "https://example.test/author", "https://example.test/author.png"),
                    new DiscordLiveEmbedMedia("https://example.test/image.png", 640, 360),
                    new DiscordLiveEmbedMedia("https://example.test/thumb.png", 80, 80),
                    null,
                    new DiscordLiveEmbedProvider("Example", "https://example.test"),
                    [new DiscordLiveEmbedField("When", "Tonight", true)]),
            ],
            [new DiscordLiveAttachment("poster.png", "https://example.test/poster.png", 2048, "image/png", 640, 360)],
            made,
            made.AddMinutes(5),
            "https://discord.com/channels/1/10/500",
            "reply",
            ["suppressNotification"],
            true,
            new DiscordLiveReplyTo("reply", "400", "10"),
            new DiscordLiveMentions(["21"], ["31"], ["41"], true),
            [new DiscordLiveReaction(new DiscordLiveEmoji("party", "51", true), 3)],
            [new DiscordLiveSticker("61", "Wave", "png")],
            new DiscordLiveThread("71", "Talk"),
            [new DiscordLiveComponent("row", null, null, null, null, null, null, null, null, null, [], [button])]));

        var one = await BodyAsync(await host.GetAsync("/api/discord/channels/10/messages/500", cookie, Ct));
        var listed = (await BodyAsync(await host.GetAsync("/api/discord/channels/10/messages", cookie, Ct)))[0];

        foreach (var message in new[] { one, listed })
        {
            var embed = message.GetProperty("embeds")[0];
            Assert.Equal("rich", embed.GetProperty("kind").GetString());
            Assert.Equal("#e74c3c", embed.GetProperty("colour").GetString());
            Assert.Equal("Cancelled", embed.GetProperty("footer").GetProperty("text").GetString());
            Assert.Equal("https://example.test/footer.png", embed.GetProperty("footer").GetProperty("iconUrl").GetString());
            Assert.Equal("Modbot", embed.GetProperty("author").GetProperty("name").GetString());
            Assert.Equal(640, embed.GetProperty("image").GetProperty("width").GetInt32());
            Assert.Equal("https://example.test/thumb.png", embed.GetProperty("thumbnail").GetProperty("url").GetString());
            Assert.Equal(JsonValueKind.Null, embed.GetProperty("video").ValueKind);
            Assert.Equal("Example", embed.GetProperty("provider").GetProperty("name").GetString());
            Assert.True(embed.GetProperty("fields")[0].GetProperty("inline").GetBoolean());
            Assert.Equal(made, embed.GetProperty("timestamp").GetDateTimeOffset());

            var row = message.GetProperty("components")[0];
            Assert.Equal("row", row.GetProperty("kind").GetString());
            var join = row.GetProperty("components")[0];
            Assert.Equal("button", join.GetProperty("kind").GetString());
            Assert.Equal("Join", join.GetProperty("label").GetString());
            Assert.Equal("link", join.GetProperty("style").GetString());
            Assert.Equal("https://example.test/join", join.GetProperty("url").GetString());
            Assert.True(join.GetProperty("disabled").GetBoolean());

            var file = message.GetProperty("attachments")[0];
            Assert.Equal(2048, file.GetProperty("size").GetInt64());
            Assert.Equal("image/png", file.GetProperty("contentType").GetString());

            Assert.Equal("reply", message.GetProperty("kind").GetString());
            Assert.True(message.GetProperty("pinned").GetBoolean());
            Assert.Equal("400", message.GetProperty("replyTo").GetProperty("messageId").GetString());
            Assert.True(message.GetProperty("mentions").GetProperty("everyone").GetBoolean());
            Assert.Equal(3, message.GetProperty("reactions")[0].GetProperty("count").GetInt32());
            Assert.Equal("Wave", message.GetProperty("stickers")[0].GetProperty("name").GetString());
            Assert.Equal("Talk", message.GetProperty("thread").GetProperty("name").GetString());
        }
    }

    [Fact]
    public async Task AnEvent_CarriesItsCoverPictureAndInterestedCount()
    {
        var (host, _, reads) = await StartAsync(_db);
        await using var _ = host;
        var cookie = await host.SignedInAsync(ModbotPermissions.ViewCalendar, Ct);

        var start = host.Clock.UtcNow.AddDays(2);
        reads.Events.Add(LiveEvent("910", "Karaoke", start, start.AddHours(1)) with
        {
            Ours = false,
            MadeBy = DiscordEventMakers.Bot,
            Privacy = "private",
            CoverImageUrl = "https://cdn.example.test/cover.png",
            InterestedCount = 12,
            Repeat = new DiscordLiveRepeat(start, null, "weekly", 1, ["friday"], [], [], [], [], null),
        });

        var listed = await host.GetJsonAsync<List<DiscordEventResult>>("/api/discord/events", cookie, Ct);
        var one = Assert.Single(listed);
        Assert.Equal("https://cdn.example.test/cover.png", one.CoverImageUrl);
        Assert.Equal(12, one.InterestedCount);
        Assert.Equal("private", one.Privacy);
        Assert.Equal("external", one.Kind);
        Assert.Equal("weekly", one.Repeat!.Frequency);
        Assert.Contains("friday", one.Repeat.Weekdays);

        var single = await host.GetJsonAsync<DiscordEventResult>("/api/discord/events/910", cookie, Ct);
        Assert.Equal(12, single.InterestedCount);
        Assert.Equal("https://cdn.example.test/cover.png", single.CoverImageUrl);
    }

    [Fact]
    public async Task APermissionsPut_ReplacesTheList_AndIsAudited()
    {
        var (host, channels, _) = await StartAsync(_db);
        await using var _ = host;
        var cookie = await host.SignedInAsync(ModbotPermissions.ManageDiscordChannels, Ct);

        var body = new[]
        {
            new { target = "role", id = "111", allow = new[] { "view channel", "send messages" }, deny = Array.Empty<string>() },
        };

        var response = await SendAsync(host, HttpMethod.Put, "/api/discord/channels/10/permissions", body, cookie);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var only = Assert.Single(channels.LastSet);
        Assert.Equal("role", only.Target);
        Assert.Equal("111", only.Id);
        Assert.NotEqual(0, only.Allow);
        Assert.Equal(0, only.Deny);

        // An empty list clears every one.
        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsync(host, HttpMethod.Put, "/api/discord/channels/10/permissions", Array.Empty<object>(), cookie)).StatusCode);
        Assert.Empty(channels.LastSet);

        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        Assert.Equal(2, (await ChannelChangesAsync(context)).Count);
    }

    [Fact]
    public async Task APermissionsPutThatDiscordRefusesPartway_IsAudited_AndTheAnswerSaysItMayBePartlyApplied()
    {
        var (host, channels, _) = await StartAsync(_db);
        await using var _ = host;
        var cookie = await host.SignedInAsync(ModbotPermissions.ManageDiscordChannels, Ct);

        var body = new[]
        {
            new { target = "role", id = "111", allow = new[] { "view channel" }, deny = Array.Empty<string>() },
        };

        channels.Answer = DiscordCall<DiscordChannelView>.Refused("Discord refused: the bot needs Manage Roles.");
        var refused = await SendAsync(host, HttpMethod.Put, "/api/discord/channels/10/permissions", body, cookie);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("partly applied", (await BodyAsync(refused)).GetProperty("error").GetString(), StringComparison.Ordinal);

        channels.Answer = DiscordCall<DiscordChannelView>.Failed("Could not set the channel's permissions.");
        var failed = await SendAsync(host, HttpMethod.Put, "/api/discord/channels/10/permissions", body, cookie);
        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        Assert.Contains("partly applied", (await BodyAsync(failed)).GetProperty("error").GetString(), StringComparison.Ordinal);

        // A lookup that failed before any write (no such role) changes nothing, so nothing is audited.
        channels.Answer = DiscordCall<DiscordChannelView>.Missing("The role 111 is not in the server.");
        var missing = await SendAsync(host, HttpMethod.Put, "/api/discord/channels/10/permissions", body, cookie);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.DoesNotContain("partly applied", (await BodyAsync(missing)).GetProperty("error").GetString(), StringComparison.Ordinal);

        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        Assert.Equal(2, (await ChannelChangesAsync(context)).Count);
    }

    [Fact]
    public async Task ADeletedMessage_IsA204_AndAuditedWithItsFirst100Characters()
    {
        var (host, channels, _) = await StartAsync(_db);
        await using var _ = host;
        var cookie = await host.SignedInAsync(ModbotPermissions.ManageDiscordChannels, Ct);

        // 99 plain letters, then a pair that is one character on screen but two in the text, then more.
        var text = new string('a', 99) + "\U0001F389" + "tail\nsecond line";
        channels.MessageAnswer = DiscordCall<DiscordLiveMessage>.Ok(LiveMessage("20", "10", text));

        var response = await SendAsync(host, HttpMethod.Delete, "/api/discord/channels/10/messages/20", null, cookie);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(["delete message 10/20"], channels.Calls);

        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        var entry = Assert.Single(await ChannelChangesAsync(context));
        var was = ApiTestHost.DataOf(entry).GetProperty("changed").GetProperty("message deleted").GetProperty("old")[0].GetString();

        Assert.Equal("message 20 in channel 10: " + new string('a', 99) + "\U0001F389", was);
    }

    [Fact]
    public async Task ADeletedMessageWithNoText_IsAuditedWithItsFirstEmbedTitle()
    {
        var (host, channels, _) = await StartAsync(_db);
        await using var _ = host;
        var cookie = await host.SignedInAsync(ModbotPermissions.ManageDiscordChannels, Ct);

        channels.MessageAnswer = DiscordCall<DiscordLiveMessage>.Ok(LiveMessage("20", "10", "", "Watch Party"));

        Assert.Equal(
            HttpStatusCode.NoContent,
            (await SendAsync(host, HttpMethod.Delete, "/api/discord/channels/10/messages/20", null, cookie)).StatusCode);

        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        var entry = Assert.Single(await ChannelChangesAsync(context));
        var was = ApiTestHost.DataOf(entry).GetProperty("changed").GetProperty("message deleted").GetProperty("old")[0].GetString();

        Assert.Equal("message 20 in channel 10: Watch Party", was);
    }

    [Fact]
    public async Task ADeletedEvent_IsA204_AndAuditedWithItsNameAndId()
    {
        var (host, channels, _) = await StartAsync(_db);
        await using var _ = host;
        var cookie = await host.SignedInAsync(ModbotPermissions.ManageDiscordChannels, Ct);

        var response = await SendAsync(host, HttpMethod.Delete, "/api/discord/events/910", null, cookie);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(["delete event 910"], channels.Calls);

        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        var entry = Assert.Single(await ChannelChangesAsync(context));
        var was = ApiTestHost.DataOf(entry).GetProperty("changed").GetProperty("event deleted").GetProperty("old")[0].GetString();

        Assert.Equal("event Karaoke (910)", was);
    }

    [Fact]
    public async Task ADeleteOfAMessageOrEventThatIsNotThere_IsA404_AndNotAudited()
    {
        var (host, channels, _) = await StartAsync(_db);
        await using var _ = host;
        var cookie = await host.SignedInAsync(ModbotPermissions.ManageDiscordChannels, Ct);

        channels.MessageAnswer = DiscordCall<DiscordLiveMessage>.Missing("No such message.");
        channels.EventAnswer = DiscordCall<DiscordLiveEvent>.Missing("No such event.");

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await SendAsync(host, HttpMethod.Delete, "/api/discord/channels/10/messages/20", null, cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(host, HttpMethod.Delete, "/api/discord/events/30", null, cookie)).StatusCode);

        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        Assert.Empty(await ChannelChangesAsync(context));
    }

    [Fact]
    public async Task ADeleteTheBotLacksThePermissionFor_IsA409ThatNamesIt_AndNotAudited()
    {
        var (host, channels, _) = await StartAsync(_db);
        await using var _ = host;
        var cookie = await host.SignedInAsync(ModbotPermissions.ManageDiscordChannels, Ct);

        channels.MessageAnswer = DiscordCall<DiscordLiveMessage>.Refused("The bot needs the Manage Messages permission in that channel.");
        channels.EventAnswer = DiscordCall<DiscordLiveEvent>.Refused("The bot needs the Manage Events permission in the server.");

        var message = await SendAsync(host, HttpMethod.Delete, "/api/discord/channels/10/messages/20", null, cookie);
        Assert.Equal(HttpStatusCode.Conflict, message.StatusCode);
        Assert.Contains("Manage Messages", (await BodyAsync(message)).GetProperty("error").GetString(), StringComparison.Ordinal);

        var scheduled = await SendAsync(host, HttpMethod.Delete, "/api/discord/events/30", null, cookie);
        Assert.Equal(HttpStatusCode.Conflict, scheduled.StatusCode);
        Assert.Contains("Manage Events", (await BodyAsync(scheduled)).GetProperty("error").GetString(), StringComparison.Ordinal);

        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        Assert.Empty(await ChannelChangesAsync(context));
    }

    [Fact]
    public async Task ADeleteWhileTheBotIsOffline_IsA503_AndNotAudited()
    {
        var (host, channels, _) = await StartAsync(_db);
        await using var _ = host;
        var cookie = await host.SignedInAsync(ModbotPermissions.ManageDiscordChannels, Ct);

        channels.MessageAnswer = DiscordCall<DiscordLiveMessage>.Offline;
        channels.EventAnswer = DiscordCall<DiscordLiveEvent>.Offline;

        Assert.Equal(
            HttpStatusCode.ServiceUnavailable,
            (await SendAsync(host, HttpMethod.Delete, "/api/discord/channels/10/messages/20", null, cookie)).StatusCode);
        Assert.Equal(
            HttpStatusCode.ServiceUnavailable,
            (await SendAsync(host, HttpMethod.Delete, "/api/discord/events/30", null, cookie)).StatusCode);

        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        Assert.Empty(await ChannelChangesAsync(context));
    }

    [Fact]
    public async Task AMessageListWithABeforeOrAfterThatIsNotANumber_IsA400()
    {
        var (host, _, _) = await StartAsync(_db);
        await using var _ = host;
        var reader = await host.SignedInAsync(ModbotPermissions.ReadDiscordMessages, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, (await host.GetAsync("/api/discord/channels/10/messages?before=abc", reader, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.GetAsync("/api/discord/channels/10/messages?after=12x", reader, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.GetAsync("/api/discord/channels/10/messages?before=123456789012345678", reader, Ct)).StatusCode);
    }

    [Fact]
    public async Task AnEventModbotSentThatDiscordHasNot_IsMissing()
    {
        var (host, _, _) = await StartAsync(_db);
        await using var _ = host;
        var cookie = await host.SignedInAsync(ModbotPermissions.ViewCalendar, Ct);

        var eventId = await SeedCalendarEventAsync(host, discordEventId: "900");

        var check = await host.GetJsonAsync<DiscordEventCheckResponse>($"/api/calendar/events/{eventId}/discord-check", cookie, Ct);

        Assert.Equal("missing", check.State);
        Assert.Null(check.Event);
    }

    [Fact]
    public async Task AnEventNotSentToDiscord_IsNotSent()
    {
        var (host, _, _) = await StartAsync(_db);
        await using var _ = host;
        var cookie = await host.SignedInAsync(ModbotPermissions.ViewCalendar, Ct);

        var eventId = await SeedCalendarEventAsync(host, discordEventId: null);

        var check = await host.GetJsonAsync<DiscordEventCheckResponse>($"/api/calendar/events/{eventId}/discord-check", cookie, Ct);

        Assert.Equal("not sent", check.State);
    }

    [Fact]
    public async Task AnEventWithAChangedStart_ListsStartAmongWhatDiffers()
    {
        var (host, _, reads) = await StartAsync(_db);
        await using var _ = host;
        var cookie = await host.SignedInAsync(ModbotPermissions.ViewCalendar, Ct);

        var eventId = await SeedCalendarEventAsync(host, discordEventId: "900");
        var start = host.Clock.UtcNow.AddDays(2);

        reads.Events.Add(LiveEvent("900", "Watch Party", start.AddHours(1), start.AddHours(2)));

        var check = await host.GetJsonAsync<DiscordEventCheckResponse>($"/api/calendar/events/{eventId}/discord-check", cookie, Ct);

        Assert.Equal("found", check.State);
        Assert.NotNull(check.Event);
        Assert.False(check.Event!.Matches);
        Assert.Contains("start", check.Event.Differs);
        Assert.DoesNotContain("name", check.Event.Differs);
        Assert.Equal(eventId, check.Event.CalendarEventId);

        // The list carries the same answer.
        var listed = await host.GetJsonAsync<List<DiscordEventResult>>("/api/discord/events", cookie, Ct);
        var one = Assert.Single(listed);
        Assert.Equal(eventId, one.CalendarEventId);
        Assert.Contains("start", one.Differs);
    }

    [Fact]
    public async Task AnEventThatMatches_SaysSo_AndAnotherBotsEventIsNotCompared()
    {
        var (host, _, reads) = await StartAsync(_db);
        await using var _ = host;
        var cookie = await host.SignedInAsync(ModbotPermissions.ViewCalendar, Ct);

        var eventId = await SeedCalendarEventAsync(host, discordEventId: "900");
        var start = host.Clock.UtcNow.AddDays(2);

        reads.Events.Add(LiveEvent("900", "Watch Party", start, start.AddHours(2)));
        reads.Events.Add(LiveEvent("901", "Karaoke", start, start.AddHours(1)) with
        {
            Ours = false,
            MadeBy = DiscordEventMakers.Bot,
            BotName = "ChronicleBot",
        });

        var listed = await host.GetJsonAsync<List<DiscordEventResult>>("/api/discord/events", cookie, Ct);

        var ours = Assert.Single(listed, e => e.Id == "900");
        Assert.True(ours.Matches);
        Assert.Empty(ours.Differs);
        Assert.Equal(eventId, ours.CalendarEventId);

        var theirs = Assert.Single(listed, e => e.Id == "901");
        Assert.Null(theirs.Matches);
        Assert.Null(theirs.CalendarEventId);
    }

    private static async Task<List<ModbotEvent>> ChannelChangesAsync(ModbotContext context)
    {
        var facts = await context.Events.AsNoTracking()
            .Where(e => e.Type == FactType.SettingsChanged)
            .ToListAsync(Ct);

        return facts.Where(f => ApiTestHost.DataOf(f).TryGetProperty("setting", out var name) && name.GetString() == "discordChannels").ToList();
    }

    private static DiscordLiveEvent LiveEvent(string id, string name, DateTimeOffset start, DateTimeOffset end)
        => new(
            id,
            name,
            null,
            start,
            end,
            "scheduled",
            "location",
            null,
            "Hall",
            DiscordEventMakers.Modbot,
            "Modbot",
            true,
            $"https://discord.com/events/1/{id}",
            "external",
            "public",
            null,
            null,
            null);

    /// <summary>A scheduled calendar event called "Watch Party" two days on, sent to Discord as <paramref name="discordEventId"/>.</summary>
    private static async Task<Guid> SeedCalendarEventAsync(ReadSurfaceTestHost host, string? discordEventId)
    {
        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ModbotContext>();
        var now = host.Clock.UtcNow;
        var eventId = Guid.CreateVersion7();

        context.CalendarEvents.Add(new CalendarEvent
        {
            Id = eventId,
            Title = "Watch Party",
            StartsAt = now.AddDays(2),
            EndsAt = now.AddDays(2).AddHours(2),
            TimeZone = "UTC",
            State = CalendarEventStates.Scheduled,
            PublishToDiscord = true,
            CreatedAt = now,
            UpdatedAt = now,
        });

        if (discordEventId is not null)
        {
            context.CalendarEventPlaces.Add(new CalendarEventPlace
            {
                EventId = eventId,
                Place = CalendarPlaces.DiscordEvent,
                State = CalendarPlaceStates.Published,
                ExternalId = discordEventId,
                UpdatedAt = now,
            });
        }

        await context.SaveChangesAsync(Ct);
        return eventId;
    }
}
