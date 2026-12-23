using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace BreakingB.Ingestion.Tests;

/// <summary>Synthetic release files in the published layouts. Every amount is made up.</summary>
internal static class Files
{
    public const string AmbulanceMember = "508_Version_AFS2027_PUF_ext.csv";
    public const string DrugMember = "section 508 version of October 2026 Medicare Part B Payment Limit File 091626.csv";
    public const string DrugListMember = "section 508 version of October 2026 Drugs Not Payable Under Part B 091426.csv";
    public const string ZipMember = "ZIP5_JAN2027.txt";

    public const string AmbulanceHeader =
        "CONTRACTOR/CARRIER,LOCALITY,HCPCS,RVU,GPCI,BASE RATE,URBAN BASE RATE / URBAN MILEAGE,RURAL BASE RATE / RURAL MILEAGE,"
        + "RURAL BASE RATE / LOWEST QUARTILE,RURAL GROUND MILES 1-17*";

    public const string DrugHeader =
        "HCPCS Code,Short Description,HCPCS Code Dosage,Payment Limit,Co-insurance Percentage,"
        + "Vaccine AWP%,Vaccine Limit,Blood AWP%,Blood limit,Clotting Factor,Notes,,";

    /// <summary>A string with the shape of a licensed code; built here so no file holds one.</summary>
    public static string LevelOneShape { get; } = new('9', 5);

    public static byte[] Zip(params (string Name, byte[] Content)[] members)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in members)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                entry.LastWriteTime = new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);
                using var member = entry.Open();
                member.Write(content);
            }
        }

        return stream.ToArray();
    }

    /// <summary>An archive large enough to be plausible.</summary>
    public static byte[] Release(string name, string content, int size = 10_000) =>
        Zip((name, Encoding.UTF8.GetBytes(content)), ("padding", new byte[size]));

    /// <param name="notPayable">Rows of the list of drugs Part B does not pay for; null without the list.</param>
    public static byte[] DrugRelease(string drugs, string? notPayable = "", int size = 10_000, string listMember = DrugListMember) => Zip(
    [
        (DrugMember, Encoding.UTF8.GetBytes(drugs)),
        .. notPayable is null ? [] : new[] { (listMember, Encoding.UTF8.GetBytes($"Drugs Not Payable Under Part B,,\nHCPCS Code,Long Description,Manufacturer,,\n{notPayable}")) },
        ("padding", new byte[size]),
    ]);

    public static byte[] Zip(string name, string content) => Zip((name, Encoding.UTF8.GetBytes(content)));

    /// <param name="rows">Full rows; by default two.</param>
    public static string Ambulance(params string[] rows) =>
        string.Join('\n', [AmbulanceHeader, .. rows.Length > 0 ? rows : [AmbulanceRow("A0428"), AmbulanceRow("A0429")]]) + "\n";

    /// <summary>
    /// A row whose amounts follow the fee schedule formula (FormulaChecks.Ambulance) with a relative value and a GPCI of
    /// 1: its base rate is the urban amount without the urban increase, for a ground code, or the urban amount itself.
    /// </summary>
    public static string AmbulanceRow(string code, string urban = "$1,234.50", string locality = "01")
    {
        // An amount that is not one, for the reader's tests, keeps fixed neighbors.
        if (!decimal.TryParse(urban.Replace("$", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) || amount < 0)
        {
            return $"CONTR,{locality},{code},1.00,1.000,$10.00,\"{urban}\",$20.00,n/a,n/a";
        }

        var air = code is "A0430" or "A0431" or "A0435" or "A0436";
        var rate = air ? amount : Math.Round(amount / 1.02m, 2, MidpointRounding.AwayFromZero);
        var rural = Math.Round(air ? rate * 1.5m : rate * 1.03m, 2, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture, $"CONTR,{locality},{code},1.00,1.000,\"${rate:#,0.00}\",\"{urban}\",\"${rural:#,0.00}\",n/a,n/a");
    }

    public static string Drugs(string rows, string header = DrugHeader, string dates = "Effective October 1, 2026 through December 31, 2026") =>
        $"Payment Allowance Limits,,\n\"{dates}\",,\n,,\n{header}\n{rows}";

    public static byte[] Zips(params string[] rows) => Zips(0, rows);

    public static byte[] Zips(int padding, params string[] rows) => Zip(
        ("padding", new byte[padding]),
        (ZipMember, Encoding.UTF8.GetBytes(string.Join("\r\n", rows) + "\r\n")),
        ("ZIP5lyout.txt", Encoding.UTF8.GetBytes(ZipLayout)),
        (ZipMember.Replace('5', '9'), Encoding.UTF8.GetBytes(string.Join("\r\n", rows.Select(r => r.Remove(20, 1).Insert(20, "1").Remove(21, 4).Insert(21, "0001")).Distinct()) + "\r\n")),
        ("ZIP9lyout.txt", Encoding.UTF8.GetBytes(ZipLayout.Replace("Year/Quarter", "Plus Four  22  25  4\nYear/Quarter", StringComparison.Ordinal))));

    /// <summary>A workbook with one sheet of text.</summary>
    public static byte[] Workbook(params string[][] rows) => Workbook(1, rows);

    public static byte[] Workbook(int sheets, params string[][] rows) => NamedWorkbook([.. Enumerable.Range(1, sheets).Select(n => $"S{n}")], rows);

    /// <summary>A workbook with these sheets, each with the same rows.</summary>
    public static byte[] NamedWorkbook(IReadOnlyList<string> sheets, params string[][] rows)
    {
        const string Main = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";
        const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string Package = "xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"";
        var numbers = Enumerable.Range(1, sheets.Count).ToList();
        var cells = string.Concat(rows.Select((r, i) =>
            $"<row r=\"{i + 1}\">{string.Concat(r.Select((c, j) => $"<c r=\"{(char)('A' + j)}{i + 1}\" t=\"inlineStr\"><is><t>{c}</t></is></c>"))}</row>"));
        (string Name, string Content)[] members =
        [
            ("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>"),
            ("_rels/.rels", $"<Relationships {Package}><Relationship Id=\"r1\" Type=\"{Office}/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>"),
            ("xl/workbook.xml", $"<workbook {Main} xmlns:r=\"{Office}\"><sheets>{string.Concat(numbers.Select(n => $"<sheet name=\"{sheets[n - 1]}\" sheetId=\"{n}\" r:id=\"r{n}\"/>"))}</sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", $"<Relationships {Package}>{string.Concat(numbers.Select(n => $"<Relationship Id=\"r{n}\" Type=\"{Office}/worksheet\" Target=\"worksheets/sheet{n}.xml\"/>"))}</Relationships>"),
            .. numbers.Select(n => ($"xl/worksheets/sheet{n}.xml", $"<worksheet {Main}><sheetData>{cells}</sheetData></worksheet>")),
        ];
        return Zip([.. members.Select(m => (m.Name, Encoding.UTF8.GetBytes(m.Content)))]);
    }

    public static string ZipRow(string area = " ", string quarter = "20271") =>
        $"XX{"ZIPCD"}{"CONTR"}01{area}Z9{area}  0 A".PadRight(75) + quarter;

    public const string ZipLayout = """
        Field Name   Beg. Position  End Position  Length  Comments
        State              1     2    2
        Zip Code           3     7    5
        Carrier            8     12   5
        Pricing Locality   13    14   2
        Rural Indicator    15    15   1   Blank=urban, R=rural, B=super rural
        Plus Four Flag     21    21   1   0 = no +4 extension, 1 = +4 extension
        Year/Quarter       76    80   5   Effective year/quarter YYYYQ
        """;
}
