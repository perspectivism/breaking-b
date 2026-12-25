using System.ComponentModel;
using BreakingB.Engine;

namespace BreakingB.Pricing.Contract;

public sealed record ResolveLocationBody
{
    [Description("Five digits, or nine.")]
    public string? Zip { get; init; }

    [Description("The date of service; today when omitted.")]
    public DateOnly? Date { get; init; }
}

public sealed record LocationResponse(
    [property: Description("found, notFound or noData.")] string Status,
    [property: Description("The five digits looked up.")] string Zip,
    [property: Description("The postal abbreviation of the state.")] string? State,
    [property: Description("The Part B number of the A/B MAC, the Medicare contractor for Part A and Part B claims; its number for Part A claims is another. Most equipment and supplies are billed to another, a DME MAC.")] string? Contractor,
    [property: Description("The company that is that contractor, from CMS's list of them; null for a number the list does not explain.")] string? ContractorName,
    [property: Description("The Medicare locality's number.")] string? Locality,
    [property: Description("For ambulances: urban, rural or super_rural.")] string? Area,
    [property: Description("Why it was not found, from the reason-code catalog.")] ReasonBody? Reason,
    [property: Description("Nearby ZIP codes with their localities; always empty in this version, since no ZIP area source is loaded.")] IReadOnlyList<NearbyZip> Nearby);

public sealed record NearbyZip(string Zip, string Locality);

/// <summary>
/// Where a ZIP code is, as pricing reads it on a date (GEO-04): found, missing from CMS's file, or not loaded for
/// the date. A ZIP code CMS does not list is never replaced by another one.
/// </summary>
public sealed class LocationService(Snapshots snapshots)
{
    public (LocationResponse? Location, IReadOnlyList<FieldError> Errors) Resolve(ResolveLocationBody body, DateOnly today)
    {
        var zip = body.Zip?.Trim();
        if (zip is null || !InputShapes.Zip.Matches(zip))
        {
            return (null, [new FieldError("zip", InputShapes.Zip.Message)]);
        }

        var five = zip[..5];
        var (place, reason) = snapshots.Require().Locate(five, body.Date ?? today);
        return (place is not null
            ? new LocationResponse("found", five, place.State, place.Contractor, MedicareContractors.NameOf(place.Contractor), place.Locality, place.Area, null, [])
            : new LocationResponse(reason!.Code == ReasonCodes.ZipUnknown ? "notFound" : "noData", five, null, null, null, null, null, new ReasonBody(reason.Code, reason.Text), []), []);
    }
}
