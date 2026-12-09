using System.Collections.Frozen;

namespace BreakingB.Engine;

/// <summary>
/// Above 4 liters of oxygen a minute, Medicare pays the higher of the flow increase and the portable
/// equipment, not both (42 CFR 414.226(g)(2)). So QG and QR are not for patients with portable equipment
/// within 30 days. Modifiers QF and QB, whose published amounts allow for it, go on both lines of a month
/// (Claims Processing Manual, chapter 20, 130.6).
/// </summary>
internal sealed class PortableOxygenRule(int position) : Adjustment
{
    private const int Days = 30;

    private static readonly FrozenSet<string> Alone = new[] { "QG", "QR" }.ToFrozenSet();
    private static readonly FrozenSet<string> WithPortable = new[] { "QB", "QF" }.ToFrozenSet();

    public override string Rule => EquipmentSystem.PortableOxygen;

    public override int Position => position;

    public override Reason? Unseen => new Reason(ReasonCodes.RequiresClaimHistory);

    // Lines that contradict each other, directly or through others; any other that the rule is about, alone.
    public override string? Link(LineContext line, IReadOnlyList<LineContext> encounter)
    {
        var rentals = encounter.Select(Rental.Of).OfType<Rental>().ToList();
        if (rentals.Find(r => r.Id == line.Line.Id) is not { } start)
        {
            return null;
        }

        rentals.ForEach(r => r.Measure(rentals));
        var linked = new HashSet<Rental> { start };
        var next = new Queue<Rental>([start]);
        while (next.TryDequeue(out var one))
        {
            foreach (var other in rentals.Where(o => !linked.Contains(o) && Contradict(one, o)).ToList())
            {
                linked.Add(other);
                next.Enqueue(other);
            }
        }

        return linked.Count > 1 ? $"together: {rentals.First(linked.Contains).Id}"
            : start.Portable || start.HighFlow || start.Both ? $"alone: {start.Id}"
            : null;
    }

    public override void Apply(IReadOnlyList<Draft> linked)
    {
        if (linked.Count < 2)
        {
            return;
        }

        var reason = new Reason(
            ReasonCodes.LinesConflict,
            ("lines", string.Join(linked.Count == 2 ? " and " : ", ", linked.Select(d => d.Line.Line.Id))),
            ("why", "with portable oxygen, modifier QF or QB goes on both lines or neither, and QG and QR cannot be used"),
            ("field", "modifiers"));
        foreach (var draft in linked)
        {
            draft.Unavailable(reason);
        }
    }

    private static bool Contradict(Rental one, Rental other)
    {
        var (stationary, portable) = one.Portable ? (other, one) : (one, other);
        return !stationary.Portable && portable.Portable && stationary.Apart(portable) <= Days
            && (stationary.HighFlow || (stationary.Both != portable.Both && stationary.IsNearest(portable) && portable.IsNearest(stationary)));
    }

    /// <summary>A line that rents oxygen equipment, stationary or portable.</summary>
    private sealed class Rental
    {
        private int _day;
        private int _nearest = int.MaxValue;
        private int _nearestAlike = int.MaxValue;

        private Rental()
        {
        }

        public required string Id { get; init; }

        public bool Portable { get; private init; }

        /// <summary>Stationary, with a flow increase that leaves no room for portable equipment.</summary>
        public bool HighFlow { get; private init; }

        /// <summary>With an amount that covers both a high flow and portable equipment.</summary>
        public bool Both { get; private init; }

        public static Rental? Of(LineContext line)
        {
            var modifiers = line.Line.Modifiers;
            var stationary = EquipmentSystem.StationaryOxygen.Contains(line.Line.Code);
            return modifiers.Contains("RR") && (stationary || IsPortable(line))
                ? new Rental
                {
                    _day = line.Line.DateOfService.DayNumber,
                    Id = line.Line.Id,
                    Portable = !stationary,
                    HighFlow = stationary && modifiers.Any(Alone.Contains),
                    Both = modifiers.Any(WithPortable.Contains),
                }
                : null;
        }

        public int Apart(Rental other) => Math.Abs(_day - other._day);

        /// <summary>Finds how near the closest lines of the other kind are.</summary>
        public void Measure(IEnumerable<Rental> all)
        {
            foreach (var other in all.Where(o => o.Portable != Portable))
            {
                _nearest = Math.Min(_nearest, Apart(other));
                _nearestAlike = other.Both == Both ? Math.Min(_nearestAlike, Apart(other)) : _nearestAlike;
            }
        }

        /// <summary>
        /// Whether a line of the other kind, which differs from this one, goes with it: none is nearer. The flow can
        /// change from one month to the next, so one that is as near and does not differ comes first, except on the same day.
        /// </summary>
        public bool IsNearest(Rental other) => Apart(other) == _nearest && (_nearest == 0 || _nearestAlike > _nearest);

        // The other equipment with a published amount for QF, on any date: a line without data for its own still counts.
        private static bool IsPortable(LineContext line) =>
            line.Data.Equipment.Releases.Any(r => r.Data.Rates.Items.GetValueOrDefault(line.Line.Code)?.ContainsKey("QF RR") == true);
    }
}
