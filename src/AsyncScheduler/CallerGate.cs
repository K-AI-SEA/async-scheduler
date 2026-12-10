using System.Security.Cryptography;
using System.Text;

namespace AsyncScheduler;

/// <summary>One entry of the optional top-level <c>Callers</c> array: who may call the API, and where its jobs may call.</summary>
public sealed class CallerConfig
{
    public string Name { get; set; } = "";
    public string Key { get; set; } = "";
    /// <summary>Absolute URL prefixes; a job's <c>destinationUrl</c> must have the same scheme, host and port and start with the path.</summary>
    public string[] Destinations { get; set; } = [];
}

/// <summary>
/// Per-caller destination allowlist. With no <c>Callers</c> configured the API is open as before (backwards compatible).
/// With callers configured, every <c>/v1</c> call must come through <c>/c/{key}/v1/...</c> with a configured key, and a
/// job may only be registered for a destination listed for that caller. The key travels in the path, so it is never
/// among the headers a job forwards.
/// </summary>
public sealed class CallerGate
{
    public const string PathPrefix = "/c/";
    private const string CallerItem = "async-scheduler:caller";
    private readonly (CallerConfig Caller, byte[] Key, Uri[] Destinations)[] callers;

    public CallerGate(IConfiguration configuration)
    {
        var configured = configuration.GetSection("Callers").Get<CallerConfig[]>() ?? [];
        callers = configured.Select(Parse).ToArray();
    }

    public bool Enabled => callers.Length > 0;

    private static (CallerConfig, byte[], Uri[]) Parse(CallerConfig c)
    {
        if (string.IsNullOrWhiteSpace(c.Name) || c.Key.Length < 16)
            throw new InvalidOperationException($"Invalid Callers entry '{c.Name}': Name and a Key of at least 16 characters are required.");
        if (c.Destinations.Length == 0)
            throw new InvalidOperationException($"Invalid Callers entry '{c.Name}': at least one Destinations entry is required.");
        var destinations = c.Destinations.Select(d =>
            Uri.TryCreate(d, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) && u.UserInfo.Length == 0
                ? u
                : throw new InvalidOperationException($"Invalid Callers entry '{c.Name}': destination '{d}' is not an absolute http(s) URL.")).ToArray();
        return (c, Encoding.UTF8.GetBytes(c.Key), destinations);
    }

    /// <summary>Middleware: resolves <c>/c/{key}</c> to a caller and strips it; refuses <c>/v1</c> calls without one when enabled.</summary>
    public async Task Handle(HttpContext http, RequestDelegate next)
    {
        var path = http.Request.Path.Value ?? "";
        if (path.StartsWith(PathPrefix, StringComparison.Ordinal))
        {
            var rest = path[PathPrefix.Length..];
            var slash = rest.IndexOf('/');
            var key = Encoding.UTF8.GetBytes(slash < 0 ? rest : rest[..slash]);
            var match = callers.FirstOrDefault(c => CryptographicOperations.FixedTimeEquals(c.Key, key));
            if (match.Caller is null)
            {
                await Refuse(http, StatusCodes.Status401Unauthorized, "Unknown caller key.");
                return;
            }
            http.Items[CallerItem] = match;
            http.Request.Path = slash < 0 ? "/" : rest[slash..];
        }
        else if (Enabled && path.StartsWith("/v1/", StringComparison.Ordinal))
        {
            await Refuse(http, StatusCodes.Status401Unauthorized,
                "Callers are configured: call the API as /c/{key}/v1/... with the key configured for your service.");
            return;
        }
        await next(http);
    }

    /// <summary>Null when <paramref name="destinationUrl"/> may be registered by this request's caller, else the refusal.</summary>
    public IResult? Check(HttpContext http, string destinationUrl)
    {
        if (!Enabled) return null;
        if (http.Items[CallerItem] is not ValueTuple<CallerConfig, byte[], Uri[]> caller)
            return Results.Json(new { error = "No caller: call the API as /c/{key}/v1/..." }, statusCode: StatusCodes.Status401Unauthorized);
        if (Uri.TryCreate(destinationUrl, UriKind.Absolute, out var target) && caller.Item3.Any(d => Allows(d, target)))
            return null;
        return Results.Json(new
        {
            error = $"destinationUrl '{destinationUrl}' is not allowed for caller '{caller.Item1.Name}'.",
            allowed = caller.Item1.Destinations,
        }, statusCode: StatusCodes.Status403Forbidden);
    }

    internal static bool Allows(Uri allowed, Uri target) =>
        target.UserInfo.Length == 0
        && string.Equals(allowed.Scheme, target.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(allowed.IdnHost, target.IdnHost, StringComparison.OrdinalIgnoreCase)
        && allowed.Port == target.Port
        && target.AbsolutePath.StartsWith(allowed.AbsolutePath, StringComparison.Ordinal)
        && (allowed.AbsolutePath.EndsWith('/') || target.AbsolutePath.Length == allowed.AbsolutePath.Length
            || target.AbsolutePath[allowed.AbsolutePath.Length] == '/');

    private static Task Refuse(HttpContext http, int status, string error) =>
        Results.Json(new { error }, statusCode: status).ExecuteAsync(http);
}
