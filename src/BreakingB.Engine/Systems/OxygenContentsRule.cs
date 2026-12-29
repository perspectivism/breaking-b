using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>
/// Oxygen contents are paid with the stationary equipment while its rent is: "No payment can be made for oxygen contents
/// in a month in which payment is made for stationary equipment" (Oxygen and Oxygen Equipment policy article A52514,
/// Oxygen contents). Contents are paid apart only after that rent ends, for equipment the patient owns, or with portable
/// equipment alone, which only claims history shows.
/// </summary>
internal sealed class OxygenContentsRule(int position) : Adjustment
{
    private const int RentedMonths = 36;

    // Stationary and portable contents (A52514, Oxygen contents).
    private static readonly FrozenSet<string> Contents = new[] { "E0441", "E0442", "E0443", "E0444", "E0447" }.ToFrozenSet();

    public override string Rule => EquipmentSystem.OxygenContents;

    public override int Position => position;

    // A line for contents, with the stationary equipment rented for the month it is in, if the request has one, and that
    // rent: the contents are withheld only where it is paid, so a rent that cannot be estimated leaves them unestimated. The
    // rent does not depend on them, so it stands alone where they have no amount.
    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter) =>
        Contents.Contains(line.Line.Code) ? RentedFor(line, encounter) is { } rental ? $"rented: {rental.Line.Id}" : null
        : encounter.Any(c => Contents.Contains(c.Line.Code) && RentedFor(c, encounter) == line) ? $"rented: {line.Line.Id}" : null;

    public override bool StandsAlone(LineContext line) => !Contents.Contains(line.Line.Code);

    public override Reason? Assumes(LineContext line, IReadOnlyList<LineContext> encounter) =>
        Contents.Contains(line.Line.Code) ? new Reason(ReasonCodes.RequiresClaimHistory) : null;

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        foreach (var draft in linked.Where(d => Contents.Contains(d.Line.Line.Code)))
        {
            draft.Change(Rule, "Not paid: contents are paid with the stationary equipment's rent", Operation.Multiply, new TraceValue("Share paid", 0, new StatedByRule(Rule), ValueFormat.Percent));
            draft.NotPaid(new Reason(ReasonCodes.MedicareDoesNotPay, ("status", "oxygen contents are paid with the stationary equipment rented for the same month")));
        }
    }

    // A rent the request pays: stationary equipment with RR, billed for the month the contents fall in, within its first
    // 36 months or for a month not entered, which is priced as an early one.
    private static LineContext? RentedFor(LineContext contents, IReadOnlyList<LineContext> encounter) =>
        encounter.FirstOrDefault(o =>
            EquipmentSystem.StationaryOxygen.Contains(o.Line.Code) && o.Line.Modifiers.Contains("RR")
            && (o.Line.RentalMonth is null || o.Line.RentalMonth <= RentedMonths)
            && o.Line.DateOfService <= contents.Line.DateOfService && contents.Line.DateOfService < o.Line.DateOfService.AddMonths(1));
}
