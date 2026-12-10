using System.Text.RegularExpressions;
using BreakingB.Engine;
using BreakingB.Ingestion.Reading;

namespace BreakingB.Ingestion.Documents;

/// <summary>Looks for signs of Level I content in prose (DOC-02). It cannot find a description alone, so a review comes first.</summary>
internal static partial class LevelOneScan
{
    public static bool Finds(string text)
    {
        // Numbers of laws, notices and revisions have the same shape.
        var prose = Reference().Replace(text, " ");
        return CodeShape.MayQuoteLevelOne(prose) || Mention().IsMatch(prose) || Modifier().IsMatch(prose);
    }

    [GeneratedRegex(@"\b(sections?|CR|change request( \(CR\) information\s+number:)?|transmittals?|rev\.?|FR)\s*#?[0-9]{4,5}[A-Za-z]?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Reference();

    [GeneratedRegex(@"\b(CPT|AMA|American\s+Medical\s+Association|Current\s+Procedural\s+Terminology)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Mention();

    [GeneratedRegex(@"\bmodifiers?\W{0,4}[0-9][0-9P]\b|-[0-9][0-9P]\W{1,3}modifier", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Modifier();
}
