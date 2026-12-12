using BreakingB.Catalog;
using BreakingB.Engine;

namespace BreakingB.Pricing.Contract;

/// <summary>
/// Level I content only on the channels an Admin enabled under an accepted license (CPT-10). Elsewhere a line with a
/// Level I code or modifier is refused, whatever data is loaded, and search leaves Level I results out.
/// </summary>
public static class LevelOneGate
{
    public const string NotEnabled = "CPT codes and modifiers are not enabled here. An Admin can enable them on the CPT content page.";

    /// <summary>A field error for each Level I code or modifier in the lines.</summary>
    public static IReadOnlyList<FieldError> Refusals(IReadOnlyList<LineBody> lines) =>
        [.. lines.SelectMany((line, i) => Line(line, $"lines[{i}]"))];

    /// <summary>The results without Level I codes and modifiers.</summary>
    public static SearchResponse Without(SearchResponse found) =>
        found with { Items = [.. found.Items.Where(i => !IsLevelOne(i.Code))] };

    /// <summary>
    /// The inputs without Level I primary codes in the codes' own edits (CODE-07), each list that loses one noting so.
    /// A Level II add-on code can list Level I primary codes.
    /// </summary>
    public static RequiredInputsResponse Without(RequiredInputsResponse inputs) =>
        inputs with { Lines = [.. inputs.Lines.Select(line => line with { Edits = [.. line.Edits.Select(Without)] })] };

    private static EditFactBody Without(EditFactBody edit) => edit.Primaries.Any(IsLevelOne)
        ? edit with
        {
            Primaries = [.. edit.Primaries.Where(p => !IsLevelOne(p))],
            Notes = [.. edit.Notes, ResultWriter.Reason(new Reason(ReasonCodes.LevelOneNotServed))],
        }
        : edit;

    private static IEnumerable<FieldError> Line(LineBody line, string path)
    {
        if (CodeShape.IsLevelOne(line.Code.Trim()))
        {
            yield return new FieldError($"{path}.code", NotEnabled);
        }

        for (var j = 0; j < line.Modifiers.Count; j++)
        {
            if (CodeShape.IsLevelOneModifier(line.Modifiers[j].Trim()))
            {
                yield return new FieldError($"{path}.modifiers[{j}]", NotEnabled);
            }
        }
    }

    private static bool IsLevelOne(string code) => CodeShape.IsLevelOne(code) || CodeShape.IsLevelOneModifier(code);
}
