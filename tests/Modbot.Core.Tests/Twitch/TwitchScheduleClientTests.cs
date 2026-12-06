using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Core.Twitch;
using Modbot.TestSupport;

namespace Modbot.Core.Tests.Twitch;

/// <summary>
/// The Twitch schedule calls (calendar on the Twitch schedule, step 3), against <see cref="FakeTwitch"/>:
/// what is sent, which token it carries, how Twitch's refusals are sorted, and that a rate limit is never
/// sent again. What the real Twitch answers is not confirmed here (plan §3).
/// </summary>
public class TwitchScheduleClientTests
{
    private static readonly DateTimeOffset Evening = new(2026, 12, 12, 19, 0, 0, TimeSpan.Zero);

    private static (TwitchClient Client, FakeTwitch Twitch) Start()
    {
        var twitch = new FakeTwitch();
        var services = new ServiceCollection();
        services.AddHttpClient(TwitchClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => twitch);
        var client = new TwitchClient(services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>());

        return (client, twitch);
    }

    /// <summary>Signs the owner in against the fake and gives the access token.</summary>
    private static async Task<string> OwnerTokenAsync(TwitchClient client)
    {
        var signedIn = await client.ExchangeCodeAsync(
            FakeTwitch.ClientId, FakeTwitch.ClientSecret, FakeTwitch.OwnerCode, "https://modbot.test/api/twitch/callback", CancellationToken.None);

        return signedIn.Value!.Access;
    }

    private static TwitchSegmentToSend Single(DateTimeOffset starts, string title = "Movie night", int minutes = 90, string? category = null) =>
        new(starts, "Europe/London", minutes, IsRecurring: false, category, title);

    private static List<FakeTwitch.Recorded> ApiCalls(FakeTwitch twitch) =>
        [.. twitch.Requests.Where(call => call.Uri.Host == "api.twitch.tv")];

    private static Task<TwitchResult<TwitchScheduleEntry>> CreateAsync(TwitchClient client, string token, TwitchSegmentToSend segment) =>
        client.CreateSegmentAsync(token, FakeTwitch.ClientId, FakeTwitch.ChannelId, segment, CancellationToken.None);

    [Fact]
    public async Task ACreateSendsTheWholeEntryWithTheOwnersToken()
    {
        var (client, twitch) = Start();
        var token = await OwnerTokenAsync(client);

        var made = await CreateAsync(client, token, Single(Evening, "Movie night", 90, "509660"));

        Assert.Null(made.Failure);
        Assert.Equal("segment-1", made.Value!.Id);
        Assert.Equal(Evening, made.Value.StartsAt);
        Assert.Equal(Evening.AddMinutes(90), made.Value.EndsAt);
        Assert.Equal("Movie night", made.Value.Title);
        Assert.Equal("509660", made.Value.CategoryId);
        Assert.Equal("VRChat", made.Value.CategoryName);
        Assert.False(made.Value.IsRecurring);

        var call = Assert.Single(ApiCalls(twitch));
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("/helix/schedule/segment", call.Uri.AbsolutePath);
        Assert.Contains("broadcaster_id=" + FakeTwitch.ChannelId, call.Uri.Query);
        Assert.Equal("Bearer " + token, call.Authorization);
        Assert.Equal(FakeTwitch.ClientId, call.ClientId);

        using var body = JsonDocument.Parse(call.Body!);
        Assert.Equal("2026-12-12T19:00:00Z", body.RootElement.GetProperty("start_time").GetString());
        Assert.Equal("Europe/London", body.RootElement.GetProperty("timezone").GetString());
        Assert.Equal("90", body.RootElement.GetProperty("duration").GetString());
        Assert.False(body.RootElement.GetProperty("is_recurring").GetBoolean());
        Assert.Equal("Movie night", body.RootElement.GetProperty("title").GetString());
        Assert.Equal("509660", body.RootElement.GetProperty("category_id").GetString());
    }

