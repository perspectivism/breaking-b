namespace BreakingB.Engine;

/// <summary>
/// HCPCS code and modifier shapes. Level I is licensed, so without a license only what is surely Level II is kept;
/// nothing is kept for not looking like Level I (CPT-09).
/// </summary>
public static partial class CodeShape
{
    public static bool IsLevelTwo(string code) =>
        code.Length == 5 && code[0] is >= 'A' and <= 'V' && code.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;

    public static bool IsLevelOne(string code) => code.Length == 5 && char.IsAsciiDigit(code[0]);

    /// <summary>A dental code: D and four digits, the American Dental Association's (CPT-11). Kept only under its license.</summary>
    public static bool IsDental(string code) => code.Length == 5 && code[0] == 'D' && code.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;

    public static bool IsLevelTwoModifier(string modifier) =>
        modifier.Length == 2 && char.IsAsciiLetterUpper(modifier[0]) && (char.IsAsciiLetterUpper(modifier[1]) || char.IsAsciiDigit(modifier[1]));

    public static bool IsLevelOneModifier(string modifier) => modifier.Length == 2 && char.IsAsciiDigit(modifier[0]);

    /// <summary>Whether a word in the text could be a Level I code. Quantities such as 10000 count too.</summary>
    public static bool MayQuoteLevelOne(string text) => LevelOneWord().IsMatch(text);

    /// <summary>Whether a word in the text could be a dental code (CPT-11).</summary>
    public static bool MayQuoteDental(string text) => DentalWord().IsMatch(text);

    /// <summary>The same test in PostgreSQL, for a text column named <c>c.text</c>.</summary>
    public const string DentalWordSql = "c.text ~ '(^|[^0-9A-Za-z])D[0-9]{4}([^0-9A-Za-z]|$)'";

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<![0-9A-Za-z])D[0-9]{4}(?![0-9A-Za-z])")]
    private static partial System.Text.RegularExpressions.Regex DentalWord();

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<![0-9A-Za-z])[0-9]{4}[0-9A-Za-z](?![0-9A-Za-z])")]
    private static partial System.Text.RegularExpressions.Regex LevelOneWord();
}
