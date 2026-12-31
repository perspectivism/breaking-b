using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace BreakingB.Api.Hosting;

/// <summary>
/// The OpenAPI contract as JSON (API-02), built at the first request for it and kept: it describes the code, so it is the
/// same for as long as the process runs, and building it takes far longer than sending it.
/// </summary>
public sealed class ContractDocument([FromKeyedServices(ContractDocument.Version)] IOpenApiDocumentProvider provider)
{
    public const string Version = "v1";
    public const string Path = $"/openapi/{Version}.json";

    private readonly Lock _gate = new();
    private Task<byte[]>? _json;

    /// <summary>Requests at the same time wait for one build; one that failed is tried again.</summary>
    public Task<byte[]> ReadAsync()
    {
        lock (_gate)
        {
            return _json is null or { IsFaulted: true } ? _json = BuildAsync() : _json;
        }
    }

    private async Task<byte[]> BuildAsync()
    {
        var document = await provider.GetOpenApiDocumentAsync(CancellationToken.None);
        using var json = new MemoryStream();
        await document.SerializeAsJsonAsync(json, OpenApiSpecVersion.OpenApi3_1, CancellationToken.None);
        return json.ToArray();
    }
}