    [Fact]
    public async Task ACreateWithNoCategorySendsNone()
    {
        var (client, twitch) = Start();
        var token = await OwnerTokenAsync(client);

        var made = await CreateAsync(client, token, Single(Evening));

        Assert.Null(made.Value!.CategoryId);
        using var body = JsonDocument.Parse(ApiCalls(twitch).Single().Body!);
        Assert.False(body.RootElement.TryGetProperty("category_id", out _));
    }

    [Fact]
    public async Task AWeeklyEntryIsSentRecurringAndNeedsNoAffiliate()
    {
        var (client, twitch) = Start();
        twitch.OwnerKind = string.Empty;
        var token = await OwnerTokenAsync(client);

        var weekly = await CreateAsync(client, token, Single(Evening) with { IsRecurring = true });

        Assert.Null(weekly.Failure);
        Assert.True(weekly.Value!.IsRecurring);
        using var body = JsonDocument.Parse(ApiCalls(twitch).Single().Body!);
        Assert.True(body.RootElement.GetProperty("is_recurring").GetBoolean());
    }

    [Fact]
    public async Task ASingleEntryFromAChannelThatIsNotAnAffiliateIsSortedAndSaysSo()
    {
        var (client, twitch) = Start();
        twitch.OwnerKind = string.Empty;
        var token = await OwnerTokenAsync(client);

        var refused = await CreateAsync(client, token, Single(Evening));

        Assert.Equal(TwitchProblem.AffiliatesOnly, refused.Failure!.Problem);
        Assert.Equal(403, refused.Failure.Status);
        Assert.Equal("Twitch only takes single entries from Affiliates and Partners.", TwitchErrors.Sentence(refused.Failure));
        Assert.Empty(twitch.Segments);
    }

    [Fact]
    public async Task AnOverlapIsSortedAndSaysSo()
    {
        var (client, twitch) = Start();
        var token = await OwnerTokenAsync(client);
        await CreateAsync(client, token, Single(Evening));

        var refused = await CreateAsync(client, token, Single(Evening.AddMinutes(30), "Late show"));

        Assert.Equal(TwitchProblem.Overlap, refused.Failure!.Problem);
        Assert.Equal("This overlaps another entry on your schedule.", TwitchErrors.Sentence(refused.Failure));
        Assert.Single(twitch.Segments);
    }

    [Fact]
    public async Task ATitleAutoModRefusesIsSortedAndSaysSo()
    {
        var (client, twitch) = Start();
        twitch.RefusedTitleText = "badword";
        var token = await OwnerTokenAsync(client);

        var refused = await CreateAsync(client, token, Single(Evening, "A Badword night"));

        Assert.Equal(TwitchProblem.TitleRefused, refused.Failure!.Problem);
        Assert.Equal("Twitch refused the title.", TwitchErrors.Sentence(refused.Failure));
    }

    [Fact]
    public async Task AFullScheduleIsSortedAndSaysSo()
    {
        var (client, twitch) = Start();
        twitch.MostSegments = 1;
        var token = await OwnerTokenAsync(client);
        await CreateAsync(client, token, Single(Evening));

        var refused = await CreateAsync(client, token, Single(Evening.AddDays(1)));

        Assert.Equal(TwitchProblem.ScheduleFull, refused.Failure!.Problem);
        Assert.Equal("Your schedule is full (365 entries).", TwitchErrors.Sentence(refused.Failure));
    }

