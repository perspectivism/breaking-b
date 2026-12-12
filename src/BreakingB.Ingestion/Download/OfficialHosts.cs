namespace BreakingB.Ingestion.Download;

/// <summary>Which addresses Breaking B may fetch (ING-02): HTTPS, the default port, a listed host.</summary>
/// <param name="acrossHosts">
/// Whether a redirect may lead to another listed host. Otherwise it stays on the host first asked, so that a dataset's
/// files come from the site it is published on, never another official one.
/// </param>
public sealed class OfficialHosts(IEnumerable<string> hosts, bool acrossHosts = false)
{
    private readonly HashSet<string> _hosts = new(hosts, StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a redirect from <paramref name="from"/> may be followed to <paramref name="to"/>.</summary>
    public bool AllowsRedirect(Uri from, Uri to) =>
        Allows(to) && (acrossHosts || from.IdnHost.Equals(to.IdnHost, StringComparison.OrdinalIgnoreCase));

    public bool Allows(Uri uri) =>
        uri.IsAbsoluteUri
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && uri.UserInfo.Length == 0
        && _hosts.Contains(uri.IdnHost);
}
