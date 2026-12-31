using BreakingB.Admin;
using BreakingB.Ai;
using Dapper;
using Npgsql;

namespace BreakingB.Api.Hosting;

/// <summary>
/// Keeps the price of each model in use, and of web searches, for the estimated cost on the AI dashboard (OBS-03, ADR
/// 0084). Read once a day, and at once for a model that has no price yet, as after an operator changes a model. A price
/// read before stays when the list cannot be read. One instance at a time does the work, under a database lock.
/// </summary>
public sealed partial class ModelPriceRefresh(
    NpgsqlDataSource database, Foundry foundry, ModelPrices prices, TimeProvider clock, ILogger<ModelPriceRefresh> logger) : BackgroundService
{
    /// <summary>How often a price is read again (design value).</summary>
    public static readonly TimeSpan Every = TimeSpan.FromDays(1);

    /// <summary>How long to wait after the list could not be read (design value).</summary>
    public static readonly TimeSpan Again = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan Look = TimeSpan.FromMinutes(1);

    /// <summary>The session lock one instance holds while it reads prices.</summary>
    public const long Lock = 0x6272_6b62_7072_6963; // "brkbpric"

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = Look;
            try
            {
                await RunAsync(stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                // Only the cost estimate depends on it, and an exception leaving a background service would stop api.
                Failed(logger, e.GetType().Name);
                wait = Again;
            }

            await Task.Delay(wait, clock, stoppingToken);
        }
    }

    /// <summary>Reads the prices that are due. False when none is, AI is off, or another instance has the lock.</summary>
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        if (!foundry.Connected || !ModelPrices.IsRegion(foundry.Region) || foundry.DeploymentType is not { } type)
        {
            return false;
        }

        var region = foundry.Region!;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        if (!(await Settings.ReadAsync<AiSettings>(connection, AiSettings.Key)).Enabled
            || !await connection.QuerySingleAsync<bool>("SELECT pg_try_advisory_lock(@Lock)", new { Lock }))
        {
            return false;
        }

        try
        {
            string[] used = [.. foundry.Models.Roles.Select(r => r.Model).Append(ModelPrices.WebSearch).Distinct(StringComparer.Ordinal)];
            var due = (await connection.QueryAsync<string>(
                """
                SELECT used.model FROM unnest(@used) AS used (model)
                WHERE NOT EXISTS (SELECT FROM ops.model_price p
                  WHERE p.model = used.model AND p.region = @region AND p.deployment_type = @type AND p.checked_at > @before)
                """,
                new { used, region, type, before = (clock.GetUtcNow() - Every).UtcDateTime })).ToList();
            if (due.Count == 0)
            {
                return false;
            }

            var meters = due.Exists(m => m != ModelPrices.WebSearch) ? await prices.ModelsAsync(region, cancellationToken) : [];
            foreach (var model in due)
            {
                if (model == ModelPrices.WebSearch)
                {
                    await KeepAsync(connection, model, "search", region, type, await prices.SearchesAsync(cancellationToken));
                    continue;
                }

                var price = ModelPrices.For(model, type, meters);
                await KeepAsync(connection, model, "input", region, type, price.Input);
                await KeepAsync(connection, model, "output", region, type, price.Output);
            }

            return true;
        }
        finally
        {
            await connection.ExecuteAsync("SELECT pg_advisory_unlock(@Lock)", new { Lock });
        }
    }

    // A meter the list no longer has leaves the price as last read, with its date, unless it was for another region or
    // deployment type.
    private Task<int> KeepAsync(NpgsqlConnection connection, string model, string kind, string region, string type, decimal? usd) =>
        connection.ExecuteAsync(
            """
            INSERT INTO ops.model_price AS p (model, kind, region, deployment_type, usd, read_at, checked_at)
            VALUES (@model, @kind, @region, @type, @usd, CASE WHEN @usd IS NOT NULL THEN @now END, @now)
            ON CONFLICT (model, kind) DO UPDATE SET region = excluded.region, deployment_type = excluded.deployment_type, checked_at = excluded.checked_at,
              usd = CASE WHEN excluded.usd IS NULL AND p.region = excluded.region AND p.deployment_type = excluded.deployment_type THEN p.usd ELSE excluded.usd END,
              read_at = CASE WHEN excluded.usd IS NULL AND p.region = excluded.region AND p.deployment_type = excluded.deployment_type THEN p.read_at ELSE excluded.read_at END
            """,
            new { model, kind, region, type, usd, now = clock.GetUtcNow().UtcDateTime });

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the prices of the AI models: {Error}. The estimated cost keeps the prices read before.")]
    private static partial void Failed(ILogger logger, string error);
}
