namespace Modbot.Api.Features.OutsideAccess;

/// <summary>Who maps a route, which decides how a test can find it.</summary>
public enum OutsideRouteOwner
{
    /// <summary>Mapped by Modbot.Api. The test walks the app and finds it.</summary>
    Api,

    /// <summary>Mapped or served by the host (Program.cs). Listed by hand; the test cannot see it.</summary>
    Host,
}

/// <summary>One address that answers without a sign-in.</summary>
/// <param name="Method">GET, POST, PUT, DELETE or OPTIONS.</param>
/// <param name="Pattern">
/// The address exactly as the app maps it, route parameters included. For a route the host serves
/// that is not a mapped endpoint, a plain description such as <c>wwwroot files</c>.
/// </param>
/// <param name="BodyCap">
/// The most bytes of body the route may be sent. Null where the route has no body, or where the
/// plan sets none and the host's default applies (step 3 decides).
/// </param>
/// <param name="Owner">Who maps the route.</param>
public sealed record OutsideRoute(string Method, string Pattern, long? BodyCap, OutsideRouteOwner Owner)
{
    /// <summary>The route as the test compares it: method, a space, the address without a trailing slash.</summary>
    public string Key => $"{Method} {Normal(Pattern)}";

    /// <summary>An address with its trailing slash dropped, so <c>/a/</c> and <c>/a</c> are one route.</summary>
    public static string Normal(string? pattern)
    {
        var text = pattern ?? string.Empty;
        return text.Length > 1 ? text.TrimEnd('/') : text;
    }

    public static OutsideRoute Get(string pattern) => new("GET", pattern, null, OutsideRouteOwner.Api);

    public static OutsideRoute Post(string pattern, long? bodyCap = null) => new("POST", pattern, bodyCap, OutsideRouteOwner.Api);

    public static OutsideRoute Put(string pattern, long? bodyCap = null) => new("PUT", pattern, bodyCap, OutsideRouteOwner.Api);

    public static OutsideRoute Delete(string pattern, long? bodyCap = null) => new("DELETE", pattern, bodyCap, OutsideRouteOwner.Api);

    public static OutsideRoute Options(string pattern) => new("OPTIONS", pattern, null, OutsideRouteOwner.Api);

    public static OutsideRoute HostGet(string pattern) => new("GET", pattern, null, OutsideRouteOwner.Host);
}

/// <summary>What a limit counts.</summary>
public enum OutsideLimitKind
{
    /// <summary>Requests from one visitor.</summary>
    EachVisitor,

    /// <summary>Requests from one visitor who sent no key.</summary>
    EachVisitorWithoutKey,

    /// <summary>Requests carrying one key.</summary>
    EachKey,

    /// <summary>Wrong tries (a bad secret, a bad device token) from one visitor. Right ones are never counted.</summary>
    WrongTries,

    /// <summary>Requests from everyone together, per route.</summary>
    AllVisitors,
}

/// <summary>One limit: this many of a thing in this many minutes. Data only; <see cref="OutsideLimits"/> enforces it.</summary>
public sealed record OutsideLimit(OutsideLimitKind Kind, int Requests, int Minutes)
{
    public static OutsideLimit EachVisitor(int requests, int minutes = 1) => new(OutsideLimitKind.EachVisitor, requests, minutes);

    public static OutsideLimit EachVisitorWithoutKey(int requests, int minutes = 1) => new(OutsideLimitKind.EachVisitorWithoutKey, requests, minutes);

    public static OutsideLimit EachKey(int requests, int minutes = 1) => new(OutsideLimitKind.EachKey, requests, minutes);

    public static OutsideLimit WrongTries(int requests, int minutes = 1) => new(OutsideLimitKind.WrongTries, requests, minutes);

    public static OutsideLimit AllVisitors(int requests, int minutes = 1) => new(OutsideLimitKind.AllVisitors, requests, minutes);
}

/// <summary>A saved setting or secret, named by its place in the database.</summary>
/// <param name="Name">What the owner calls it.</param>
/// <param name="Table">The entity it is saved on, <c>Settings</c> for most.</param>
/// <param name="Columns">
/// The properties on that entity. A switch can need more than one (the join gate is on only with
/// both its mode and its captcha requirement); a pairing action has none.
/// </param>
public sealed record OutsideSetting(string Name, string Table, IReadOnlyList<string> Columns);

/// <summary>A set of routes that share one switch, one limit and one set of secrets.</summary>
/// <param name="Key">A short stable name for logs and the owner's page.</param>
/// <param name="Name">The plain name a person reads.</param>
/// <param name="Routes">Every route of the group.</param>
/// <param name="Switch">The setting that turns the group on, or null when it always answers.</param>
/// <param name="Limits">The limits the group gets (the limits table of the plan, Part 1). NOT MEASURED.</param>
/// <param name="Secrets">The tokens and keys the group uses.</param>
/// <param name="Kept">What already protects the group today and stays as it is.</param>
/// <param name="Extra">What steps 3 to 5 add that does not fit a limit.</param>
/// <param name="LogsAddress">
/// False where the page promises the visitor's address is not kept or passed on (the captcha page):
/// a refusal is logged with the group's name and nothing else.
/// </param>
public sealed record OutsideGroup(
    string Key,
    string Name,
    IReadOnlyList<OutsideRoute> Routes,
    OutsideSetting? Switch,
    IReadOnlyList<OutsideLimit> Limits,
    IReadOnlyList<OutsideSetting> Secrets,
    string? Kept = null,
    string? Extra = null,
    bool LogsAddress = true)
{
    /// <summary>
    /// Whether turning the group on needs the outside access warning accepted first. Every group
    /// with a switch does: one that always answers has nothing to turn on.
    /// </summary>
    public bool NeedsAcceptance => Switch is not null;
}
