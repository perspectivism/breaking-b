using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Timeouts;

namespace BreakingB.Api.Hosting;

/// <summary>Bounds on one request to /api or /mcp, so no single request can tie up an instance (A-5). Starting values.</summary>
public static class RequestLimits
{
    /// <summary>The largest JSON body: 50 lines need a small part of it. Uploads (B9) set their own.</summary>
    public const long MaxBody = 1024 * 1024;

    /// <summary>How long a request may run before it is canceled.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public static IServiceCollection AddRequestLimits(this IServiceCollection services) =>
        services.AddRequestTimeouts(o => o.DefaultPolicy = new RequestTimeoutPolicy { Timeout = Timeout, TimeoutStatusCode = StatusCodes.Status503ServiceUnavailable });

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
