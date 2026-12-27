using System.Globalization;
using BreakingB.Catalog;
using BreakingB.Pricing.Contract;

namespace BreakingB.Api.Hosting;

/// <summary>Error responses as RFC 9457 problem details (API-03).</summary>
public static class Problems
{
    /// <summary>When to try again after data was unavailable.</summary>
    public static readonly TimeSpan RetryUnavailable = TimeSpan.FromSeconds(5);

    /// <summary>When to try again while Breaking B starts: someone may be looking at a page that waits for it.</summary>
    public static readonly TimeSpan RetryStarting = TimeSpan.FromSeconds(2);

    public static IResult Invalid(IReadOnlyList<FieldError> errors) => TypedResults.Problem(
        title: "The request is not valid",
        detail: "Correct the fields listed in errors.",
        statusCode: StatusCodes.Status400BadRequest,
        type: "/problems/invalid-request",
        extensions: new Dictionary<string, object?> { ["errors"] = FieldError.Listed(errors) });

    /// <summary>A request that cannot be priced, with the unpriced-result fields as extension members (RES-04).</summary>
    public static IResult Unpriced(UnpricedBody unpriced) => TypedResults.Problem(
        title: "Estimate unavailable",
        detail: unpriced.Detail,
        statusCode: StatusCodes.Status422UnprocessableEntity,
        type: "/problems/estimate-unavailable",
        extensions: new Dictionary<string, object?>
        {
            ["reason"] = unpriced.Reason,
            ["line"] = unpriced.Line,
            ["dateOfService"] = unpriced.DateOfService,
            ["availablePricingDates"] = unpriced.AvailablePricingDates,
            ["amounts"] = unpriced.Amounts,
            ["nextSteps"] = unpriced.NextSteps,
            ["data"] = unpriced.Data,
            ["offer"] = unpriced.Offer,
            ["coverage"] = unpriced.Coverage,
            ["refusedRates"] = unpriced.RefusedRates,
        });

    /// <summary>An archived file this instance does not serve, saying why (EXP-03).</summary>
    public static IResult NotServed(ArchivedCopy copy) => TypedResults.Problem(
        title: "The archived copy is not served",
        detail: copy.Text,
        statusCode: copy.Reason == ArchivedCopy.NotArchived.Reason ? StatusCodes.Status404NotFound : StatusCodes.Status403Forbidden,
        type: "/problems/file-not-served",
        extensions: new Dictionary<string, object?> { ["reason"] = copy.Reason });

    public static IResult Throttled(HttpContext context, TimeSpan retryAfter) =>
        WithRetry(context, retryAfter, StatusCodes.Status429TooManyRequests, "/problems/rate-limited", "Too many requests", "Wait, then try again.");

    public static IResult Unavailable(HttpContext context, string detail) =>
        WithRetry(context, RetryUnavailable, StatusCodes.Status503ServiceUnavailable, "/problems/unavailable", "Not available yet", detail);

    /// <summary>Unavailable only until the data is read at the start, with a reason, so a page can say so (WS-07).</summary>
    public static IResult Starting(HttpContext context, string detail) =>
        WithRetry(context, RetryStarting, StatusCodes.Status503ServiceUnavailable, "/problems/unavailable", "Not available yet", detail, "starting");

    /// <summary>No description is loaded for a code on a date, so there is nothing to explain (AI-14).</summary>
    public static IResult NoDescription() => TypedResults.Problem(
        title: "No description loaded",
        detail: "No description is loaded for this code on this date.",
        statusCode: StatusCodes.Status404NotFound,
        type: "/problems/no-description",
        extensions: new Dictionary<string, object?> { ["reason"] = "no_description" });

    /// <summary>AI cannot answer now (ai.md, When AI is unavailable); only a passing cause says when to try again.</summary>
    public static IResult AiUnavailable(HttpContext context, string reason, string detail, bool passing)
    {
        if (passing)
        {
            context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(RetryUnavailable.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }

        return TypedResults.Problem(
            title: "AI unavailable", detail: detail, statusCode: StatusCodes.Status503ServiceUnavailable, type: "/problems/ai-unavailable",
            extensions: new Dictionary<string, object?> { ["reason"] = reason });
    }

    public static IResult WithRetry(HttpContext context, TimeSpan retryAfter, int status, string type, string title, string detail, string? reason = null)
    {
        context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        return TypedResults.Problem(
            title: title, detail: detail, statusCode: status, type: type,
            extensions: reason is null ? null : new Dictionary<string, object?> { ["reason"] = reason });
    }
}
