using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace BreakingB.Api.Tests;

/// <summary>The API with <see cref="RecordedFoundry"/> as its Foundry, so AI endpoints answer with synthetic replies (AI-09).</summary>
public sealed class FoundryApiFactory : ApiFactory
{
    public RecordedFoundry Foundry { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services => services.AddSingleton(Foundry.Connect()));
    }
}
