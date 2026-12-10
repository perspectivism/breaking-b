using System.Buffers.Text;
using System.Text;
using BreakingB.Admin;
using BreakingB.Ai;
using Dapper;
using Xunit;
using static BreakingB.Api.Tests.TestWorld;

namespace BreakingB.Api.Tests;

/// <summary>
/// The operator's connection check (AI-10 step 7, AI-11) and first-install usage limits (ADM-11), on synthetic model
/// replies from <see cref="RecordedFoundry"/>. Object IDs are SYNTHETIC.
/// </summary>
public sealed class ConnectionCheckTests : IAsyncLifetime
{
    private const string Runtime = "00000000-0000-0000-0000-00000000000b";
    private const string Provisioner = "00000000-0000-0000-0000-00000000000a";

    private readonly FoundryApiFactory _api = new();

    public async ValueTask InitializeAsync() => await _api.InitializeAsync();

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    private RecordedFoundry Foundry => _api.Foundry;

    /// <summary>An unsigned token whose payload names <paramref name="objectId"/>, as Microsoft Entra ID access tokens do.</summary>
    private static string Token(string objectId) =>
        $"{Base64Url.EncodeToString("{\"alg\":\"none\"}"u8)}.{Base64Url.EncodeToString(Encoding.UTF8.GetBytes($"{{\"oid\":\"{objectId}\"}}"))}.";

    private async Task<ConnectionReport> CheckAsync(Foundry foundry) =>
        await new ConnectionCheck(new Gate(_api.Database.Source, foundry, TimeProvider.System), foundry).RunAsync(Http.Cancel);

    [Fact]
    public async Task Each_role_is_checked_as_the_runtime_identity_while_AI_is_still_off_with_one_fixed_sentence()
    {
        Foundry.Embedded(ConnectionCheck.Text).Answer(new { ok = true }).Answer(new { ok = true });

        var report = await CheckAsync(Foundry.Connect(token: Token(Runtime), runtimeObjectId: Runtime.ToUpperInvariant()));

        Assert.True(report.Available);
        Assert.Equal(Runtime, report.ObjectId);
        Assert.Equal(["embeddings", "explanations", "proposals"], report.Roles.Select(r => r.Role));
        Assert.All(report.Roles, r => Assert.Null(r.Problem));
        Assert.Equal(3, Foundry.Requests.Count);
        Assert.All(Foundry.Requests, r => Assert.Contains(ConnectionCheck.Text, r.Body, StringComparison.Ordinal));
        await using var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel);
        Assert.Equal(3, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.ai_usage WHERE feature = 'check' AND outcome = 'ok'"));
    }

    [Fact]
    public async Task Features_stay_off_while_AI_is_off_even_though_the_check_runs()
    {
        var foundry = Foundry.Connect();
        var outcome = await new Gate(_api.Database.Source, foundry, TimeProvider.System).AskAsync(
            new AiRequest("synthetic", ModelRoles.Explanations, "synthetic-1", "Synthetic.", [new AiPart("check", ConnectionCheck.Text)]), Http.Cancel);

        Assert.Equal(Unavailable.Off, outcome.Problem);
        Assert.Empty(Foundry.Requests);
    }

    [Fact]
    public async Task A_deployment_that_cannot_perform_its_role_is_named_with_the_reason()
    {
        Foundry.Embedded(ConnectionCheck.Text).Answer(new { ok = true }).Answer("Yes, it works.");

        var report = await CheckAsync(Foundry.Connect(token: Token(Runtime), runtimeObjectId: Runtime));

        Assert.False(report.Available);
        var proposals = Assert.Single(report.Roles, r => r.Problem is not null);
        Assert.Equal(ModelRoles.Proposals, proposals.Role);
        Assert.Equal("It did not return structured output that follows the schema.", proposals.Problem);
    }

    [Fact]
    public async Task An_account_other_than_the_runtime_identity_is_reported_and_the_check_fails()
    {
        Foundry.Embedded(ConnectionCheck.Text).Answer(new { ok = true }).Answer(new { ok = true });

        var report = await CheckAsync(Foundry.Connect(token: Token(Provisioner), runtimeObjectId: Runtime));

        Assert.False(report.Available);
        Assert.Equal(Provisioner, report.ObjectId);
        Assert.Contains($"not the runtime identity {Runtime}", report.IdentityProblem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Signed_out_stops_the_check_before_anything_is_sent()
    {
        var report = await CheckAsync(Foundry.Connect(signedIn: false));

        Assert.Equal(Unavailable.SignedOut, report.Problem);
        Assert.False(report.Available);
        Assert.Empty(Foundry.Requests);
    }

    [Theory]
    [InlineData("synthetic-token")]
    [InlineData("a.not-base64!.c")]
    [InlineData("a.WzFd.c")]
    public void A_token_that_is_not_a_readable_JSON_Web_Token_gives_no_object_ID(string token) =>
        Assert.Null(BreakingB.Ai.Foundry.Claim(token, "oid"));

    [Fact]
    public async Task First_install_limits_are_saved_once_and_an_Admins_settings_are_kept()
    {
        var (limits, problem) = AiSettings.Limits("""{"dailyRequests": 50, "maxOutputTokens": 800}""");
        Assert.Null(problem);
        await using var connection = await _api.Database.Source.OpenConnectionAsync(Http.Cancel);

        Assert.True(await Settings.SaveIfAbsentAsync(connection, AiSettings.Key, limits!, "setup script"));
        var saved = await Settings.ReadAsync<AiSettings>(connection, AiSettings.Key);
        Assert.Equal((50, 800, false, 20), (saved.DailyRequests, saved.MaxOutputTokens, saved.Enabled, saved.BatchRequests));
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM ops.audit_entry WHERE subject = 'ai' AND actor = 'setup script'"));

        await Settings.SaveAsync(connection, AiSettings.Key, saved with { Enabled = true, DailyRequests = 70 }, "test-admin");
        Assert.False(await Settings.SaveIfAbsentAsync(connection, AiSettings.Key, limits!, "setup script"));
        Assert.Equal(70, (await Settings.ReadAsync<AiSettings>(connection, AiSettings.Key)).DailyRequests);
    }

    [Theory]
    [InlineData("""{"enabled": true}""", "Only usage limits")]
    [InlineData("""{"lookupApplications": ["00000000-0000-0000-0000-000000000001"]}""", "Only usage limits")]
    [InlineData("""{"dailyRequest": 50}""", "not a JSON object of known limits")]
    [InlineData("""{"batchRequests": 600}""", "from 1 to 500")]
    public void Limits_never_turn_AI_on_and_are_checked_like_the_Settings_screen(string json, string problem) =>
        Assert.Contains(problem, AiSettings.Limits(json).Problem, StringComparison.Ordinal);
}
