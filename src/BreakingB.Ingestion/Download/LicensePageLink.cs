namespace BreakingB.Ingestion.Download;

/// <summary>CMS links some files through a license page that names the file in its query (ING-21).</summary>
public static class LicensePageLink
{
    private const string Host = "www.cms.gov";
    private const string Placeholder = "<path>";

    /// <summary>
    /// The file's own address, or null unless the link matches the pattern (such as
    /// <c>/license/ama?file=&lt;path&gt;</c>) and names a path where CMS keeps files: under <c>/files/</c>, or a
    /// <c>downloads</c> folder under <c>/medicare/</c>, where the older ones still are.
    /// </summary>
    public static Uri? Resolve(string pattern, Uri link)
    {
        if (!pattern.EndsWith(Placeholder, StringComparison.Ordinal))
        {
            throw new ArgumentException($"The pattern must end with {Placeholder}.", nameof(pattern));
        }

        var prefix = pattern[..^Placeholder.Length];
        if (!link.IsAbsoluteUri || link.Scheme != Uri.UriSchemeHttps || !link.IsDefaultPort || link.UserInfo.Length > 0
            || !link.IdnHost.Equals(Host, StringComparison.OrdinalIgnoreCase)
            || !link.PathAndQuery.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var path = Uri.UnescapeDataString(link.PathAndQuery[prefix.Length..]);

        // A leftover escape, parameter or control character is not a plain path. "//" and "\" could name a host.
        if (!(path.StartsWith("/files/", StringComparison.Ordinal)
                || (path.StartsWith("/medicare/", StringComparison.OrdinalIgnoreCase) && path.Contains("/downloads/", StringComparison.OrdinalIgnoreCase)))
            || path.Contains("//", StringComparison.Ordinal)
            || path.AsSpan().IndexOfAny("\\%?#&") >= 0
            || path.Any(char.IsControl)
            || path.Split('/').Any(segment => segment is "." or ".."))
        {
            return null;
        }

        return new UriBuilder(Uri.UriSchemeHttps, Host) { Path = path }.Uri;
    }

    /// <summary>The license page of the pattern for a file linked directly, which CMS shows for any file's path.</summary>
    public static Uri? For(string pattern, Uri file)
    {
        var page = new Uri($"https://{Host}{pattern[..^Placeholder.Length]}{file.AbsolutePath}");
        return Resolve(pattern, page) == file ? page : null;
    }
}
