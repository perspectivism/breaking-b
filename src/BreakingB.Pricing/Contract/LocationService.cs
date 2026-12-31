using System.ComponentModel;
using BreakingB.Catalog;
using BreakingB.Engine;
using Npgsql;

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
    [property: Description("The Part B number of the A/B MAC, the Medicare contractor for Part A and Part B claims; its number for Part A claims is another. Most DMEPOS items are billed to another, a DME MAC.")] string? Contractor,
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
public sealed class LocationService(Snapshots snapshots, NpgsqlDataSource database)
{
    /// <summary>
    /// <see cref="Resolve"/>, and while the data that prices is still being read into memory, from the database: one ZIP
    /// code needs none of the rest (ADR 0008).
    /// </summary>
    public async Task<(LocationResponse? Location, IReadOnlyList<FieldError> Errors)> ResolveAsync(ResolveLocationBody body, DateOnly today, CancellationToken cancellationToken)
    {
        if (snapshots.Current is null && Five(body) is { } zip)
        {
            var day = body.Date ?? today;
            await using var connection = await database.OpenConnectionAsync(cancellationToken);
            var (hasFile, place) = await ReferenceData.LocateAsync(connection, zip, day);
            if (hasFile)
            {
                return (Answer(zip, place, place is null ? Snapshot.UnknownZip(zip, day) : null), []);
            }
        }

        return Resolve(body, today);
    }

    public (LocationResponse? Location, IReadOnlyList<FieldError> Errors) Resolve(ResolveLocationBody body, DateOnly today)
    {
        if (Five(body) is not { } zip)
        {
            return (null, [new FieldError("zip", InputShapes.Zip.Message)]);
        }

        var (place, reason) = snapshots.Require().Locate(zip, body.Date ?? today);
        return (Answer(zip, place, reason), []);
    }

    // The five digits asked for; null for what is no ZIP code.
    private static string? Five(ResolveLocationBody body) => body.Zip?.Trim() is { } zip && InputShapes.Zip.Matches(zip) ? zip[..5] : null;

    private static LocationResponse Answer(string zip, Place? place, Reason? reason) =>
        place is not null
            ? new LocationResponse("found", zip, place.State, place.Contractor, MedicareContractors.NameOf(place.Contractor), place.Locality, place.Area, null, [])
            : new LocationResponse(reason!.Code == ReasonCodes.ZipUnknown ? "notFound" : "noData", zip, null, null, null, null, null, new ReasonBody(reason.Code, reason.Text), []);
}
