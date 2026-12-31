using System.ComponentModel;
using System.Globalization;
using BreakingB.Admin;
using Dapper;
using Npgsql;

namespace BreakingB.Ai;

/// <summary>How far search by meaning is (AI-02, ADM-06): what an Admin sees while it is prepared, and why it stopped.</summary>
public sealed record MeaningState(
    [property: Description("off: AI is off or not connected. starting: preparation begins within a minute or so. empty: there is nothing to prepare until codes or documents have loaded. preparing: searches use codes and words until it ends. ready: searches use it. updating: searches use it while new or changed texts are added. stopped: it needs attention; see problem.")] string State,
    [property: Description("The part of the text prepared, from 0 to 99, while preparing, updating or stopped halfway; otherwise null.")] int? Percent,
    [property: Description("About how many minutes are left, at this instance's own speed so far; null while that is not known.")] int? MinutesLeft,
    [property: Description("Why it stopped and what happens next, or null. Search by meaning may still work with what was prepared before: see usable.")] string? Problem,
    [property: Description("Whether searches use meaning now.")] bool Usable)
{
    public const string Off = "off";
    public const string Starting = "starting";
    public const string Empty = "empty";
    public const string Preparing = "preparing";
    public const string Ready = "ready";
    public const string Updating = "updating";
    public const string Stopped = "stopped";

    /// <summary>A run that said nothing for this long has died, as <c>search.embedding_due</c> counts it.</summary>
    internal static readonly TimeSpan Silent = TimeSpan.FromMinutes(5);

    // Before this the speed says little.
    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(10);

    public static async Task<MeaningState> ReadAsync(NpgsqlConnection connection, Foundry foundry, TimeProvider clock)
    {
        var settings = await Settings.ReadAsync<AiSettings>(connection, AiSettings.Key);
        var usable = await EmbeddingIndex.ActiveAsync(connection) is not null;
        var run = await connection.QuerySingleOrDefaultAsync<Run>(
            """
            SELECT r.state, r.total, r.done, r.began, r.started_at AS StartedAt, r.updated_at AS UpdatedAt, r.problem, r.inputs = i.inputs AS Current
            FROM search.embedding_run r, search.embedding_inputs i
            """);
        return Of(settings.Enabled, foundry.Problem(), usable, run, clock.GetUtcNow());
    }

    internal static MeaningState Of(bool enabled, Unavailable? foundry, bool usable, Run? run, DateTimeOffset now)
    {
        if (!enabled || foundry == Unavailable.NotConnected)
        {
            return new(Off, null, null, null, false);
        }

        if (foundry is not null)
        {
            return new(Stopped, null, null, foundry.Message, false);
        }

        int? percent = run is { Total: > 0 } r && r.Done < r.Total ? (int)(100 * r.Done / r.Total) : null;
        return run switch
        {
            { State: "running" } when now - Utc(run.UpdatedAt) < Silent && (percent is not null || !usable) =>
                new(usable ? Updating : Preparing, percent ?? 0, Left(run, now), null, usable),
            { State: "stopped", Problem: { } problem } when problem != Unavailable.Off.Reason => new(Stopped, percent, null, Why(problem), usable),
            _ when usable => new(Ready, null, null, null, true),
            // It ran with what is loaded and permitted now, and found no text: the next run is due once that changes.
            { State: "done", Total: 0, Current: true } => new(Empty, null, null, null, false),
            _ => new(Starting, percent, null, null, false),
        };
    }

    private static int? Left(Run run, DateTimeOffset now)
    {
        var (elapsed, done) = (now - Utc(run.StartedAt), run.Done - run.Began);
        return done > 0 && elapsed >= Settled ? (int)Math.Max(1, Math.Ceiling(elapsed.TotalMinutes / done * (run.Total - run.Done))) : null;
    }

    private static string Why(string reason) => reason switch
    {
        "busy" => "Microsoft Foundry's limit was reached too many times in a row. Give the embeddings deployment more tokens per minute.",
        "failed" => "Microsoft Foundry did not answer as expected.",
        _ => Unavailable.All.FirstOrDefault(u => u.Reason == reason)?.Message ?? "Microsoft Foundry did not answer as expected.",
    } + string.Create(CultureInfo.InvariantCulture, $" Breaking B tries again every {Again.TotalMinutes:0} minutes.");

    /// <summary>How long after a problem the next run starts, as <c>search.embedding_due</c> counts it.</summary>
    internal static readonly TimeSpan Again = TimeSpan.FromMinutes(10);

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    internal sealed record Run(string State, long Total, long Done, long Began, DateTime StartedAt, DateTime UpdatedAt, string? Problem, bool Current);
}
