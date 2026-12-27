using System.Globalization;
using BreakingB.Engine;
using BreakingB.Pricing.Contract;

namespace BreakingB.Bulk.Reading;

/// <summary>
/// Checks a line's typed values with the rules every channel shares (DSN-09), so a value the pricing request would
/// refuse is caught where it enters: a claim is skipped at intake, and an edit is refused field by field (EDI-07).
/// </summary>
public static class LineShapes
{
    /// <summary>Each field that breaks its rule, with the rule's message.</summary>
    public static IEnumerable<(string Field, string Message)> Problems(LineFields fields)
    {
        if (!InputShapes.Code.Matches(fields.Code))
        {
            yield return ("code", InputShapes.Code.Message);
        }

        if (fields.Modifiers.Count > InputShapes.Modifier.Most || fields.Modifiers.Any(m => !InputShapes.Modifier.Matches(m)))
        {
            yield return ("modifiers", InputShapes.Modifier.Message);
        }

        if (fields.Units is { } units
            && (!decimal.TryParse(units, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var count) || !InputShapes.Units.Holds(count)))
        {
            yield return ("units", InputShapes.Units.Message);
        }

        if (fields.Charge is { } charge && !InputShapes.Money.Matches(charge))
        {
            yield return ("charge", InputShapes.Money.Message);
        }

        if (fields.Zip is { } zip && !InputShapes.Zip.Matches(zip))
        {
            yield return ("zip", InputShapes.Zip.Message);
        }

        if (fields.State is { } state && !InputShapes.State.Matches(state))
        {
            yield return ("state", InputShapes.State.Message);
        }

        if (fields.RentalMonth is { } month && !InputShapes.RentalMonth.Holds(month))
        {
            yield return ("rentalMonth", InputShapes.RentalMonth.Message);
        }

        if (fields.Patients is { } patients && !InputShapes.Patients.Holds(patients))
        {
            yield return ("patients", InputShapes.Patients.Message);
        }

        if (fields.Ccn is { } ccn && !InputShapes.Ccn.Matches(ccn))
        {
            yield return ("ccn", InputShapes.Ccn.Message);
        }

        if (fields.Setting is { } setting && setting is not (CriticalAccess.Setting or OppsSystem.Setting))
        {
            yield return ("setting", $"Only {CriticalAccess.Setting} and {OppsSystem.Setting} come from a file.");
        }
    }
}
