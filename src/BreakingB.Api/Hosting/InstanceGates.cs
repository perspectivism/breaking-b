using BreakingB.Admin;
using BreakingB.Api.Endpoints;
using BreakingB.Identity;
using BreakingB.Pricing;
using Npgsql;

namespace BreakingB.Api.Hosting;

/// <summary>
/// Whether first-run setup is finished (ADM-10) and which channels serve CPT content (CPT-10), kept in memory so a
/// request reads no settings. Re-read at most every <see cref="Fresh"/>, and at once on the replica where an Admin
/// changes them; when the database cannot be read, the last known state stays, and before any read both fail closed.
/// </summary>
public sealed class InstanceGates(NpgsqlDataSource database, EntraOptions entra, TimeProvider clock) : IDisposable
{
    /// <summary>How long another replica's change can take to apply here.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _reading = new(1, 1);
    private State? _state;

    /// <summary>The state, re-read when older than <see cref="Fresh"/>; null when it has never been read.</summary>
    public async Task<State?> CurrentAsync(CancellationToken cancellationToken)
    {
        var state = Volatile.Read(ref _state);
        if (state is not null && clock.GetUtcNow() - state.ReadAt < Fresh)
        {
            return state;
        }

        await _reading.WaitAsync(cancellationToken);
        try
        {
            state = Volatile.Read(ref _state);
            if (state is null || clock.GetUtcNow() - state.ReadAt >= Fresh)
            {
                await RefreshAsync(cancellationToken);
            }
        }
        catch (Exception e) when (e is NpgsqlException or TimeoutException)
        {
            // The last known state stays until the database answers again.
        }
        finally
        {
            _reading.Release();
        }

        return Volatile.Read(ref _state);
    }

    public void Dispose() => _reading.Dispose();

    /// <summary>
    /// Whether a REST caller's channel serves Level I content (CPT-10): the web app's token, or development sign-in,
    /// by the web UI's setting, and any other client by the REST API's. Closed when unknown.
    /// </summary>
    public async Task<bool> ServesLevelOneAsync(Caller caller, CancellationToken cancellationToken)
    {
        var web = ChannelOf(caller) == Channels.Web;
        return await CurrentAsync(cancellationToken) is { } state && (web ? state.CptServing.Web : state.CptServing.Rest);
    }

    /// <summary>A REST caller's channel: the web app's token, or development sign-in, is the web app; any other client is the REST API.</summary>
    public string ChannelOf(Caller caller) =>
        !caller.IsApplication && (caller.ClientId is null || caller.ClientId == entra.Web) ? Channels.Web : Channels.Rest;

    /// <summary>Whether MCP serves Level I content (CPT-10). Closed when unknown.</summary>
    public async Task<bool> ServesLevelOneOnMcpAsync(CancellationToken cancellationToken) =>
        await CurrentAsync(cancellationToken) is { CptServing.Mcp: true };

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var setup = await Settings.ReadAsync<SetupState>(connection, SetupState.Key);
        var cpt = await CptState.ReadAsync(connection, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
        Volatile.Write(ref _state, new State(setup.Complete, cpt.Mode, cpt.Serving, clock.GetUtcNow()));
    }

    /// <summary>
    /// Answers /api/v1 and /mcp with 503 until setup is finished, except where an Admin finishes it and what the web
    /// app needs to show the wizard: who is signed in and what this build is (ADM-10).
    /// </summary>
    public static async Task RequireSetupAsync(HttpContext context, RequestDelegate next)
    {
        var path = context.Request.Path;
        var gated = (path.StartsWithSegments("/api/v1") || path.StartsWithSegments(McpHosting.Path))
            && !path.StartsWithSegments(AdminEndpoints.Path)
            && !path.StartsWithSegments("/api/v1/account");
        if (!gated || context.User.Identity?.IsAuthenticated != true)
        {
            await next(context);
            return;
        }

        var state = await context.RequestServices.GetRequiredService<InstanceGates>().CurrentAsync(context.RequestAborted);
        if (state is { SetupComplete: true })
        {
            await next(context);
            return;
        }

        await (state is null
            ? Problems.Unavailable(context, "The database is unavailable.")
            : Problems.WithRetry(
                context,
                Fresh,
                StatusCodes.Status503ServiceUnavailable,
                "/problems/setup-required",
                "Setup is not finished",
                "An Admin must finish first-run setup before Breaking B can be used.")).ExecuteAsync(context);
    }

    public sealed record State(bool SetupComplete, string CptMode, CptChannels CptServing, DateTimeOffset ReadAt);
}
