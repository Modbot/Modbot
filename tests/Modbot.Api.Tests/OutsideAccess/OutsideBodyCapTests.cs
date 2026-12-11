using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Modbot.Api.Features.OutsideAccess;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.OutsideAccess;

/// <summary>
/// What a stranger can send is small. Each address <see cref="OutsideAccessList"/> gives a size cap
/// refuses a body over it with a 413, before sign-in, and every other address keeps the host's
/// default of 1 MiB. The endpoints that take uploads raise their own cap, and these tests are what
/// notices if one stops doing so.
/// </summary>
/// <remarks>
/// The in-process server has no body-size feature of its own, so what it checks is the size the
/// request says it has (Content-Length). The cut-off for a body that does not say is the catch
/// path, tested apart from the pipeline.
/// </remarks>
[Collection(nameof(PostgresCollection))]
public class OutsideBodyCapTests
{
    private readonly PostgresFixture _db;

    public OutsideBodyCapTests(PostgresFixture db) => _db = db;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The groups that name at least one size cap on a route the API maps.</summary>
    public static IEnumerable<object[]> CappedGroups()
        => OutsideAccessList.Groups
            .Where(group => group.Routes.Any(IsCapped))
            .Select(group => new object[] { group.Key });

    [Theory]
    [MemberData(nameof(CappedGroups))]
    public async Task ABodyOneByteOverTheCap_IsRefused_OnEveryCappedRouteOfTheGroup(string groupKey)
    {
        // The AI apps' routes answer 404 before anything else while their switch is off, and the
        // switch is whatever an earlier test left in the database.
        await using (var db = _db.NewContext())
        {
            var settings = await db.GetSettingsAsync(Ct);
            settings.McpServerEnabled = true;
            await db.SaveChangesAsync(Ct);
        }

        await using var host = await ApiTestHost.StartAsync(_db, companion: true);
        var group = OutsideAccessList.Groups.Single(g => g.Key == groupKey);

        var wrong = new List<string>();

        foreach (var route in group.Routes.Where(IsCapped))
        {
            var cap = route.BodyCap!.Value;
            var request = new HttpRequestMessage(new HttpMethod(route.Method), Sample(route.Pattern))
            {
                Content = Body(new byte[cap + 1]),
            };

            using var response = await host.Client.SendAsync(request, Ct);

            if (response.StatusCode != System.Net.HttpStatusCode.RequestEntityTooLarge)
            {
                wrong.Add($"{route.Key}: {(int)response.StatusCode}, not 413");
                continue;
            }

            var json = await ApiTestHost.BodyOf(response, Ct);
            var code = json.GetProperty("code").GetString();

            // The companion keeps its own error shape under /api/v1; everything else is a problem.
            var companion = Regex.IsMatch(route.Pattern, "^/api/v[^/]*/companion");
            var expected = companion ? "batch_too_large" : "too-large";
            var type = response.Content.Headers.ContentType?.MediaType;

            if (code != expected)
                wrong.Add($"{route.Key}: code {code}, not {expected}");

            if (!companion && type != "application/problem+json")
                wrong.Add($"{route.Key}: content type {type}, not application/problem+json");
        }

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    [Theory]
    [InlineData("POST", "/api/auth/login", 16 * 1024)]
    [InlineData("POST", "/api/v1/companion/pair", 4 * 1024)]
    [InlineData("POST", "/api/v1/companion/events", 256 * 1024)]
    [InlineData("POST", "/api/captcha/ticket", 8 * 1024)]
    public async Task ABodyExactlyAtTheCap_IsNotRefusedForItsSize(string method, string path, int cap)
    {
        await using var host = await ApiTestHost.StartAsync(_db, companion: true);

        // Valid JSON, so the answer (whatever it is) comes from the endpoint and not the reader.
        var head = Encoding.UTF8.GetBytes("{\"padding\":\"");
        var tail = Encoding.UTF8.GetBytes("\"}");
        var bytes = new byte[cap];
        head.CopyTo(bytes, 0);
        tail.CopyTo(bytes, cap - tail.Length);
        Array.Fill(bytes, (byte)'a', head.Length, cap - head.Length - tail.Length);

        var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = Body(bytes) };

        using var response = await host.Client.SendAsync(request, Ct);

        Assert.NotEqual(System.Net.HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public void TheCapsAreTheOnesTheListGives_AndAnUploadWithItsOwnCapHasNone()
    {
        Assert.Equal<long?>(16 * 1024, OutsideBodyCaps.CapOf("POST", "/api/auth/login"));
        Assert.Equal<long?>(4 * 1024, OutsideBodyCaps.CapOf("POST", "/api/v{apiVersion:int}/companion/pair"));
        Assert.Equal<long?>(256 * 1024, OutsideBodyCaps.CapOf("POST", "/api/v{apiVersion:int}/companion/events"));

        // A trailing slash is the same address, as in the list.
        Assert.Equal<long?>(16 * 1024, OutsideBodyCaps.CapOf("POST", "/api/auth/login/"));

        // The clip upload raises its own cap, so the list gives it none.
        Assert.Null(OutsideBodyCaps.CapOf("POST", "/api/v{apiVersion:int}/companion/clip-requests/{requestId:guid}/clip"));

        // A cap belongs to a method and an address, not to the address alone.
        Assert.Null(OutsideBodyCaps.CapOf("GET", "/api/auth/login"));
        Assert.Null(OutsideBodyCaps.CapOf("POST", "/api/not-listed"));
        Assert.Null(OutsideBodyCaps.CapOf("POST", null));
    }

    [Fact]
    public void TheHostDefaultIsOneMebibyte_AndTheServerIsGivenIt()
    {
        Assert.Equal(1024 * 1024, OutsideBodyCaps.HostDefault);

        var program = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Modbot.Server", "Program.cs"));

        Assert.Contains("ConfigureKestrel", program, StringComparison.Ordinal);
        Assert.Contains("Limits.MaxRequestBodySize = OutsideBodyCaps.HostDefault", program, StringComparison.Ordinal);

        var cors = program.IndexOf("app.UseApiCors()", StringComparison.Ordinal);
        var caps = program.IndexOf("app.UseOutsideBodyCaps()", StringComparison.Ordinal);
        var signIn = program.IndexOf("app.UseAuthentication()", StringComparison.Ordinal);

        Assert.True(cors >= 0 && caps > cors && signIn > caps, "UseOutsideBodyCaps must run after UseApiCors and before UseAuthentication.");
    }

    [Fact]
    public async Task AServerCutOff_OnACappedRoute_IsAnswered413_InTheApiErrorShape()
    {
        var context = await RunAsync(
            "POST", "/api/auth/login", "/api/auth/login", new BadHttpRequestException("too big", StatusCodes.Status413PayloadTooLarge));

        Assert.Equal(StatusCodes.Status413PayloadTooLarge, context.Response.StatusCode);
        Assert.Equal("application/problem+json", context.Response.ContentType);
        Assert.Equal("too-large", (await JsonOfAsync(context)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task AServerCutOff_OnTheCompanion_IsAnswered413_InTheCompanionShape()
    {
        var context = await RunAsync(
            "POST", "/api/v1/companion/events", "/api/v{apiVersion:int}/companion/events",
            new BadHttpRequestException("too big", StatusCodes.Status413PayloadTooLarge));

        Assert.Equal(StatusCodes.Status413PayloadTooLarge, context.Response.StatusCode);
        Assert.Equal("batch_too_large", (await JsonOfAsync(context)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task AnyOtherBadRequest_OnACappedRoute_IsLeftToTheRestOfTheApp()
    {
        await Assert.ThrowsAsync<BadHttpRequestException>(() => RunAsync(
            "POST", "/api/auth/login", "/api/auth/login", new BadHttpRequestException("bad", StatusCodes.Status400BadRequest)));
    }

    [Fact]
    public async Task ACutOff_OnARouteWithNoCap_IsLeftToTheRouteThatRaisedItsOwn()
    {
        await Assert.ThrowsAsync<BadHttpRequestException>(() => RunAsync(
            "POST", "/api/v1/companion/health", "/api/v{apiVersion:int}/companion/health",
            new BadHttpRequestException("too big", StatusCodes.Status413PayloadTooLarge)));
    }

    /// <summary>
    /// The routes that take an upload or an import raise the cap for themselves, inside the handler
    /// and before they read. If a file stops doing so, the host default of 1 MiB would cut the
    /// upload off. The count is how many places in the file take a body.
    /// </summary>
    [Theory]
    [InlineData("BlueskyProfile/BlueskyProfileEndpoints.cs", 1)]
    [InlineData("Calendar/CalendarBlueskyVideoFiles.cs", 1)]
    [InlineData("Calendar/CalendarEndpoints.cs", 3)]
    [InlineData("Companion/ClipRequests/ClipRequestEndpoints.cs", 1)]
    [InlineData("Evidence/EvidenceUploadEndpoints.cs", 1)]
    [InlineData("Imports/ImportEndpoints.cs", 1)]
    [InlineData("Posts/PostEndpoints.cs", 1)]
    [InlineData("Settings/GoogleCalendarSettingsEndpoints.cs", 1)]
    [InlineData("Supporters/KofiWebhookEndpoint.cs", 1)]
    [InlineData("Supporters/PatreonWebhookEndpoint.cs", 1)]
    public void AnUploadFile_StillRaisesItsOwnCap(string file, int places)
    {
        var path = Path.Combine(RepoRoot(), "src", "Modbot.Api", "Features", file.Replace('/', Path.DirectorySeparatorChar));
        var source = File.ReadAllText(path);

        var found = Regex.Matches(source, @"MaxRequestBodySize\s*=[^=]").Count;

        Assert.True(
            found == places,
            $"{file} sets MaxRequestBodySize in {found} places, expected {places}. An upload that stops raising its "
            + "own cap is cut off at the host's 1 MiB; one that is added needs a line here.");
    }

    private static bool IsCapped(OutsideRoute route)
        => route.Owner == OutsideRouteOwner.Api && route.BodyCap is not null;

    /// <summary>A real address for a listed pattern: a token, an id, an API version, a path.</summary>
    private static string Sample(string pattern)
        => Regex.Replace(pattern, @"\{(\*{0,2})(\w+)(?::(\w+))?\}", match =>
            match.Groups[1].Length > 0
                ? "api/1/sample"
                : match.Groups[3].Value switch
                {
                    "guid" => Guid.NewGuid().ToString(),
                    "int" => "1",
                    _ => "sample",
                });

    private static ByteArrayContent Body(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        content.Headers.ContentLength = bytes.Length;
        return content;
    }

    private static async Task<DefaultHttpContext> RunAsync(string method, string path, string pattern, Exception thrown)
    {
        var services = new ServiceCollection().AddLogging().BuildServiceProvider();

        var app = new ApplicationBuilder(services);
        app.UseOutsideBodyCaps();
        app.Run(_ => throw thrown);
        var pipeline = app.Build();

        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = method;
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();
        context.SetEndpoint(new RouteEndpoint(
            _ => Task.CompletedTask, RoutePatternFactory.Parse(pattern), 0, EndpointMetadataCollection.Empty, "test"));

        await pipeline(context);
        return context;
    }

    private static async Task<JsonElement> JsonOfAsync(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body);
        return JsonDocument.Parse(await reader.ReadToEndAsync(Ct)).RootElement.Clone();
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Modbot.slnx")))
            dir = dir.Parent;

        return dir?.FullName ?? throw new InvalidOperationException("Could not locate Modbot.slnx.");
    }
}
