using System.Globalization;
using System.Net;
using System.Text;
using BreakingB.Admin;
using BreakingB.Ai;
using BreakingB.Api.Hosting;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BreakingB.Api.Tests;

/// <summary>
/// What the models in use cost (OBS-03, ADR 0084). The meters are Microsoft's, from https://prices.azure.com/api/retail/prices
/// for Foundry models in East US 2 and for Web IQ, retrieved 2026-12-31.
/// </summary>
public sealed class ModelPriceTests(AdminTests.Factory api) : IClassFixture<AdminTests.Factory>
{
    private const string Meters = """
        5.4 mini Inp Dz|1M|0.825
        5.4 mini Opt Dz|1M|4.95
        5.4 mini Inp Gl|1M|0.75
        5.4 mini Opt Gl|1M|4.5
        5.4 mini cd Inp Dz|1M|0.0825
        5.4 mini pp Inp Dz|1M|1.65
        5.4 mini Batch Inp Dz|1M|0.4125
        5.4 inp Dz|1M|2.75
        5.4 opt Dz|1M|16.5
        6-luna ShortCo Inp Std DZ|1M|0.11
        6-luna ShortCo Opt Std DZ|1M|0.55
        6-luna LongCo Inp Std DZ|1M|0.22
        6-luna ShortCo Cd Wr Std DZ|1M|0.1375
        6-sol ShortCo Inp Std DZ|1M|2.2
        6-sol ShortCo Opt Std DZ|1M|11
        61 terra ShortCo Inp Std DZ|1M|1.1
        61 terra ShortCo Opt std Gl|1M|5
        61 terra ShortCo Opt Std DZ|1M|5.5
        6.1-sol ShortCo Inp Std DZ|1M|2.2
        text embedding 3 small DZ|1K|0.000022
        text-embedding-3-small-glbl|1K|0.00002
        text-embedding-3-small-regional|1K|0.000022
        """;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static IReadOnlyList<PriceMeter> All =>
        [.. Meters.Split('\n').Select(l => l.Trim().Split('|')).Select(p => new PriceMeter(p[0], p[1], decimal.Parse(p[2], CultureInfo.InvariantCulture)))];

    [Theory]
    [Trait("Req", "OBS-03")]
    [InlineData("gpt-5.4-mini", "DataZoneStandard", "0.825", "4.95")]
    [InlineData("gpt-5.4-mini", "GlobalStandard", "0.75", "4.5")]
    [InlineData("gpt-5.4", "DataZoneStandard", "2.75", "16.5")]
    [InlineData("gpt-6-luna", "DataZoneStandard", "0.11", "0.55")]
    [InlineData("gpt-6-sol", "DataZoneStandard", "2.2", "11")]
    [InlineData("gpt-6.1-terra", "DataZoneStandard", "1.1", "5.5")]
    [InlineData("text-embedding-3-small", "DataZoneStandard", "0.022", null)]
    [InlineData("text-embedding-3-small", "Standard", "0.022", null)]
    [InlineData("gpt-5.4-mini", "ProvisionedManaged", null, null)]
    [InlineData("gpt-5.4-nano", "DataZoneStandard", null, null)]
    [InlineData("my-own-model", "DataZoneStandard", null, null)]
    public void A_model_costs_what_its_own_meter_says_never_a_cached_batch_priority_or_long_context_one(string model, string type, string? input, string? output)
    {
        static decimal? Of(string? text) => text is null ? null : decimal.Parse(text, CultureInfo.InvariantCulture);
        Assert.Equal(new TokenPrice(Of(input), Of(output)), ModelPrices.For(model, type, All));
    }

    [Fact]
    [Trait("Req", "OBS-03")]
    public void Two_meters_that_disagree_give_no_price()
    {
        Assert.Null(ModelPrices.For("gpt-5.4", "DataZoneStandard", [.. All, new("5.4 Inp Dz", "1M", 3)]).Input);
        Assert.Equal(2.75m, ModelPrices.For("gpt-5.4", "DataZoneStandard", [.. All, new("5.4 Inp Dz", "1M", 2.75m)]).Input);
    }

