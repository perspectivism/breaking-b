using Microsoft.AspNetCore.Http.Features;

namespace BreakingB.Api.Hosting;

/// <summary>The body limit on /api and /mcp, so no single request can make an instance read a large body (A-5). A starting value.</summary>
public static class RequestLimits
{
    /// <summary>The largest JSON body: 50 lines need a small part of it. Uploads (B9) set their own.</summary>
    public const long MaxBody = 1024 * 1024;

    /// <summary>Refuses a body over the limit before anything reads it; a body without a declared length is cut off at the limit.</summary>
    public static async Task LimitBodyAsync(HttpContext context, RequestDelegate next)
    {
        if (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments(McpHosting.Path))
        {
            if (context.Request.ContentLength > MaxBody)
            {
                await TooLarge().ExecuteAsync(context);
                return;
            }

            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
            {
                size.MaxRequestBodySize = MaxBody;
            }

            // The server stops a body without a declared length at the limit. Minimal APIs answer that with 413
            // themselves; the MCP transport does not, so it is answered here.
            try
            {
                await next(context);
            }
            catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge && !context.Response.HasStarted)
            {
                await TooLarge().ExecuteAsync(context);
            }

            return;
        }

        await next(context);
    }

    private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult TooLarge() => TypedResults.Problem(
        title: "The request is too large",
        detail: "Send at most 1 MiB; more lines go in several requests.",
        statusCode: StatusCodes.Status413PayloadTooLarge,
        type: "/problems/too-large");
}
