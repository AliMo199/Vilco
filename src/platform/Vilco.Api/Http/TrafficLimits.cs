using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;

namespace Vilco.Api.Http;

/// <summary>Limits how fast one person or address can send requests. Quotas limit how much an organization can use.</summary>
public static class TrafficLimits
{
    /// <summary>Sign-in and everything that sends email or reveals accounts. Counted by address.</summary>
    public const string AuthPolicy = "auth";

    /// <summary>Requests that start expensive work. Counted by person.</summary>
    public const string StartPolicy = "start";

    public static void AddTrafficLimits(this IServiceCollection services, IConfiguration configuration)
    {
        var authPerMinute = configuration.GetValue("RateLimits:AuthPerMinute", 20);
        var startsPerMinute = configuration.GetValue("RateLimits:StartsPerMinute", 20);
        var requestsPerMinute = configuration.GetValue("RateLimits:RequestsPerMinute", 1200);
        services.AddRateLimiter(options =>
        {
            options.AddPolicy(AuthPolicy, context => PerMinute(FindAddress(context), authPerMinute));
            options.AddPolicy(StartPolicy, context => PerMinute(FindCaller(context), startsPerMinute));
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                context.Request.Path.StartsWithSegments("/health")
                    ? RateLimitPartition.GetNoLimiter("health")
                    : PerMinute(FindCaller(context), requestsPerMinute));
            options.OnRejected = RejectAsync;
        });
    }

    /// <summary>
    /// Behind a proxy, the address of the visitor is only in a header. Anyone can send that header, so it counts only
    /// when it comes from a proxy in the settings.
    /// </summary>
    public static void AddTrustedProxies(this IServiceCollection services, IConfiguration configuration)
    {
        var networks = configuration.GetSection("Proxy:TrustedNetworks").Get<string[]>() ?? [];
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            options.ForwardedHeaders = networks.Length == 0
                ? ForwardedHeaders.None
                : ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            foreach (var network in networks)
            {
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
            }
        });
    }

    private static RateLimitPartition<string> PerMinute(string key, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = TimeSpan.FromMinutes(1),
        });

    private static string FindCaller(HttpContext context) =>
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } userId ? $"user:{userId}" : FindAddress(context);

    private static string FindAddress(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address is null)
        {
            return "address:unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        // One home or server usually owns a whole /64 of IPv6 addresses.
        return address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
            ? $"address:{Convert.ToHexString(address.GetAddressBytes().AsSpan(0, 8))}"
            : $"address:{address}";
    }

    private static async ValueTask RejectAsync(OnRejectedContext rejected, CancellationToken cancellationToken)
    {
        var wait = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? retryAfter
            : TimeSpan.FromMinutes(1);
        rejected.HttpContext.Response.Headers.RetryAfter =
            Math.Ceiling(wait.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        await Results.Problem(
            statusCode: StatusCodes.Status429TooManyRequests,
            detail: "Too many requests. Wait a minute, then try again.",
            extensions: new Dictionary<string, object?> { ["code"] = "too_many_requests" })
            .ExecuteAsync(rejected.HttpContext);
    }
}
