using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace BreakingB.Api.Tests;

/// <summary>
/// The API with <see cref="RecordedFoundry"/> as its Foundry, so AI endpoints answer with synthetic replies (AI-09), and
/// <see cref="FakeWeb"/> as the web that web lookup fetches pages from.
/// </summary>
public sealed class FoundryApiFactory(string token = "synthetic-token", string? runtimeObjectId = null) : ApiFactory
{
    public RecordedFoundry Foundry { get; } = new();

    public FakeWeb Web { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(Foundry.Connect(token: token, runtimeObjectId: runtimeObjectId));
            services.AddSingleton(sp => new BreakingB.Ai.Gate(
                sp.GetRequiredService<Npgsql.NpgsqlDataSource>(), sp.GetRequiredService<BreakingB.Ai.Foundry>(), sp.GetRequiredService<TimeProvider>())
            { Backoff = TimeSpan.Zero });
            services.AddSingleton(sp => new BreakingB.Ai.PageFetcher(new HttpClient(Web), sp.GetRequiredService<TimeProvider>()));
        });
    }
}
