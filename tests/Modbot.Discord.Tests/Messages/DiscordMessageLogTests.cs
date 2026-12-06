using Microsoft.Extensions.DependencyInjection;
using Modbot.Core.Data.Entities;
using Modbot.Discord.Bot;
using Modbot.Discord.Gateway;
using Modbot.Discord.Messages;
using Modbot.Discord.Tests.Fakes;
using Modbot.TestSupport;
using static Modbot.Discord.Tests.Messages.MessageTestData;

namespace Modbot.Discord.Tests.Messages;

/// <summary>
/// The message log: an edit that changed the text, and a delete, are posted to the staff channel
/// chosen in settings, and nothing is posted from a channel no staff role can see into.
/// </summary>
[Collection(nameof(PostgresCollection))]
public class DiscordMessageLogTests
{
    private const string LogChannel = "777";
    private const string Open = "500";
    private const string Hidden = "501";
    private const string StaffRole = "801";
    private const long ViewChannels = 1L << 10;

    private readonly PostgresFixture _db;

    public DiscordMessageLogTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A ready bot with the log channel set (or not), one channel staff can see and one they cannot.</summary>
    private static async Task<FakeGateway> ReadyAsync(TestServices services, string? logChannel = LogChannel)
    {
        var gateways = new FakeGatewayFactory();
        var gateway = gateways.Next();
        var bot = new DiscordBotService(
            services.Provider.GetRequiredService<IServiceScopeFactory>(),
            gateways,
            services.Clock,
            services.Status,
            new DiscordBotOptions(),
            (_, _) => Task.CompletedTask);

        await services.ConfigureAsync(s =>
        {
            s.DiscordBotTokenEncrypted = services.Protector.Protect("token");
            s.DiscordGuildId = Guild;
            s.DiscordMessageLogChannelId = logChannel;
        }, Ct);

        await using (var db = services.Database.NewContext())
        {
            // @everyone sees channels server-wide; the hidden channel denies it, and the staff role is not let back in.
            db.DiscordRoles.AddRange(
                new DiscordRole { RoleId = Guild, GuildId = Guild, Name = "@everyone", Everyone = true, Permissions = ViewChannels, FirstSeenAt = Start, UpdatedAt = Start },
                new DiscordRole { RoleId = StaffRole, GuildId = Guild, Name = "Mod", Permissions = 0, FirstSeenAt = Start, UpdatedAt = Start });

            db.DiscordStaffRoles.Add(new DiscordStaffRole
            {
                DiscordRoleId = StaffRole,
                RoleId = BuiltInRoles.ModeratorId,
                Direction = StaffRoleDirections.Discord,
            });

            await db.SaveChangesAsync(Ct);

            await AddChannelAsync(db, Open, "general", ct: Ct);
            await AddChannelAsync(db, Hidden, "owners", ct: Ct);
            await AddChannelAsync(db, LogChannel, "message-log", ct: Ct);

            foreach (var channel in db.DiscordChannels)
            {
                channel.ViewOverwrites = channel.ChannelId == Hidden
                    ? new ChannelViewOverwrites([], [Guild, StaffRole]).ToJson()
                    : new ChannelViewOverwrites([], []).ToJson();
            }

            await db.SaveChangesAsync(Ct);
        }

        await bot.TickAsync(Ct);
        await gateway.RaiseReadyAsync();
        await bot.Reading;

        return gateway;
    }

    private static string CardText(FakeGateway gateway)
    {
        var card = Assert.Single(Assert.Single(gateway.Posts).Embeds);
        return card.Title + " | " + card.Description + " | " + string.Join(" | ", card.Fields.Select(f => f.Name + ": " + f.Value));
    }

    [Fact]
    public async Task AnEditThatChangedTheText_IsPostedWithTheOldAndNewText()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var gateway = await ReadyAsync(services);

        await gateway.RaiseMessageAsync(Message(10, Open, text: "meet at 9"));
        await gateway.RaiseMessageEditedAsync(Message(10, Open, text: "meet at 10", editedAt: Start.AddHours(1)));

