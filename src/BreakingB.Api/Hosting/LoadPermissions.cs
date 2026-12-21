using BreakingB.Admin;
using BreakingB.Catalog;
using BreakingB.Identity;
using Npgsql;

namespace BreakingB.Api.Hosting;

/// <summary>
/// Who may load data (ING-23, ADM-03), from the ingestion settings. Kept in memory and refreshed with the
/// snapshot, so pricing reads no settings from the database (ADR 0008).
/// </summary>
public sealed class LoadPermissions(NpgsqlDataSource database)
{
    private IngestionSettings _settings = new();

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        Volatile.Write(ref _settings, await Settings.ReadAsync<IngestionSettings>(connection, IngestionSettings.Key));
    }

    public LoadRights For(Caller caller)
    {
        var settings = Volatile.Read(ref _settings);
        return caller.IsAdmin ? LoadRights.Admin
            : caller.IsApplication ? new LoadRights(false, caller.Roles.Contains(Roles.ApiClient) && settings.LoadingApplications.Contains(caller.Id, StringComparer.OrdinalIgnoreCase), settings.UserLoadYearsBack)
            : new LoadRights(false, caller.Roles.Contains(Roles.User) && settings.UserLoads, settings.UserLoadYearsBack);
    }
}
