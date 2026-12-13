namespace BreakingB.Engine;

/// <summary>A row of CMS's Medicare provider taxonomy crosswalk (EDI-01): a Medicare specialty code a taxonomy code goes with.</summary>
/// <param name="Specialty">The Medicare specialty code as the file writes it, which may carry a footnote mark.</param>
/// <param name="Type">The file's Medicare provider or supplier type.</param>
public sealed record ProviderTaxonomy(string Specialty, string? Type, FileRow Row);
