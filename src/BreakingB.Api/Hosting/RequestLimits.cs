using Microsoft.AspNetCore.Http.Features;

namespace BreakingB.Api.Hosting;

/// <summary>The body limit on /api and /mcp, so no single request can make an instance read a large body (A-5). A starting value.</summary>
public static class RequestLimits
{
    /// <summary>The largest JSON body: 50 lines need a small part of it. Uploads (B9) set their own.</summary>
    public const long MaxBody = 1024 * 1024;

    /// <summary>An Admin's CPT description file (CPT-03): its own limit, with room for the form around it.</summary>
    public const long MaxUpload = BreakingB.Admin.UploadFormat.MostBytes + (64 * 1024);

    /// <summary>A CMS file an Admin supplies for a held release (ING-21), with room for the form around it.</summary>
    public static readonly long MaxImport = Endpoints.AdminEndpoints.ImportMostBytes + (64 * 1024);

    /// <summary>A bulk upload (BULK-03), the file itself as the body.</summary>
    public static readonly long MaxJobUpload = BreakingB.Bulk.Reading.UploadLimits.Standard.MostBytes;

    /// <summary>Refuses a body over the limit before anything reads it; a body without a declared length is cut off at the limit.</summary>
    public static async Task LimitBodyAsync(HttpContext context, RequestDelegate next)
    {
        if (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments(McpHosting.Path))
        {
            var upload = Endpoints.JobEndpoints.IsUpload(context.Request);
            var limit = context.Request.Path.StartsWithSegments(Endpoints.AdminEndpoints.UploadPath) ? MaxUpload
                : Endpoints.AdminEndpoints.IsImport(context.Request.Path) ? MaxImport
                : upload ? MaxJobUpload
                : MaxBody;
            if (context.Request.ContentLength > limit)
            {
                await TooLarge(limit, context.Request.Path).ExecuteAsync(context);
                return;
            }

            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
            {
                // A job's reader stops a body without a declared length one byte past the limit itself, and rejects the job.
                size.MaxRequestBodySize = upload ? limit + 1 : limit;
            }

            // The server stops a body without a declared length at the limit. Minimal APIs answer that with 413
            // themselves; the MCP transport does not, so it is answered here.
            try
            {
                await next(context);
            }
            catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge && !context.Response.HasStarted)
            {
                await TooLarge(limit, context.Request.Path).ExecuteAsync(context);
            }

            return;
        }

        await next(context);
    }

    /// <summary>The refusal, in the words of the screen that sends the request: an 835 is attached to a job, not split into jobs.</summary>
    private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult TooLarge(long limit, PathString path) => TypedResults.Problem(
        title: "The request is too large",
        detail: limit == MaxBody ? "Send at most 1 MiB; more lines go in several requests."
            : limit == MaxImport ? $"Supply a file of at most {Endpoints.AdminEndpoints.ImportMostBytes / 1_000_000} MB."
            : limit == MaxJobUpload && Endpoints.ReconciliationEndpoints.IsRemittance(path) ? $"Attach a file of at most {MaxJobUpload / 1_000_000} MB."
            : limit == MaxJobUpload ? $"Upload at most {MaxJobUpload / 1_000_000} MB; split a larger file into several jobs."
            : $"Upload at most {BreakingB.Admin.UploadFormat.MostBytes / 1_000_000} MB.",
        statusCode: StatusCodes.Status413PayloadTooLarge,
        type: "/problems/too-large");
}
