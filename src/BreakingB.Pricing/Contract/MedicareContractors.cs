namespace BreakingB.Pricing.Contract;

/// <summary>
/// The company behind a Medicare contractor's number, which a biller calls and whose website lists its rules (GEO-04).
/// CMS gives each Medicare Administrative Contractor (MAC) the claims of one jurisdiction, and the first two digits of a
/// contractor number are its jurisdiction's: this holds for every number in CMS's 2027 locality file and January 2027 ZIP
/// code file, Northern Virginia included. Sources: "MACs by State", March 28, 2023
/// (https://www.cms.gov/files/document/macs-state03282023pdf.pdf), and CMS's page of each jurisdiction, modified July 8 and
/// August 17, 2026 (https://www.cms.gov/medicare/medicare-contracting/medicare-administrative-contractors/who-are-the-macs),
/// both read December 25, 2026.
/// </summary>
public static class MedicareContractors
{
    private const string Cgs = "CGS Administrators";
    private const string FirstCoast = "First Coast Service Options";
    private const string NationalGovernment = "National Government Services";
    private const string Noridian = "Noridian Healthcare Solutions";
    private const string Novitas = "Novitas Solutions";
    private const string Palmetto = "Palmetto GBA";
    private const string Wps = "WPS Government Health Administrators";

    /// <summary>The company, or null for a number CMS's lists do not explain.</summary>
    public static string? NameOf(string? number) => number is not { Length: 5 } ? null : number[..2] switch
    {
        "01" => Noridian, // Jurisdiction E.
        "02" or "03" => Noridian, // F.
        "04" or "07" => Novitas, // H.
        "05" => Wps, // 5.
        "06" => NationalGovernment, // 6.
        "08" => Wps, // 8.
        "09" => FirstCoast, // N.
        "10" => Palmetto, // J.
        "11" => Palmetto, // M.
        "12" => Novitas, // L.
        "13" or "14" => NationalGovernment, // K.
        "15" => Cgs, // 15.
        _ => null,
    };
}
