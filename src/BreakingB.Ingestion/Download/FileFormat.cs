namespace BreakingB.Ingestion.Download;

/// <summary>What a source definition expects a download to be (ING-21).</summary>
public sealed record ExpectedFile(FileFormat Format, long MinimumBytes, long MaximumBytes);

public enum FileFormat
{
    Csv,
    Html,
    Pdf,
    Text,
    Xlsx,
    Zip,
}

public static class FileFormats
{
    /// <summary>The bytes <see cref="Mismatch"/> needs from the start of the file.</summary>
    public const int HeadLength = 512;

    /// <summary>Why a response is not the expected file, or null when it is plausible.</summary>
    public static string? Mismatch(FileFormat format, string? mediaType, ReadOnlySpan<byte> head)
    {
        if (format == FileFormat.Html)
        {
            return mediaType is "text/html" && LooksLikeHtml(head) ? null : "the content is not a web page";
        }

        // A license or error page served with status 200 is the usual impostor.
        if (mediaType is "text/html" or "application/xhtml+xml" || LooksLikeHtml(head))
        {
            return "a web page was returned instead of the file";
        }

        var signature = format switch
        {
            FileFormat.Pdf => head.StartsWith("%PDF-"u8),
            FileFormat.Xlsx or FileFormat.Zip => head.StartsWith("PK\u0003\u0004"u8),
            _ => !head.Contains((byte)0),
        };
        if (!signature)
        {
            return $"the content is not {format}";
        }

        // Servers name types loosely, so only a type that contradicts the format counts.
        var contradicts = format is FileFormat.Csv or FileFormat.Text
            ? mediaType is "application/pdf" or "application/zip" || IsImage(mediaType)
            : mediaType?.StartsWith("text/", StringComparison.Ordinal) == true || IsImage(mediaType);
        return contradicts ? $"the server calls the content {mediaType}" : null;
    }

    private static bool IsImage(string? mediaType) => mediaType?.StartsWith("image/", StringComparison.Ordinal) == true;

    private static bool LooksLikeHtml(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith("﻿"u8))
        {
            head = head["﻿"u8.Length..];
        }

        var text = System.Text.Encoding.Latin1.GetString(head).TrimStart();
        return text.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("<html", StringComparison.OrdinalIgnoreCase);
    }
}
