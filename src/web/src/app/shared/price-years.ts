/**
 * The first year worth offering. A load from cms.gov on 2026-12-24 found no code list for 2023, so nothing had a price,
 * and equipment files before October 2024 that Breaking B cannot read (ADR 0066).
 */
export const firstOffered = 2025;

/** The first year for which Breaking B reads every kind of service's files; before it, only the three below. */
export const allFrom = 2026;

/** What has prices in the years before every price list does. */
export const pricedEarlier = `Before ${String(allFrom)}, only ambulance, equipment and supplies, and Part B drugs have prices here.`;
