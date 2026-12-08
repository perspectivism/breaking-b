namespace BreakingB.Ingestion.Download;

/// <summary>Which addresses Breaking B may fetch (ING-02): HTTPS, the default port, a listed host.</summary>
public sealed class OfficialHosts(IEnumerable<string> hosts)
{
    private readonly HashSet<string> _hosts = new(hosts, StringComparer.OrdinalIgnoreCase);

    public bool Allows(Uri uri) =>
        uri.IsAbsoluteUri
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && uri.UserInfo.Length == 0
        && _hosts.Contains(uri.IdnHost);
}
