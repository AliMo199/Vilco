namespace App.Api.Http;

public static class ClientHeader
{
    public const string Name = "X-App-Client";

    /// <summary>
    /// Protects signed-in people from forged requests, together with the SameSite cookie. Other websites cannot send
    /// this header, because the API allows no cross-origin requests.
    /// </summary>
    public static IApplicationBuilder UseClientHeader(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        var method = context.Request.Method;
        var isRead = HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);
        return isRead || context.Request.Headers.ContainsKey(Name)
            ? next(context)
            : Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                detail: $"Requests that change data must send the {Name} header.").ExecuteAsync(context);
    });
}