        Assert.Equal(LogChannel, Assert.Single(gateway.Posts).ChannelId);
        var text = CardText(gateway);
        Assert.Contains("Message edited", text);
        Assert.Contains("Before: meet at 9", text);
        Assert.Contains("After: meet at 10", text);
        Assert.Contains("<@900>", text);
        Assert.Contains($"<#{Open}>", text);
    }

    [Fact]
    public async Task AnEditThatChangedNothingInTheText_IsNotPosted()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var gateway = await ReadyAsync(services);

        await gateway.RaiseMessageAsync(Message(10, Open, text: "same"));
        await gateway.RaiseMessageEditedAsync(Message(10, Open, text: "same", editedAt: Start.AddHours(1)) with { Pinned = true });

        Assert.Empty(gateway.Posts);
    }

    [Fact]
    public async Task WithNoLogChannel_NothingIsPosted_ForAnEditOrADelete()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var gateway = await ReadyAsync(services, logChannel: null);

        await gateway.RaiseMessageAsync(Message(10, Open, text: "meet at 9"));
        await gateway.RaiseMessageEditedAsync(Message(10, Open, text: "meet at 10", editedAt: Start.AddHours(1)));
        await gateway.RaiseMessagesDeletedAsync(Guild, Open, "10");

        Assert.Empty(gateway.Posts);
    }

    [Fact]
    public async Task InAChannelNoStaffRoleCanSee_NothingIsPosted_ForAnEditOrADelete()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var gateway = await ReadyAsync(services);

        await gateway.RaiseMessageAsync(Message(10, Hidden, text: "secret plan"));
        await gateway.RaiseMessageEditedAsync(Message(10, Hidden, text: "secret plan 2", editedAt: Start.AddHours(1)));
        await gateway.RaiseMessagesDeletedAsync(Guild, Hidden, "10");

        Assert.Empty(gateway.Posts);
    }

    [Fact]
    public async Task AMessageInTheLogChannelItself_IsNotPosted()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var gateway = await ReadyAsync(services);

        await gateway.RaiseMessageAsync(Message(10, LogChannel, text: "a card"));
        await gateway.RaiseMessagesDeletedAsync(Guild, LogChannel, "10");

        Assert.Empty(gateway.Posts);
    }

    private static DiscordMessageDeleteEntry Entry(TestServices services, string id, string remover, int count)
        => new(id, remover, count, services.Clock.UtcNow);

    /// <summary>Every card of the one post, joined.</summary>
    private static string AllCardText(FakeGateway gateway)
        => string.Join(" || ", Assert.Single(gateway.Posts).Embeds
            .Select(c => c.Title + " | " + string.Join(" | ", c.Fields.Select(f => f.Name + ": " + f.Value))));

    [Fact]
    public async Task ADelete_PostsTheStoredText_AndNamesWhoRemovedItOnlyWhenDiscordSays()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var gateway = await ReadyAsync(services);

        await gateway.RaiseMessageAsync(Message(10, Open, text: "first"));
        await gateway.RaiseMessageAsync(Message(11, Open, text: "second"));

        gateway.MessageDeleteEntries.Add(Entry(services, "1001", "321", 1));
        await gateway.RaiseMessagesDeletedAsync(Guild, Open, "10");

        var named = CardText(gateway);
        Assert.Contains("Message deleted", named);
        Assert.Contains("Message: first", named);
        Assert.Contains("Removed by: <@321>", named);
        Assert.Equal((Open, "900"), (gateway.MessageRemoverAsked[0].ChannelId, gateway.MessageRemoverAsked[0].AuthorId));

        gateway.Posts.Clear();
        gateway.MessageDeleteEntries.Clear();
        await gateway.RaiseMessagesDeletedAsync(Guild, Open, "11");

        var unnamed = CardText(gateway);
        Assert.Contains("Message: second", unnamed);
        Assert.DoesNotContain("Removed by", unnamed);
    }

    [Fact]
    public async Task AModeratorDelete_ThenTheAuthorsOwnDeleteInTheSameWindow_NamesOnlyTheFirst()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var gateway = await ReadyAsync(services);

        await gateway.RaiseMessageAsync(Message(10, Open, text: "first"));
        await gateway.RaiseMessageAsync(Message(11, Open, text: "second"));

        // The one entry stays in the audit log; the author's own delete adds none.
        gateway.MessageDeleteEntries.Add(Entry(services, "1001", "321", 1));

        await gateway.RaiseMessagesDeletedAsync(Guild, Open, "10");
        Assert.Contains("Removed by: <@321>", CardText(gateway));

        gateway.Posts.Clear();
        await gateway.RaiseMessagesDeletedAsync(Guild, Open, "11");

        var second = CardText(gateway);
        Assert.Contains("Message: second", second);
        Assert.DoesNotContain("Removed by", second);
    }

    [Fact]
    public async Task TwoModeratorDeletesJoinedInOneEntry_NameBothCards()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var gateway = await ReadyAsync(services);

        await gateway.RaiseMessageAsync(Message(10, Open, text: "first"));
        await gateway.RaiseMessageAsync(Message(11, Open, text: "second"));

        // Discord raises the count of the entry it already wrote, so the second delete is seen as count 2.
        gateway.MessageDeleteEntries.Add(Entry(services, "1001", "321", 1));
        await gateway.RaiseMessagesDeletedAsync(Guild, Open, "10");
        Assert.Contains("Removed by: <@321>", CardText(gateway));

        gateway.Posts.Clear();
        gateway.MessageDeleteEntries[0] = Entry(services, "1001", "321", 2);
        await gateway.RaiseMessagesDeletedAsync(Guild, Open, "11");
        Assert.Contains("Removed by: <@321>", CardText(gateway));
    }

    [Fact]
    public async Task ABulkDelete_NamesEveryCardWhenOneEntryCoversThemAll()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var gateway = await ReadyAsync(services);

        await gateway.RaiseMessageAsync(Message(10, Open, text: "one"));
        await gateway.RaiseMessageAsync(Message(11, Open, text: "two"));
        await gateway.RaiseMessageAsync(Message(12, Open, text: "three"));

        gateway.MessageDeleteEntries.Add(Entry(services, "1001", "321", 3));
        await gateway.RaiseMessagesDeletedAsync(Guild, Open, "10", "11", "12");

        Assert.Equal(3, AllCardText(gateway).Split("Removed by: <@321>").Length - 1);
    }

    [Fact]
    public async Task ABulkDelete_NamesNobodyWhenTheEntryCoversFewerMessagesThanWereDeleted()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var gateway = await ReadyAsync(services);

        await gateway.RaiseMessageAsync(Message(10, Open, text: "one"));
        await gateway.RaiseMessageAsync(Message(11, Open, text: "two"));
        await gateway.RaiseMessageAsync(Message(12, Open, text: "three"));

        // Two of the three were a moderator's; which two, Discord does not say.
        gateway.MessageDeleteEntries.Add(Entry(services, "1001", "321", 2));
        await gateway.RaiseMessagesDeletedAsync(Guild, Open, "10", "11", "12");

        Assert.DoesNotContain("Removed by", AllCardText(gateway));
    }

    [Fact]
    public async Task TwoEntriesWithRoomForTheSameAuthor_NameNobody()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var gateway = await ReadyAsync(services);

        await gateway.RaiseMessageAsync(Message(10, Open, text: "first"));

        gateway.MessageDeleteEntries.Add(Entry(services, "1001", "321", 1));
        gateway.MessageDeleteEntries.Add(Entry(services, "1002", "322", 1));
        await gateway.RaiseMessagesDeletedAsync(Guild, Open, "10");

        Assert.DoesNotContain("Removed by", CardText(gateway));
    }

    [Fact]
    public async Task ADeleteSeenTwice_IsPostedOnce()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var gateway = await ReadyAsync(services);

        await gateway.RaiseMessageAsync(Message(10, Open, text: "first"));
        await gateway.RaiseMessagesDeletedAsync(Guild, Open, "10");
        await gateway.RaiseMessagesDeletedAsync(Guild, Open, "10");

        Assert.Single(gateway.Posts);
    }

    [Fact]
    public async Task ABigDelete_PostsNineCards_AndSaysHowManyWereLeftOut()
    {
        await using var services = await TestServices.CreateAsync(_db, Ct);
        var gateway = await ReadyAsync(services);

        foreach (var id in Enumerable.Range(10, 12))
            await gateway.RaiseMessageAsync(Message(id, Open, text: $"message {id}"));

        await gateway.RaiseMessagesDeletedAsync(
            Guild, Open, [.. Enumerable.Range(10, 12).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture))]);

        var embeds = Assert.Single(gateway.Posts).Embeds;
        Assert.Equal(10, embeds.Count);
        Assert.Equal("More messages deleted", embeds[^1].Title);
        Assert.Equal("3 more, not shown.", embeds[^1].Description);
    }
}
