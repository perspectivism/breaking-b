using BreakingB.Admin;
using BreakingB.Ai;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>Model roles and statuses (AI-11, AI-12), the local sign-in's files (ADR 0029) and the usage limits (ADM-11).</summary>
public sealed class AiConfigurationTests
{
    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => KeyValuePair.Create(v.Key, (string?)v.Value))).Build();

    [Fact]
    public void Each_role_runs_its_committed_default_until_overridden()
    {
        var models = ModelSet.From(Configuration());

        Assert.Equal(ModelRoles.All, models.Roles.Select(r => r.Role));
        Assert.All(models.Roles, r => Assert.Equal(ModelStatus.Provisional, r.Status));
        Assert.All(models.Roles, r => Assert.Equal(r.Model, r.Deployment));
        Assert.Equal(1536, models[ModelRoles.Embeddings].Dimensions);
    }

    [Fact]
    public void Another_model_is_only_compatible_while_a_renamed_deployment_of_the_default_keeps_its_status()
    {
        var models = ModelSet.From(Configuration(
            ("Foundry:Roles:explanations:Model", "synthetic-model"),
            ("Foundry:Roles:embeddings:Model", "synthetic-embedding"),
            ("Foundry:Roles:embeddings:Dimensions", "3072"),
            ("Foundry:Roles:proposals:Deployment", "my-proposals")));

        Assert.Equal(("synthetic-model", ModelStatus.Compatible), (models[ModelRoles.Explanations].Deployment, models[ModelRoles.Explanations].Status));
        Assert.Equal(3072, models[ModelRoles.Embeddings].Dimensions);

        // Tokens are counted, and priced, by the model behind a deployment.
        Assert.Equal(models[ModelRoles.Proposals].Model, models.ModelOf("my-proposals"));
        Assert.Equal("replaced-deployment", models.ModelOf("replaced-deployment"));
        Assert.Equal(("my-proposals", ModelStatus.Provisional), (models[ModelRoles.Proposals].Deployment, models[ModelRoles.Proposals].Status));
    }

    [Fact]
    public void The_connection_takes_one_named_credential_and_an_https_endpoint()
    {
        Assert.Throws<InvalidOperationException>(() => Foundry.From(Configuration(("Foundry:Credential", "AzureCli"))));
        Assert.Throws<InvalidOperationException>(() => Foundry.From(Configuration(("Foundry:Endpoint", "http://synthetic-foundry.example.com/"))));
        Assert.Null(Foundry.SignIn(Configuration(("Foundry:Credential", Foundry.WorkloadIdentity), ("Foundry:SignIn:Directory", "/tmp"))));
    }

    [Fact]
    public async Task Without_a_sign_in_there_is_no_credential_and_signing_out_removes_only_the_sign_in()
    {
        var directory = Directory.CreateTempSubdirectory("breakingb-sign-in-").FullName;
        try
        {
            var signIn = new LocalSignIn(directory);
            Assert.Null(signIn.Credential());

            var cache = Path.Combine(directory, "token-cache.bin");
            await LocalSignIn.FileTokenCache.SaveAsync(cache, new byte[] { 1, 2, 3 });
            await LocalSignIn.FileTokenCache.SaveAsync(cache, new byte[] { 4, 5 });
            await File.WriteAllTextAsync(Path.Combine(directory, "other.txt"), "kept", TestContext.Current.CancellationToken);

            Assert.Equal([4, 5], await File.ReadAllBytesAsync(cache, TestContext.Current.CancellationToken));
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(cache));
            }

            Assert.Equal(["other.txt", "token-cache.bin"], Directory.GetFiles(directory).Select(Path.GetFileName).Order());

            signIn.SignOut();

            Assert.Equal(["other.txt"], Directory.GetFiles(directory).Select(Path.GetFileName));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Usage_limits_ship_finite_and_refuse_values_out_of_range()
    {
        var defaults = new AiSettings();
        Assert.Equal((16_000, 1000, 20, 300, 60, 900), (defaults.MaxOutputTokens, defaults.DailyAnswers, defaults.BatchRequests, defaults.DailyRequests, defaults.BatchSearches, defaults.DailySearches));
        Assert.Null(defaults.Problem());

        Assert.NotNull((defaults with { MaxOutputTokens = 99 }).Problem());
        Assert.NotNull((defaults with { DailyAnswers = 0 }).Problem());
        Assert.NotNull((defaults with { BatchRequests = 0 }).Problem());
        Assert.NotNull((defaults with { DailyRequests = 100_001 }).Problem());
        Assert.NotNull((defaults with { DailySearches = 0 }).Problem());
        Assert.NotNull((defaults with { BatchRequests = 301 }).Problem());
    }
}
