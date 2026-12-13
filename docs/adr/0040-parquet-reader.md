# 0040: Parquet.Net reads the Provider Specific File

- **Status:** Accepted
- **Date:** 2026-12-12
- **Affected scope:** ING-01, ING-06, SEC-04, PS-06; E2

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Related](#related)

## Context and problem statement

The OPPS needs each hospital's quality reporting status and NPI from the outpatient Provider Specific File. CMS's text-format page was last updated for October 2025; the current quarterly releases are published only as Apache Parquet files in a ZIP archive. Parquet is a binary columnar format with compressed pages, so CMS's files are untrusted input whose decompressed size can far exceed the download.

## Considered options

1. A Parquet reader written for Breaking B.
2. Parquet.Net, a managed .NET library under the MIT license, with no native code.
3. Apache Arrow's .NET library.

## Decision outcome

Option 2: Parquet.Net 6.1.0. It reads Parquet in managed code, so no native library ships in the container image, and a format with several compression codecs is not hand-written. Arrow's .NET library needs a further reader for Parquet itself. Its LZ4 codec, K4os.Compression.LZ4, is pinned to 1.3.10, which declares the MIT license; the 1.3.8 it asks for declares none (LIC-08).

- **Limits.** A file over 100 MiB is refused before it is parsed. Its footer's row counts and uncompressed sizes are checked against 10 million cells and 200 MiB before any page is decompressed, since every cell is then held in memory; nested columns are refused. These are design values: the July 2026 outpatient file states 2,240,898 cells and 2,265,787 bytes. The sizes are the file's own statements, so a file that misstates them is bounded only by coming from CMS's host over HTTPS.
- **Errors.** The library's exception messages are never shown, since they could quote the content: the file is reported as unreadable with the exception's type only.
- **Shape.** The reader turns a file into rows of text, column names first, so the mapped fields, types and checks of every other format apply ([data pipeline](../data-pipeline.md)).

### Consequences

- Good: CMS's current Provider Specific File loads like any other release.
- Bad: one more parser of untrusted input, with its compression dependencies, to keep updated ([threat model](../security/threat-model.md)).

## Related

- [Decision 0039: OPPS pricing](0039-opps-pricing.md)
- [Data pipeline](../data-pipeline.md)
