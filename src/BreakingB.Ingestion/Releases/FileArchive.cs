namespace BreakingB.Ingestion.Releases;

/// <summary>The original files, each under its own checksum (ING-02).</summary>
public sealed class FileArchive(string directory)
{
    /// <summary>Saves the content unless it is already there.</summary>
    public async Task SaveAsync(string sha256, Stream content, CancellationToken cancellationToken)
    {
        var path = PathOf(sha256);
        if (File.Exists(path))
        {
            return;
        }

        // Renamed into place when whole, so an interrupted copy is never mistaken for the file.
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Guid.NewGuid():N}";
        try
        {
            await using (var file = File.Create(temporary))
            {
                await content.CopyToAsync(file, cancellationToken);
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public bool Has(string sha256) => File.Exists(PathOf(sha256));

    /// <summary>Deletes the file; whether it was there.</summary>
    public bool Delete(string sha256)
    {
        var path = PathOf(sha256);
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    public Stream Open(string sha256) => File.OpenRead(PathOf(sha256));

    private string PathOf(string sha256) =>
        sha256.Length == 64 && sha256.All(char.IsAsciiHexDigitLower)
            ? Path.Combine(directory, sha256[..2], sha256)
            : throw new ArgumentException("Not a checksum.", nameof(sha256));
}
