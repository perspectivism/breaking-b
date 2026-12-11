using BreakingB.Admin;

namespace BreakingB.Ingestion.Releases;

/// <summary>A dataset's check failed. Its message names only the dataset; the cause may quote a file, so it is never logged.</summary>
public sealed class DatasetCheckException(string dataset, Exception inner) : OwnMessageException($"Checking {dataset} failed:", inner)
{
    public string Dataset { get; } = dataset;
}
