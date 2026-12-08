namespace BreakingB.Ingestion.Tests;

internal static class Repository
{
    public static string Root { get; } = Find();

    public static string Source(string dataset) => File.ReadAllText(Path.Combine(Root, "data", "sources", dataset + ".yaml"));

    private static string Find()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "BreakingB.slnx")))
        {
            directory = directory.Parent!;
        }

        return directory.FullName;
    }
}
