namespace MailInsights.Api;

/// <summary>
/// Cross-site request protection for writes. Every POST, PATCH, PUT or DELETE under /api must carry the
/// X-MailInsights-Client header, which the dashboard always sends. A browser cannot add a custom header to a
/// cross-origin request without a CORS preflight, and CORS only allows it from the dashboard origin, so another site
/// cannot start a run (and spend model tokens) with a hidden form posted to localhost. Reads need no header.
/// </summary>
public static class ClientHeader
{
    public const string Name = "X-MailInsights-Client";

    public static IApplicationBuilder UseClientHeaderForWrites(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var request = context.Request;
        var write = HttpMethods.IsPost(request.Method) || HttpMethods.IsPatch(request.Method)
            || HttpMethods.IsPut(request.Method) || HttpMethods.IsDelete(request.Method);
        if (write && request.Path.StartsWithSegments("/api") && string.IsNullOrWhiteSpace(request.Headers[Name]))
        {
            await Results.Problem(
                    $"Write requests must send the {Name} header (the dashboard does).",
                    statusCode: StatusCodes.Status403Forbidden,
                    title: "Missing client header")
                .ExecuteAsync(context)
                .ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    });
}
