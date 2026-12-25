# 0065: Pricing while the first files load

- **Status:** Accepted
- **Date:** 2026-12-23
- **Affected scope:** ADM-06, ADM-10, BULK-01, CPT-04, DSN-07, ENG-14, ING-14, SRCH-01, WS-08, WS-10

## Context and problem statement

A new instance downloads and saves Medicare's files from the moment it starts, which takes minutes. The maintainer set one up as a new user would and found that:

- Setup offered two of the five licenses only later, on another page, because each license's text was read when its dataset came up.
- After accepting every license, the worksheet warned of 70 held releases and 70 notices. Each file held for a license before it was accepted still said so, and counted twice, until the loader reached it again.
- The bar after setup followed a request to load the current year, which covers only the releases found so far.
- A code whose files had not arrived could be called unknown or not paid by Medicare.

## Considered options

1. **Open nothing until everything has loaded.** Never misleading, but the first price waits for years of old files.
2. **Open everything, with a warning.** Fast, but a price without the coding edits can be wrong, and "not paid" teaches something untrue.
3. **Open each service as its files arrive,** and say "still loading" everywhere an answer depends on files that have not.

## Decision outcome

Option 3.

- **Licenses first.** Ingestion reads every license's text before any file, so setup offers them together. Files that need no license load before setup is finished; files under a license wait for it. A license page that does not answer is named, setup can finish without it, and each hourly check tries again. Once it can be read, Admins are told that it is ready to accept. Breaking B keeps no copies of others' license texts in its repository: it shows what the publisher's page says.
- **One bar, for the real work.** It follows the datasets checked under the licenses accepted now, on the setup page and then, in the browser that finished setup, above every screen until the end, after a reload too. It stays one short block: what can be priced is one line that opens to each service, so the work below neither starts far down nor moves. It shows the part done, the step (downloading or saving), about how many minutes are left, and each payment system as ready, as having its rates while rules some claims need still load, or when it will be. The part done weighs each dataset by how long it took in one measured load; the time left comes from this instance's own speed. It is given in whole minutes, because file sizes differ too much for seconds to mean anything.
- **Still loading is an answer of its own (ENG-14).** The engine knows which datasets are still to come (`release.still_loading`): those never checked, and those an accepted license lets more into since their last check. Withdrawing a license, or changing where CPT content is shown, brings in nothing, so nothing waits for it. Where one of them has no release for the date of service, the reason is `still_loading`, never that a code is unknown, unpaid or without a rate. The result also names every such dataset that the claim's payment systems read, coding edits included. The REST API, MCP and the web app get the same reason. A claim whose own dates are in waits for no older file. A date in an earlier year whose files are still queued gets `no_data_for_date` with the offer to load them, not `still_loading`: earlier years load last, and loading them from the claim brings them in sooner.
- **The worksheet** shows each line's rate as soon as it is known, and opens **Price claim** by itself once nothing the claim needs is missing.
- **An open page needs no reload (WS-10).** It asks about once a minute which data is in use, and reads its live rates again when that is newer. An estimate already shown is never changed by itself: it says that Medicare's prices were updated after it.
- **Bulk jobs** are refused with `503` while files load: a job prices with the data in use when it is queued, so its lines would stay without prices.
- **What prices most claims loads first,** then the rules and edits.
- **A held file that will be checked again by itself is no warning.** The banner, the Status page and the Releases page leave it out of what needs an Admin, and count a held release and its notice once.
- **Check for new files now**, on the Status page, asks for every dataset to be checked at once. It uses the queue that data requests use, so it needs no new permission.

### Consequences

- Good: a new user accepts everything in one place, sees what is happening, and is never told that something has no price when it has not arrived.
- Bad: a claim that needs coding edits waits for them, though its rates already show. Accepting a license has the same effect until the files it lets in are read.

## Related

- [ADR 0021: Payment modifiers](0021-payment-modifiers.md)
- [ADR 0063: Simple first use](0063-simple-first-use.md)
- [First-run setup](../deployment/first-run.md)
