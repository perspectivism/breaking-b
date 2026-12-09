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
                await TypedResults.Problem(
                    title: "The request is too large",
                    detail: "Send at most 1 MiB; more lines go in several requests.",
                    statusCode: StatusCodes.Status413PayloadTooLarge,
                    type: "/problems/too-large").ExecuteAsync(context);
                return;
            }

            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
            {
                size.MaxRequestBodySize = MaxBody;
            }
        }

        await next(context);
    }
}
