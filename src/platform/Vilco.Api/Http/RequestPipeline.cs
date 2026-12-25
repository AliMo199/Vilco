using System.Diagnostics;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Diagnostics;
using Vilco.Application.Common;

namespace Vilco.Api.Http;

public sealed class HttpRequestContext(IHttpContextAccessor accessor) : IRequestContext
{
    public Guid UserId =>
        Guid.TryParse(accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
            ? userId
            : throw new InvalidOperationException("This operation needs a signed-in user.");

    public string CorrelationId => accessor.HttpContext?.GetCorrelationId() ?? "none";
}

public static partial class RequestPipeline
{
    public const string CorrelationHeader = "X-Correlation-Id";
    public const string ClientHeader = "X-Vilco-Client";

    public static string GetCorrelationId(this HttpContext context) =>
        context.Items[CorrelationHeader] as string ?? context.TraceIdentifier;

    /// <summary>Correlates and logs requests by route pattern. Raw paths can contain signed tokens.</summary>
    public static IApplicationBuilder UseRequestLogging(this WebApplication app) => app.Use(async (context, next) =>
    {
        var supplied = context.Request.Headers[CorrelationHeader].ToString();
        var correlationId = CorrelationPattern().IsMatch(supplied) ? supplied : Guid.NewGuid().ToString("N");
        context.Items[CorrelationHeader] = correlationId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[CorrelationHeader] = correlationId;
            return Task.CompletedTask;
        });
        using var scope = app.Logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId });
        var started = Stopwatch.GetTimestamp();
        await next(context);

        // The exception handler clears the endpoint, but keeps the original on its feature.
        var endpoint = context.Features.Get<IExceptionHandlerFeature>()?.Endpoint ?? context.GetEndpoint();
        var route = (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? "(unmatched)";
        LogRequest(
            app.Logger,
            context.Request.Method,
            route,
            context.Response.StatusCode,
            Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    });

    /// <summary>Applied when the response starts, because the exception handler clears earlier headers.</summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; sandbox";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Cross-Origin-Resource-Policy"] = "same-origin";
            if (headers.CacheControl.Count == 0)
            {
                headers.CacheControl = "no-store";
            }

            return Task.CompletedTask;
        });
        return next(context);
    });

    /// <summary>
    /// CSRF defense in depth beside SameSite=Strict cookies. Other origins cannot send a custom
    /// header without a CORS preflight, and this API allows no cross-origin callers.
    /// </summary>
    public static IApplicationBuilder UseClientHeaderCheck(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        var method = context.Request.Method;
        var isSafe = HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);
        if (isSafe || context.Request.Headers.ContainsKey(ClientHeader))
        {
            return next(context);
        }

        return Results.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: "Missing client header",
            detail: $"Requests that change data must send the {ClientHeader} header.",
            extensions: new Dictionary<string, object?> { ["code"] = "client_header_missing" })
            .ExecuteAsync(context);
    });

    [GeneratedRegex("^[A-Za-z0-9-]{8,64}$")]
    private static partial Regex CorrelationPattern();

    [LoggerMessage(Level = LogLevel.Information, Message = "{Method} {Route} -> {StatusCode} in {ElapsedMs:0.0} ms")]
    private static partial void LogRequest(ILogger logger, string method, string route, int statusCode, double elapsedMs);
}
