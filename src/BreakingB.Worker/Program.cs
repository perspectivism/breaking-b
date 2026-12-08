using BreakingB.Database;

// Runs one unit of the shared image by name (ARC-02).
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

switch (args)
{
    case ["migrate"]:
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Database");
        if (string.IsNullOrEmpty(connectionString))
        {
            Console.Error.WriteLine("ConnectionStrings__Database is not set.");
            return 2;
        }

        await Migrator.MigrateAsync(connectionString, TimeSpan.FromMinutes(5), stop.Token);
        return 0;
    default:
        Console.Error.WriteLine("Usage: BreakingB.Worker migrate");
        return 2;
}