    [Fact]
    [Trait("Req", "OBS-03")]
    public async Task Prices_follow_the_model_in_use_are_read_daily_and_stay_when_the_list_cannot_be_read()
    {
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Cancel))
        {
            await connection.ExecuteAsync("DELETE FROM ops.model_price");
            await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings { Enabled = true }, "admin");
        }

        var clock = new RoleDirectoryTests.Clock();
        using var list = new PriceList();
        using var client = ModelPrices.CreateClient(list);
        Assert.True(await RunAsync("gpt-5.4-mini"));
        Assert.Equal(["gpt-5.4-mini input 0.825", "gpt-5.4-mini output 4.95", "gpt-6-sol input 2.2", "gpt-6-sol output 11", "text-embedding-3-small input 0.022", "web search search 7"], await PricesAsync());

        // Only the service, the region and the position are sent.
        Assert.All(list.Asked, a => Assert.Matches(
            @"^\?\$filter=serviceName eq '(Foundry Models' and armRegionName eq 'eastus2' and priceType eq 'Consumption'|MS Bing Services' and productName eq 'Microsoft Web IQ' and skuName eq 'Web')&\$skip=\d+$", a));
        Assert.Equal(3, list.Asked.Count);

        // Not again until a day has passed.
        Assert.False(await RunAsync("gpt-5.4-mini"));
        Assert.Equal(3, list.Asked.Count);

        // Another model has its price at once, and the one used before keeps its own.
        Assert.True(await RunAsync("gpt-6-luna"));
        Assert.Contains("gpt-6-luna output 0.55", await PricesAsync());
        Assert.Contains("gpt-5.4-mini output 4.95", await PricesAsync());

        var gauges = await api.Services.GetServices<IHostedService>().OfType<OperationsGauges>().Single().ReadAsync(Cancel);
        var price = Assert.Single(gauges.AiPrices, m => m.Tags.ToArray().Contains(new("model", "gpt-6-luna")) && m.Tags.ToArray().Contains(new("type", "output")));
        Assert.Equal(0.55, price.Value);
        var read = Assert.Single(gauges.AiPricesRead, m => m.Tags.ToArray().Contains(new("model", "gpt-6-luna")) && m.Tags.ToArray().Contains(new("type", "output")));
        Assert.Equal(clock.GetUtcNow().ToUnixTimeSeconds(), read.Value);

        // A list that fails, or that no longer names the model, changes no price.
        clock.Advance(TimeSpan.FromDays(1));
        list.Down = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync("gpt-6-luna"));
        list.Down = false;
        list.Meters = [];
        Assert.True(await RunAsync("gpt-6-luna"));
        Assert.Contains("gpt-6-luna output 0.55", await PricesAsync());

        // Another region's price is another price.
        Assert.True(await RunAsync("gpt-6-luna", region: "westus3"));
        Assert.DoesNotContain("gpt-6-luna output 0.55", await PricesAsync());

        // Nothing is asked without a region, or while AI is off.
        clock.Advance(TimeSpan.FromDays(1));
        var asked = list.Asked.Count;
        Assert.False(await RunAsync("gpt-6-luna", region: null));
        await using (var connection = await api.Database.Source.OpenConnectionAsync(Cancel))
        {
            await Settings.SaveAsync(connection, AiSettings.Key, new AiSettings(), "admin");
        }

        Assert.False(await RunAsync("gpt-6-luna"));
        Assert.Equal(asked, list.Asked.Count);

        async Task<bool> RunAsync(string explanations, string? region = "eastus2")
        {
            var settings = new Dictionary<string, string?>
            {
                ["Foundry:DeploymentType"] = "DataZoneStandard",
                ["Foundry:Endpoint"] = "https://synthetic-foundry.example.com/",
                ["Foundry:Region"] = region,
                ["Foundry:Roles:embeddings:Model"] = "text-embedding-3-small",
                ["Foundry:Roles:explanations:Model"] = explanations,
                ["Foundry:Roles:proposals:Model"] = "gpt-6-sol",
            };
            using var refresh = new ModelPriceRefresh(
                api.Database.Source, Foundry.From(settings.GetValueOrDefault), new ModelPrices(client), clock, NullLogger<ModelPriceRefresh>.Instance);
            return await refresh.RunAsync(Cancel);
        }
    }

    private async Task<IReadOnlyList<string>> PricesAsync()
    {
        await using var connection = await api.Database.Source.OpenConnectionAsync(Cancel);
        return [.. await connection.QueryAsync<string>("SELECT model || ' ' || kind || ' ' || trim_scale(usd) FROM ops.model_price WHERE usd IS NOT NULL ORDER BY model COLLATE \"C\", kind")];
    }

    /// <summary>The price list, in pages of 20 meters.</summary>
    private sealed class PriceList : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        public bool Down { get; set; }

        public IReadOnlyList<PriceMeter> Meters { get; set; } = All;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            Asked.Add(query);
            Assert.Equal("prices.azure.com", request.RequestUri.Host);
            if (Down)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }

            const int Page = 20;
            var skip = int.Parse(query[(query.LastIndexOf('=') + 1)..], CultureInfo.InvariantCulture);
            var meters = query.Contains("Web IQ", StringComparison.Ordinal) ? [new PriceMeter("Web", "1K", 7)] : Meters;
            var items = meters.Skip(skip).Take(Page).Select(m => string.Create(
                CultureInfo.InvariantCulture, $$"""{"currencyCode":"USD","skuName":"{{m.Sku}}","unitOfMeasure":"{{m.Unit}}","retailPrice":{{m.Usd}}}"""));
            var next = skip + Page < meters.Count ? "\"https://elsewhere.example.com/next\"" : "null";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"Items":[{{string.Join(',', items)}}],"NextPageLink":{{next}}}""", Encoding.UTF8, "application/json"),
            });
        }
    }
}
