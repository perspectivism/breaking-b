using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BreakingB.Ai;

/// <summary>One meter of Microsoft's price list: its short name, its unit and its price in US dollars.</summary>
public sealed record PriceMeter(string Sku, string Unit, decimal Usd);

/// <summary>What a model costs, in US dollars per million tokens. Null where the list has no single price.</summary>
public sealed record TokenPrice(decimal? Input, decimal? Output);

/// <summary>
/// Reads what the models in use cost from the Azure Retail Prices service, which is public and needs no sign-in (OBS-03,
/// ADR 0084). Only the region is sent. The list names its meters in shorthand, such as "5.4 mini Inp Dz", so a meter
/// counts only when every word of its name is understood: anything else could be a cached, batch or long-context price.
/// </summary>
public sealed partial class ModelPrices(HttpClient http)
{
    /// <summary>The model name a web search is counted and priced under.</summary>
    public const string WebSearch = "web search";

    private const string Address = "https://prices.azure.com/api/retail/prices";
    private const int MostPages = 20;

    /// <summary>The deployment types billed by the token, by the words the price list has for each.</summary>
    private static readonly Dictionary<string, string> Types = new(StringComparer.Ordinal)
    {
        ["datazone"] = "DataZoneStandard",
        ["dz"] = "DataZoneStandard",
        ["dzone"] = "DataZoneStandard",
        ["gl"] = "GlobalStandard",
        ["glbl"] = "GlobalStandard",
        ["global"] = "GlobalStandard",
        ["regional"] = "Standard",
        ["regnl"] = "Standard",
        ["rgnl"] = "Standard",
    };

    private static readonly Dictionary<string, bool> Outputs = new(StringComparer.Ordinal)
    {
        ["in"] = false,
        ["inp"] = false,
        ["inpt"] = false,
        ["input"] = false,
        ["opt"] = true,
        ["out"] = true,
        ["outp"] = true,
        ["output"] = true,
        ["outpt"] = true,
    };

    /// <summary>Words that say nothing the price depends on: "shortco" is the ordinary context length, "std" ordinary priority.</summary>
    private static readonly HashSet<string> Plain = new(StringComparer.Ordinal) { "gpt", "shco", "shortco", "std", "text", "tokens" };

    /// <summary>A client for the price list: no redirects, no cookies and a bounded answer.</summary>
    public static HttpClient CreateClient(HttpMessageHandler? handler = null)
    {
        var client = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(20) })
        {
            Timeout = TimeSpan.FromSeconds(60),
            MaxResponseContentBufferSize = 8 << 20,
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", PageFetcher.UserAgent);
        return client;
    }

    /// <summary>Whether the price list can be asked about a region: its short name, such as eastus2.</summary>
    public static bool IsRegion(string? region) => region is not null && RegionName().IsMatch(region);

    /// <summary>Every meter for Foundry models in a region.</summary>
    public Task<IReadOnlyList<PriceMeter>> ModelsAsync(string region, CancellationToken cancellationToken) =>
        IsRegion(region)
            ? ReadAsync($"serviceName eq 'Foundry Models' and armRegionName eq '{region}' and priceType eq 'Consumption'", cancellationToken)
            : throw new ArgumentException("Not the short name of an Azure region.", nameof(region));

    /// <summary>What 1,000 web searches cost, or null when the list has no single price.</summary>
    public async Task<decimal?> SearchesAsync(CancellationToken cancellationToken) =>
        Single((await ReadAsync("serviceName eq 'MS Bing Services' and productName eq 'Microsoft Web IQ' and skuName eq 'Web'", cancellationToken))
            .Where(m => m.Unit == "1K").Select(m => m.Usd));

    /// <summary>What a model costs in the deployment type it runs in, from a region's meters.</summary>
    public static TokenPrice For(string model, string deploymentType, IEnumerable<PriceMeter> meters)
    {
        var wanted = Name(Words(model).Where(w => !Plain.Contains(w)));
        var found = meters.Select(Read).Where(r => r is not null && r.Model == wanted && r.Type == deploymentType).ToList();
        return new(Single(found.Where(r => !r!.Output).Select(r => r!.Usd)), Single(found.Where(r => r!.Output).Select(r => r!.Usd)));
    }

    private sealed record Meter(string Model, string Type, bool Output, decimal Usd);

    /// <summary>What a meter is for, or null when it isn't a price of tokens in a known deployment type.</summary>
    private static Meter? Read(PriceMeter meter)
    {
        string? type = null;
        bool? output = null;
        var model = new List<string>();
        foreach (var word in Words(meter.Sku))
        {
            if (Types.TryGetValue(word, out var t))
            {
                if (type is not null)
                {
                    return null;
                }

                type = t;
            }
            else if (Outputs.TryGetValue(word, out var o))
            {
                if (output is not null)
                {
                    return null;
                }

                output = o;
            }
            else if (!Plain.Contains(word))
            {
                // Any other word stays in the name, so "5.4 mini cd inp Dz" is no price of gpt-5.4-mini.
                model.Add(word);
            }
        }

        decimal? million = meter.Unit switch { "1M" => meter.Usd, "1K" => meter.Usd * 1000, _ => null };
        // An embedding model's meter names no direction: it has input only.
        return type is not null && million is { } usd ? new Meter(Name(model), type, output ?? false, usd) : null;
    }

    private static string[] Words(string name) =>
        name.ToLowerInvariant().Replace("data zone", "dz", StringComparison.Ordinal).Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries);

    // The list writes version 6.1 as "6.1" and as "61".
    private static string Name(IEnumerable<string> words) => string.Join(' ', words).Replace(".", string.Empty, StringComparison.Ordinal);

    // Two meters that disagree are no price: guessing which applies could be wrong by any factor.
    private static decimal? Single(IEnumerable<decimal> prices) => prices.Distinct().Take(2).ToList() is [var one] ? one : null;

    private async Task<IReadOnlyList<PriceMeter>> ReadAsync(string filter, CancellationToken cancellationToken)
    {
        var meters = new List<PriceMeter>();
        for (var page = 0; page < MostPages; page++)
        {
            // The next page is asked for by position, never by the address the answer gives.
            var address = $"{Address}?$filter={Uri.EscapeDataString(filter)}&$skip={meters.Count.ToString(CultureInfo.InvariantCulture)}";
            using var response = await http.GetAsync(new Uri(address), cancellationToken);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
            var items = document.RootElement.GetProperty("Items");
            foreach (var item in items.EnumerateArray())
            {
                meters.Add(item.GetProperty("currencyCode").GetString() == "USD"
                    ? new(item.GetProperty("skuName").GetString() ?? string.Empty, item.GetProperty("unitOfMeasure").GetString() ?? string.Empty, item.GetProperty("retailPrice").GetDecimal())
                    : throw new JsonException("The price list answered in another currency."));
            }

            if (items.GetArrayLength() == 0 || !document.RootElement.TryGetProperty("NextPageLink", out var next) || next.ValueKind != JsonValueKind.String || next.GetString() is not { Length: > 0 })
            {
                return meters;
            }
        }

        throw new JsonException("The price list has more pages than expected.");
    }

    [GeneratedRegex("^[a-z][a-z0-9]{2,39}$")]
    private static partial Regex RegionName();
}
