using BreakingB.Ingestion.Reading;

namespace BreakingB.Ingestion.Storage;

/// <summary>
/// A reference table that mappings can fill. Mappings can come from outside the build (ING-15), so
/// they name only the tables and columns listed here.
/// </summary>
public sealed class LoadTarget
{
    private static readonly Dictionary<string, LoadTarget> Targets = new LoadTarget[]
    {
        new("rate_ambulance",
        [
            new("contractor", ColumnKind.Text, Key: true),
            new("locality", ColumnKind.Text, Key: true),
            new("code", ColumnKind.Code, Key: true),
            new("relative_value", ColumnKind.Number),
            new("practice_cost_index", ColumnKind.Number),
            new("base_rate", ColumnKind.Amount),
            new("urban", ColumnKind.Amount, Optional: true),
            new("rural", ColumnKind.Amount, Optional: true),
            new("super_rural", ColumnKind.Amount, Optional: true),
            new("rural_miles_1_to_17", ColumnKind.Amount, Optional: true),
        ],
        new Reference("zip-locality", "zip_locality", ["contractor", "locality"])),
        new("rate_drug",
        [
            new("code", ColumnKind.Code, Key: true),
            new("dosage", ColumnKind.Text, Optional: true),
            new("payment_limit", ColumnKind.Amount, Optional: true),
            new("coinsurance_percent", ColumnKind.Number, Optional: true),
        ]),
        new("zip_locality",
        [
            new("state", ColumnKind.Text),
            new("zip", ColumnKind.Text, Key: true),
            new("contractor", ColumnKind.Text),
            new("locality", ColumnKind.Text),
            new("area", ColumnKind.Text),
            new("extension", ColumnKind.Text),
        ]),
    }.ToDictionary(t => t.Table);

    private LoadTarget(string table, IReadOnlyList<TargetColumn> columns, Reference? reference = null)
    {
        Table = table;
        Columns = columns;
        Reference = reference;
    }

    public string Table { get; }

    public IReadOnlyList<TargetColumn> Columns { get; }

    public Reference? Reference { get; }

    public IEnumerable<string> Keys => Columns.Where(c => c.Key).Select(c => c.Name);

    public IEnumerable<string> Amounts => Columns.Where(c => c.Kind == ColumnKind.Amount).Select(c => c.Name);

    public static LoadTarget Find(string table) =>
        Targets.GetValueOrDefault(table) ?? throw new InvalidDataException($"There is no table {table} to load.");

    internal void Check(FileMapping mapping)
    {
        foreach (var (name, field) in mapping.Fields.Where(f => f.Value.Type != FieldType.YearQuarter))
        {
            var column = Columns.FirstOrDefault(c => c.Name == name)
                ?? throw new InvalidDataException($"{Table} has no column {name}.");
            var fits = column.Kind switch
            {
                // Level I rows are recognized by their code, so a code is never read as plain text.
                ColumnKind.Code => field.Type == FieldType.Code,
                ColumnKind.Text => field.Type is FieldType.Choice or FieldType.Text,
                _ => field.Type is FieldType.Money or FieldType.Number,
            };
            if (!fits)
            {
                throw new InvalidDataException($"{Table}.{name} cannot hold {field.Type}.");
            }

            if (!column.Optional && (field.BlankIsMissing || field.ZeroIsMissing || field.NotApplicable is not null))
            {
                throw new InvalidDataException($"{Table}.{name} cannot be missing.");
            }
        }

        if (Columns.FirstOrDefault(c => !mapping.Fields.ContainsKey(c.Name)) is { } unmapped)
        {
            throw new InvalidDataException($"{Table}.{unmapped.Name} is not mapped.");
        }
    }
}

public enum ColumnKind
{
    Amount,
    Code,
    Number,
    Text,
}

/// <param name="Key">Whether the column identifies the row, within a release and a date.</param>
/// <param name="Optional">Whether the value may be missing.</param>
public sealed record TargetColumn(string Name, ColumnKind Kind, bool Key = false, bool Optional = false);

/// <summary>Values that must exist in another dataset's table, under the same column names.</summary>
public sealed record Reference(string Dataset, string Table, IReadOnlyList<string> Columns);