    [Fact]
    public async Task AWriteWithNoTokenIsNeverSent()
    {
        var (client, twitch) = Start();

        await Assert.ThrowsAsync<ArgumentException>(() => CreateAsync(client, " ", Single(Evening)));
        await Assert.ThrowsAsync<ArgumentException>(() => client.ChangeSegmentAsync(
            string.Empty, FakeTwitch.ClientId, FakeTwitch.ChannelId, "segment-1", new TwitchSegmentChange(Title: "x"), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => client.DeleteSegmentAsync(
            string.Empty, FakeTwitch.ClientId, FakeTwitch.ChannelId, "segment-1", CancellationToken.None));

        Assert.Empty(ApiCalls(twitch));
    }

    [Fact]
    public async Task AWriteWithAnAppTokenIsRefusedByTwitch()
    {
        var (client, twitch) = Start();
        var app = await client.TokenAsync(FakeTwitch.ClientId, FakeTwitch.ClientSecret, CancellationToken.None);

        // The client cannot tell the two tokens apart; Twitch refuses and the caller never passes an app token.
        var refused = await CreateAsync(client, app.Value!.Value, Single(Evening));

        Assert.Equal(TwitchProblem.SignInAgain, refused.Failure!.Problem);
        Assert.Empty(twitch.Segments);
    }

    [Fact]
    public async Task ATokenTwitchNoLongerAcceptsMeansSignInAgain()
    {
        var (client, twitch) = Start();
        var token = await OwnerTokenAsync(client);
        twitch.RefuseTokenOnce = true;

        var refused = await CreateAsync(client, token, Single(Evening));

        Assert.Equal(TwitchProblem.SignInAgain, refused.Failure!.Problem);
        Assert.Equal("Sign in to Twitch again.", TwitchErrors.Sentence(refused.Failure));
    }

    [Fact]
    public async Task AChangeSendsOnlyWhatChangedAndAnEmptyCategoryRemovesIt()
    {
        var (client, twitch) = Start();
        var token = await OwnerTokenAsync(client);
        await CreateAsync(client, token, Single(Evening, "Movie night", 90, "509660"));

        var changed = await client.ChangeSegmentAsync(
            token, FakeTwitch.ClientId, FakeTwitch.ChannelId, "segment-1", new TwitchSegmentChange(Minutes: 120, CategoryId: string.Empty), CancellationToken.None);

        Assert.Null(changed.Failure);
        Assert.Equal(Evening.AddMinutes(120), changed.Value!.EndsAt);
        Assert.Null(changed.Value.CategoryId);
        Assert.Equal("Movie night", changed.Value.Title);

        var call = ApiCalls(twitch).Last();
        Assert.Equal(HttpMethod.Patch, call.Method);
        Assert.Contains("id=segment-1", call.Uri.Query);
        Assert.Equal("Bearer " + token, call.Authorization);

        using var body = JsonDocument.Parse(call.Body!);
        Assert.Equal("120", body.RootElement.GetProperty("duration").GetString());
        Assert.Equal(string.Empty, body.RootElement.GetProperty("category_id").GetString());
        Assert.False(body.RootElement.TryGetProperty("title", out _));
        Assert.False(body.RootElement.TryGetProperty("start_time", out _));
    }

    [Fact]
    public async Task ACancelMarksTheEntryCancelledAndLiftingItClearsThat()
    {
        var (client, twitch) = Start();
        var token = await OwnerTokenAsync(client);
        await CreateAsync(client, token, Single(Evening));

        var cancelled = await client.ChangeSegmentAsync(
            token, FakeTwitch.ClientId, FakeTwitch.ChannelId, "segment-1", new TwitchSegmentChange(IsCanceled: true), CancellationToken.None);

        Assert.NotNull(cancelled.Value!.CanceledUntil);
        using (var body = JsonDocument.Parse(ApiCalls(twitch).Last().Body!))
        {
            Assert.True(body.RootElement.GetProperty("is_canceled").GetBoolean());
            Assert.Single(body.RootElement.EnumerateObject());
        }

        var lifted = await client.ChangeSegmentAsync(
            token, FakeTwitch.ClientId, FakeTwitch.ChannelId, "segment-1", new TwitchSegmentChange(IsCanceled: false), CancellationToken.None);

        Assert.Null(lifted.Value!.CanceledUntil);
    }

    [Fact]
    public async Task ANewStartOnAWeeklyEntryIsSortedAsOneDateOfAWeeklyEntry()
    {
        var (client, twitch) = Start();
        var token = await OwnerTokenAsync(client);
        await CreateAsync(client, token, Single(Evening) with { IsRecurring = true });

        var refused = await client.ChangeSegmentAsync(
            token, FakeTwitch.ClientId, FakeTwitch.ChannelId, "segment-1", new TwitchSegmentChange(StartsAt: Evening.AddHours(1)), CancellationToken.None);

        Assert.Equal(TwitchProblem.WeeklyDate, refused.Failure!.Problem);
        Assert.Equal("Twitch can't change one date of a weekly entry.", TwitchErrors.Sentence(refused.Failure));
        Assert.Equal(Evening, twitch.Segments.Single().StartsAt);
    }

    [Fact]
    public async Task ChangingOrDeletingAnEntryTwitchHasNotGotIsNotFound()
    {
        var (client, _) = Start();
        var token = await OwnerTokenAsync(client);

        var changed = await client.ChangeSegmentAsync(
            token, FakeTwitch.ClientId, FakeTwitch.ChannelId, "segment-9", new TwitchSegmentChange(Title: "x"), CancellationToken.None);
        var deleted = await client.DeleteSegmentAsync(token, FakeTwitch.ClientId, FakeTwitch.ChannelId, "segment-9", CancellationToken.None);

        Assert.Equal(TwitchProblem.NotFound, changed.Failure!.Problem);
        Assert.Equal(TwitchProblem.NotFound, deleted.Failure!.Problem);
        Assert.Equal(404, deleted.Failure.Status);
    }

    [Fact]
    public async Task ADeleteRemovesTheEntryWithTheOwnersToken()
    {
        var (client, twitch) = Start();
        var token = await OwnerTokenAsync(client);
        await CreateAsync(client, token, Single(Evening));

        var deleted = await client.DeleteSegmentAsync(token, FakeTwitch.ClientId, FakeTwitch.ChannelId, "segment-1", CancellationToken.None);

        Assert.Null(deleted.Failure);
        Assert.True(deleted.Value);
        Assert.Empty(twitch.Segments);

        var call = ApiCalls(twitch).Last();
        Assert.Equal(HttpMethod.Delete, call.Method);
        Assert.Equal("/helix/schedule/segment", call.Uri.AbsolutePath);
        Assert.Contains("id=segment-1", call.Uri.Query);
        Assert.Equal("Bearer " + token, call.Authorization);
    }

    [Fact]
    public async Task ARateLimitIsSortedWithTwitchsTimeAndIsNeverSentAgain()
    {
        var (client, twitch) = Start();
        var token = await OwnerTokenAsync(client);
        var resetAt = new DateTimeOffset(2026, 12, 12, 14, 5, 0, TimeSpan.Zero);
        twitch.ApiStatus = HttpStatusCode.TooManyRequests;
        twitch.ResetAt = resetAt.ToUnixTimeSeconds();

        var limited = await CreateAsync(client, token, Single(Evening));

        Assert.Equal(TwitchProblem.Limited, limited.Failure!.Problem);
        Assert.True(limited.Failure.IsALimit);
        Assert.Equal(resetAt, limited.Failure.ResetAt);

        // One call, one 429: nothing in the client tries again.
        Assert.Single(ApiCalls(twitch));
        Assert.Equal(1, twitch.LimitedRequests);

        var now = resetAt.AddMinutes(-10);
        Assert.Equal("Twitch is limiting Modbot; trying again at 14:05 UTC.", TwitchErrors.Sentence(limited.Failure, now));
        Assert.Equal(resetAt, TwitchErrors.StopUntil(limited.Failure, now));
    }

    [Fact]
    public async Task EveryKindOfCallThatIsLimitedStopsAfterOneRequest()
    {
        var (client, twitch) = Start();
        var token = await OwnerTokenAsync(client);
        twitch.ApiStatus = HttpStatusCode.TooManyRequests;
        twitch.ResetAt = 1_800_000_000;

        var change = await client.ChangeSegmentAsync(token, FakeTwitch.ClientId, FakeTwitch.ChannelId, "segment-1", new TwitchSegmentChange(Title: "x"), CancellationToken.None);
        var delete = await client.DeleteSegmentAsync(token, FakeTwitch.ClientId, FakeTwitch.ChannelId, "segment-1", CancellationToken.None);
        var byIds = await client.ScheduleByIdsAsync(token, FakeTwitch.ClientId, FakeTwitch.ChannelId, ["segment-1"], ownerToken: true, CancellationToken.None);
        var window = await client.ScheduleWindowAsync(token, FakeTwitch.ClientId, FakeTwitch.ChannelId, Evening, Evening.AddDays(28), ownerToken: true, CancellationToken.None);
        var search = await client.SearchCategoriesAsync(token, FakeTwitch.ClientId, "vr", 10, ownerToken: true, CancellationToken.None);

        Assert.True(change.Failure!.IsALimit);
        Assert.True(delete.Failure!.IsALimit);
        Assert.True(byIds.Failure!.IsALimit);
        Assert.True(window.Failure!.IsALimit);
        Assert.True(search.Failure!.IsALimit);
        Assert.Equal(5, ApiCalls(twitch).Count);
        Assert.Equal(5, twitch.LimitedRequests);
    }

    [Fact]
    public async Task AServerErrorIsSortedAsNoAnswer()
    {
        var (client, twitch) = Start();
        var token = await OwnerTokenAsync(client);
        twitch.ApiStatus = HttpStatusCode.BadGateway;

        var failed = await CreateAsync(client, token, Single(Evening));

        Assert.Equal(TwitchProblem.Unavailable, failed.Failure!.Problem);
    }

    [Fact]
    public async Task ReadingByIdsGivesTheEntriesAskedFor()
    {
        var (client, twitch) = Start();
        var token = await OwnerTokenAsync(client);
        twitch.Segments.Add(new("a", Evening, 60, "One", null, false));
        twitch.Segments.Add(new("b", Evening.AddDays(1), 60, "Two", "509658", false));
        twitch.Segments.Add(new("c", Evening.AddDays(2), 60, "Three", null, true));

        var found = await client.ScheduleByIdsAsync(token, FakeTwitch.ClientId, FakeTwitch.ChannelId, ["c", "b", "gone"], ownerToken: true, CancellationToken.None);

        Assert.Null(found.Failure);
        Assert.Equal(["b", "c"], found.Value!.Select(entry => entry.Id));
        Assert.Equal("Just Chatting", found.Value![0].CategoryName);
        Assert.True(found.Value![1].IsRecurring);

        var call = Assert.Single(ApiCalls(twitch));
        Assert.Equal("/helix/schedule", call.Uri.AbsolutePath);
        Assert.Contains("id=c&id=b&id=gone", call.Uri.Query);
    }

    [Fact]
    public async Task ReadingByManyIdsAsksAHundredAtATime()
    {
        var (client, twitch) = Start();
        var token = await OwnerTokenAsync(client);
        var ids = Enumerable.Range(1, 120).Select(number => "id-" + number).ToArray();

        var found = await client.ScheduleByIdsAsync(token, FakeTwitch.ClientId, FakeTwitch.ChannelId, ids, ownerToken: true, CancellationToken.None);

        Assert.Null(found.Failure);
        var calls = ApiCalls(twitch);
        Assert.Equal(2, calls.Count);
        Assert.Equal(100, calls[0].Uri.Query.Split('&').Count(part => part.StartsWith("id=")));
        Assert.Equal(20, calls[1].Uri.Query.Split('&').Count(part => part.StartsWith("id=")));
    }

    [Fact]
    public async Task ReadingAWindowFollowsThePagesAndStopsAtTheEnd()
    {
        var (client, twitch) = Start();
        var token = await OwnerTokenAsync(client);

        for (var day = 0; day < 30; day++)
            twitch.Segments.Add(new("day-" + day, Evening.AddDays(day), 60, "Day " + day, null, false));

        // 28 days from the first evening: entries 0 to 27.
        var found = await client.ScheduleWindowAsync(
            token, FakeTwitch.ClientId, FakeTwitch.ChannelId, Evening, Evening.AddDays(28), ownerToken: true, CancellationToken.None);

        Assert.Null(found.Failure);
        Assert.Equal(28, found.Value!.Count);
        Assert.Equal("day-0", found.Value![0].Id);
        Assert.Equal("day-27", found.Value![^1].Id);

        var calls = ApiCalls(twitch);
        Assert.Equal(2, calls.Count);
        Assert.Contains("first=25", calls[0].Uri.Query);
        Assert.Contains("start_time=2026-12-12T19%3A00%3A00Z", calls[0].Uri.Query);
        Assert.DoesNotContain("after=", calls[0].Uri.Query);
        Assert.Contains("after=c25", calls[1].Uri.Query);
    }

    [Fact]
    public async Task AChannelWithNoScheduleReadsAsNoEntries()
    {
        var (client, twitch) = Start();
        var token = await OwnerTokenAsync(client);
        twitch.ScheduleStatus = HttpStatusCode.NotFound;

        var window = await client.ScheduleWindowAsync(
            token, FakeTwitch.ClientId, FakeTwitch.ChannelId, Evening, Evening.AddDays(28), ownerToken: true, CancellationToken.None);
        var byIds = await client.ScheduleByIdsAsync(token, FakeTwitch.ClientId, FakeTwitch.ChannelId, ["a"], ownerToken: true, CancellationToken.None);

        Assert.Null(window.Failure);
        Assert.Empty(window.Value!);
        Assert.Null(byIds.Failure);
        Assert.Empty(byIds.Value!);
    }

    [Fact]
    public async Task AnAppTokenMayReadTheSchedule()
    {
        var (client, twitch) = Start();
        twitch.Segments.Add(new("a", Evening, 60, "One", null, false));
        var app = await client.TokenAsync(FakeTwitch.ClientId, FakeTwitch.ClientSecret, CancellationToken.None);

        var found = await client.ScheduleWindowAsync(
            app.Value!.Value, FakeTwitch.ClientId, FakeTwitch.ChannelId, Evening, Evening.AddDays(28), ownerToken: false, CancellationToken.None);

        Assert.Null(found.Failure);
        Assert.Equal("a", Assert.Single(found.Value!).Id);
    }

    [Fact]
    public async Task AnAppTokenTwitchRefusesOnAReadIsSortedAsAnAppTokenFailure()
    {
        var (client, twitch) = Start();
        var app = await client.TokenAsync(FakeTwitch.ClientId, FakeTwitch.ClientSecret, CancellationToken.None);
        twitch.RefuseTokenOnce = true;

        var refused = await client.ScheduleWindowAsync(
            app.Value!.Value, FakeTwitch.ClientId, FakeTwitch.ChannelId, Evening, Evening.AddDays(28), ownerToken: false, CancellationToken.None);

        Assert.Equal(TwitchProblem.Unauthorized, refused.Failure!.Problem);
    }

    [Fact]
    public async Task SearchingCategoriesGivesIdsAndNamesAndAsksForAtMostAHundred()
    {
        var (client, twitch) = Start();
        var token = await OwnerTokenAsync(client);

        var none = await client.SearchCategoriesAsync(token, FakeTwitch.ClientId, "zzz", 20, ownerToken: true, CancellationToken.None);
        Assert.Empty(none.Value!);

        var matches = await client.SearchCategoriesAsync(token, FakeTwitch.ClientId, "VRChat", 500, ownerToken: true, CancellationToken.None);

        var category = Assert.Single(matches.Value!);
        Assert.Equal(new TwitchCategory("509660", "VRChat"), category);

        var call = ApiCalls(twitch).Last();
        Assert.Equal("/helix/search/categories", call.Uri.AbsolutePath);
        Assert.Contains("first=100", call.Uri.Query);
        Assert.Contains("query=VRChat", call.Uri.Query);
    }
}
