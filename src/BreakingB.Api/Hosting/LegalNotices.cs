namespace BreakingB.Api.Hosting;

/// <summary>The repository's NOTICE and LICENSE, built into the application so the About page shows them (LIC-07).</summary>
public static class LegalNotices
{
    public static string Notice { get; } = Read("NOTICE");

    public static string License { get; } = Read("LICENSE");

    private static string Read(string name)
    {
        using var stream = typeof(LegalNotices).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"{name} is not built into the application.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
