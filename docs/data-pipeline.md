# Data pipeline

How Breaking B finds files from the Centers for Medicare & Medicaid Services (CMS), checks them and puts them in use. Which files: [Dataset inventory](reference/dataset-inventory.md).

## Contents

- [One run](#one-run)
- [Commands](#commands)
- [What gets loaded](#what-gets-loaded)
- [Source definitions](#source-definitions)
- [Downloads](#downloads)
- [Release lifecycle](#release-lifecycle)
- [Checks](#checks)
- [When CMS changes something](#when-cms-changes-something)
- [Licensed content](#licensed-content)
- [CMS documents](#cms-documents)
- [Mapping packs](#mapping-packs)
- [Loading on demand](#loading-on-demand)
- [Recovery](#recovery)
- [Settings](#settings)
- [Related](#related)

## One run

```mermaid
sequenceDiagram
  participant T as Schedule or request
  participant I as Ingestion
  participant W as CMS site
  participant B as Archive
  participant D as PostgreSQL
  T->>I: ingest check
  I->>D: Take the dataset's lock
  I->>W: Read the landing page
  I->>D: Record the releases listed
  loop Each release due, oldest first
    I->>W: Read the terms page, and any license page
    alt Terms or license not in order
      I->>D: Hold, with a notice
    else
      I->>W: Download
      I->>B: Archive, without unlicensed rows
      I->>D: Copy into a staging table
      I->>D: Check, then index
      alt Every check passes and publication is automatic
        I->>D: Publish with a new pricing bundle, in one transaction
      else
        I->>D: Hold, with a notice
      end
    end
  end
  I->>D: Release the lock
```

A problem holds one release. The releases in use keep serving, and the other datasets carry on.

## Commands

The application image runs these as `BreakingB.Worker <command>`. Each needs `ConnectionStrings__Database`; the `ingest` commands also need `Archive__Directory`, where original files are kept, and the `ai` commands need `Foundry__Endpoint` and, on a workstation, a sign-in ([ADR 0029](adr/0029-local-foundry-sign-in.md)).

| Command | Does |
| --- | --- |
| `migrate` | Updates the database schema |
| `ingest check` | Removes Current Procedural Terminology (CPT) content if an Admin asked, carries out waiting requests, looks for a mapping pack, checks every dataset and document that is due, and sends new notices to webhooks. A dataset is also due when its definition has a new version, as after an upgrade |
| `ingest commands` | Removes CPT content if an Admin asked, carries out waiting requests (load, approve, reject, retry, keep, roll back), checks every dataset at once if an Admin asked for that, and sends new notices to webhooks |
| `ingest watch` | Runs until stopped, for Docker Compose: `ingest check` at start and whenever it is due (looked at hourly), `ingest commands` within 15 seconds of a waiting request, and `ai embed` when it is due ([Docker Compose](deployment/docker-compose.md)) |
| `jobs run` | Runs until stopped: prices queued bulk jobs, then compares queued payment reconciliations of complete jobs, looking for one every 5 seconds while idle; when stopped, a held job may finish within `Jobs__StopGrace` |
| `db tunnel <host> <port>` | Relays `127.0.0.1:5432` in its pod to PostgreSQL until stopped, for `db-connect.sh` ([database access](deployment/database-access.md#azure)); needs no connection string |
| `ingest reprocess <release>` | Loads a release that is not in use yet again, from its archived file if there is one |
| `ai check` | Sends one fixed sentence to each role's deployment, also while AI is off, and prints each result, the signed-in object identifier (ID) and `AI: available`, or what failed ([local setup](ai-features.md#local-setup)) |
| `ai embed` | Indexes code descriptions and CMS passages for search by meaning, sending Microsoft Foundry only what is missing and permitted, and deletes what no longer is ([search by meaning](search.md#by-meaning)) |
| `ai embed due` | The same, only when something changed, a run stopped or an hour passed ([ADR 0079](adr/0079-search-by-meaning-prepares-itself.md)) |
| `ai embed rollback` | Puts back the embedding index replaced in the last 7 days |
| `ai evaluate [lookups]` | Runs the evaluation sets against the deployments in use and keeps only the scores; `lookups` adds paid web lookups. Exits 1 when a measure is not met ([evaluation](specification/ai.md#evaluation)) |
| `ai limits <json>` | Saves first-install AI usage limits, such as `{"dailyRequests": 50}`, unless an Admin has saved AI settings; never turns AI on |
| `ai sign-in`, `ai sign-out` | Signs a local instance in to Foundry, with a device code or, as `ai sign-in browser`, on Microsoft's page; or removes that sign-in. `scripts/ai-setup.sh --sign-in` runs it ([ADR 0029](adr/0029-local-foundry-sign-in.md)) |
| `restore prepare` | On a restored database, before anything else starts and with the `api` identity: deletes every job, turns CPT content off, withdraws its acceptance, and asks for all CPT content to be removed, which the next `ingest` run does first ([restore](runbooks/restore.md)) |

### Run a command yourself

With [Docker Compose](deployment/docker-compose.md), use the `app` service for `ai check` and `ingest` for the `ingest` and `ai embed` commands:

```bash
docker compose exec app dotnet BreakingB.Worker.dll ai check
docker compose exec ingest dotnet BreakingB.Worker.dll ai embed
```

On Kubernetes, run `ai check` in the API's pod. An `ingest` or `ai embed` command needs the ingest identity, so start a job like the scheduled one with the command in its place; `kubectl get cronjob -n breaking-b` lists the names:

```bash
kubectl exec deployment/breaking-b-api -n breaking-b -- dotnet BreakingB.Worker.dll ai check
kubectl create job ai-embed --from=cronjob/breaking-b-ingest -n breaking-b --dry-run=client -o json |
  jq '.spec.template.spec.containers[0].args = ["ai", "embed"]' | kubectl apply -f -
```

One process works on a dataset at a time, under a database lock that ends with its connection. Running any command again does nothing twice, and a check resumes a release left half done.

## What gets loaded

**Coverage window (ING-22).** Every release listed for last calendar year, this one and later ones; an Admin can choose no earlier year, or up to three. Earlier years load once every dataset has this year's, so they never keep today's prices waiting ([ADR 0066](adr/0066-last-year-by-default.md)). A file that dates itself, such as the current ZIP code file, always counts as this year's, and so does one that holds until the next, such as the anesthesia base units. Where a publisher lists many of those by month or quarter, such as the taxonomy crosswalk, only the newest that has begun does: it is the one in use today, whatever year it names.

**Corrections.** Every check asks whether files already retrieved have changed, in any year, while CMS lists them. A replaced file becomes a new revision beside the old one. So does a file kept without its CPT rows once a license covers them ([data licensing](data-licensing.md#license-pages)). A version CMS replaced before Breaking B first saw it cannot be recovered.

**Which release prices a date.** The published release that covers the date; of two, the one CMS listed later, but an end-of-year ZIP code file before any other, and a release that replaces another for the same period, such as RVU27AR, after it whatever the page order ([decision 0048](adr/0048-releases-that-replace-a-quarter.md)); a correction keeps its original's place and takes back no dates, so one that starts later than the revision in use is held for a person. So a file that takes effect in the middle of a quarter prices the rest of it, and the first file the days before. The files of a release published in parts, such as the procedure-to-procedure (PTP) edit tables, each load as a release of their own and price together, only once every part listed under the whole is published: a part never stands in for the whole (ING-20). Until then the previous whole keeps pricing. Service dates come from the file or its link, never from an assumed quarter, and for a replacing release from the day its own page states it takes effect. A ZIP code file is taken to cover its whole year up to the quarter it names, since [Medicare keeps one for each year](https://www.cms.gov/regulations-and-guidance/guidance/manuals/downloads/clm104c01.pdf) and updates it every quarter (Claims Processing Manual, chapter 1, 10.1.1.1).

**First run.** On an empty database, `ingest check` loads everything in the window that needs no license, and each dataset can be used as soon as it is published. Fee schedules load after the datasets they are checked against.

## Source definitions

Each dataset has a YAML file in `data/sources/`, built into the image: where releases are listed, what a release's link looks like, what its terms allow, and how its files become rows. An unknown or malformed field refuses the whole definition.

| Field | Says |
| --- | --- |
| `version` | Raised with every change; the highest version in use wins |
| `landingPages`, `links` | The pages, where `{year}` in an address stands for this year and the one before, and patterns for the link text, which must match all of it. The text becomes the release name only if it is at most 80 letters, digits, spaces and plain punctuation. A `replaces` group marks a release that replaces the one for the same period, such as RVU24AR or 25CLABQ3V2: it serves where both apply, whatever the page order, and a number in it ranks later replacements, such as RVU18AR1. File addresses are never stored here |
| `catalog` | `dcat` where the landing page is a Data Catalog Vocabulary (DCAT) catalog in JavaScript Object Notation (JSON), such as data.cms.gov's, rather than a web page: each dataset entry whose title matches `links` is a release, with its one comma-separated values (CSV) file ([decision 0043](adr/0043-catalog-discovery.md)). Such a source has no release or license pages. `federalRegister` where it is a search of the Federal Register's public interface: each document whose title matches is a release, and its file is the document's web page on `www.govinfo.gov` ([decision 0078](adr/0078-yearly-values-from-documents.md)) |
| `links.effective` | For link text with no year: a pattern for the date the release takes effect in the text around the link |
| `links.heading` | For link text with no year: a pattern for the date the release takes effect in the nearest heading above the link, such as "October 2026"; bold words the pattern matches count as a heading, as CMS labels older quarters |
| `links.row` | For links in a table of everything a publisher issues, such as CMS's transmittals: a pattern the text of the link's row must have. A list without such a row has nothing new |
| `links.address` | A pattern for the link's address, which must match, giving more values for the name, such as a part number, and the year where neither the link text, `links.effective` nor `links.heading` gives one |
| `links.name` | The release name, built from values the patterns found, where the link text is not a name to show, for example because it quotes codes |
| `links.partOf` | For a release CMS publishes as several files: the name of the whole each file is part of |
| `releasePage` | For releases that each have a page of their own, a pattern for its address |
| `links.fileText` | With `releasePage`: a pattern for the whole text of the file's link on that page, where it is not the release's name, such as "Addendum B - Updated 10/15/2026" on a page for one quarter |
| `links.startsOn` | With `releasePage`: a pattern for the day a replacing release takes effect on its page, such as "rates effective March 9, 2024"; the release covers its period from that day, and a day outside the period, or none, holds it ([decision 0048](adr/0048-releases-that-replace-a-quarter.md)) |
| `licensePages` | The license page addresses CMS is known to use; any other form is held |
| `download` | The smallest and largest plausible file, and `format: text` for a source published as one plain text file rather than a ZIP archive, such as the Census Bureau's: it is read as an archive of that one file, named as in its address, or from the ZIP file an Admin supplies. `page` and `pdf` are for one document, a web page or a Portable Document Format (PDF) file, whose sentences are read |
| `dependsOn` | Other datasets needed to price with this one |
| `readAgainBelow` | For a definition that now reads more of the same files: a release in use that an earlier version of the definition read is downloaded and loaded again at the next check. When the publisher's page no longer lists it, or automatic downloads are off, it stays as it is and a notice says so |
| `requiresLicense` | `nucc` for `provider-taxonomy` only, which is not listed, downloaded or loaded until an Admin confirms Breaking B's notice about National Uniform Claim Committee (NUCC) taxonomy codes on the [license checklist](data-licensing.md#licenses-page). A definition of that dataset without it, or of another dataset with it, is rejected, so an edit cannot drop it |
| `terms` | What [the terms](data-licensing.md#terms-of-each-source) allow, and the words on the page they rest on, read from its `main` element or the part `terms.part` names; `licenseRequired` when even a direct link needs [an accepted license](data-licensing.md#license-pages); `ownLicense` when that page shows a license of the dataset's own rather than the AMA's; `amaLicense` when the publisher shows no license page and the file's CPT rows are kept only while [the AMA license](data-licensing.md#terms-of-each-source) accepted for CMS's other files holds |
| `files` | For each table: the archive member, its format (separated by commas, tabs or ` | `, Excel, Parquet, fixed-width or `words`), where its service dates come from, and its fields. Without it, releases are listed but not loaded |

Service dates come from the text above the column names, every row's quarter, the link's year or quarter, the release's other files, or, for data CMS posts again only when it changes, the link's year, quarter or month onward (`linkYearOnward`, `linkQuarterOnward`, `linkMonthOnward`): until a later release covers the date. `until`, with `linkYear`, ends them before the year does, for a file whose amounts a law gives only part of the year and which does not say so, such as the January to March 2027 anesthesia factors. A table may name one archive member twice, with different columns for different dates; only the entry that covers the release's dates reads it.

A fixed-width file can also have:

| Field | Says |
| --- | --- |
| `layout` | The layout CMS ships beside it, which must agree with the fields and contain the words listed under `says` |
| `records` | Which lines start a row, continue it or belong to another table, by the text at one place. Any other line is an error. Without `first`, every line it does not skip is a row |

A file that older releases lack has `absentBefore`: from that date on, a release without it is held. One that a later file replaced has `absentFrom`: releases for dates from then on lack it. A table may be filled from different files over the years, as long as their dates do not overlap; a release with two files for one table is held. A file with `optional: true` is allowed only for a table that a check reads and no price does, such as the anesthesia shares; a release without it is not held. It takes neither `absentBefore` nor `absentFrom`, nor dates from its text or quarter.

When no file at the top of the release's archive matches, a file's `member` pattern also finds one inside a ZIP archive within it, one level deep, such as the 2027 ambulatory surgical center (ASC) wage index; it is named `outer.zip!inner.csv` in messages. Those inner archives are held in memory, within one size limit for all of them, and their files count toward the limit on files. Copies with the same size and checksum, as some archives repeat in an accessible folder or under the final rule's and the correction notice's names, are read once; copies that differ are an error.

A Parquet file ([decision 0040](adr/0040-parquet-reader.md)) is read like a sheet: its flat columns' names are the header. A file over 100 MiB, or whose footer states more than 10 million cells or 200 MiB uncompressed, is refused before any page is decompressed. An Excel or Parquet file is read only from a release that holds no Level I content.

Any file can also have `placeholder`: a pattern for the stand-ins CMS lists for codes not yet assigned, such as a G followed by letters. Rows holding one are skipped; a value shaped like a Level I or Level II code is never taken for one.

A document read by its `words` ([decision 0078](adr/0078-yearly-values-from-documents.md)) makes one row: each field has a `pattern` for the sentence that states it, with a `value` group. Every place that matches must state the same value, and a `year` field must be the year the release is listed for. Where the document may hold CPT content, only the sentences read are archived. `expectedBy`, a month and day such as `"03-01"`, is when a year's document is out, in the year before with `expectedYearBefore: true`: from then on, **Sources** and **Status** say when none was found, or the one found is not in use, and nothing built in gives the year's amount.

A file with column names can also have:

| Field | Says |
| --- | --- |
| `notes` | How the notes below the last row begin |
| `headerRows` | How many rows the column names take, when names go on below them. 0 for a comma- or tab-separated file without names: each field then gives its column's position in `start`, and `column` names it in messages |
| `ignoreLike` | Patterns for the whole names of unused columns whose names change each release, such as one naming the year |
| `ignoreIfPresent` | Unused columns only some releases have, such as a mark CMS adds in later quarters; `ignore` columns must be in every release |
| `licensedOnly` | The file is read only while an accepted license lets its Level I rows in, and is left out of the filtered copy. A workbook in a release that may hold Level I rows needs it, since a workbook has no copy without them |
| `unnamedMarks` | A pattern for the marks a column without a name may hold, such as an asterisk that a note explains. Any other value in one holds the release |
| `repeatedRowsOnce` | For a file known to repeat a row: a row the same as an earlier one in every cell is read once. Rows with one key and any other difference are still refused, as any repeated key is without it |
| `sheet` | For a workbook with several sheets: the one to read. Without it, a workbook must have one |
| `where` | For a file that keeps superseded rows beside current ones, such as CMS's service groups: the `column` that tells them apart, the value it `is` on the rows to read, and its value on the `others`. Any other value is an error |
| `spread` | For a grid with a column for each place or code: where the column's name and its amount go. Without a license, a column named after a Level I code is left out, name and all. Every column neither mapped nor ignored becomes rows; `none` is what a cell without an amount holds, and `blankIsNone` lets it be empty too. `unlabeledRow` leaves out one row with amounts and nothing else, such as national ones |

Each field of a file has:

| Field | Says |
| --- | --- |
| `column`, `aliases` | Its published names, matched without regard to case or spaces, never by position |
| `pattern` | For a name that states a value changing each release, such as a year or a national rate: a pattern for the whole name. `column` stays its name in messages |
| `after` | For a column published without a name, in a file with column names: the field whose column it follows, such as the ASC addenda's asterisk marks after the code. The header cell must be blank |
| `start`, `length` | Its place in a fixed-width file; `start` alone, its column in a file without column names |
| `value` | A constant the file does not hold, such as the contractor whose fees it lists |
| `fromMember` | A group of the `member` pattern, for a value only the file's name holds, such as a locality |
| `continues` | Its text goes on in the lines that continue the row |
| `type` | `choice`, `code`, `date` (YYYYMMDD), `julianDate` (YYYYDDD), `description`, `modifier`, `money`, `number`, `text`, `year` or `yearQuarter`. A `description` is text that could quote [licensed content](#licensed-content) |
| `blankIsMissing`, `zeroIsMissing`, `notApplicable` | Values that are not amounts. Otherwise a blank is an error, and zero is zero |
| `blankIsNone` | A blank modifier means there is none |
| `leadingZerosDropped` | For a code column saved from a spreadsheet as numbers: a code of 3 or 4 digits is read with its leading zeros back, before Level I rows are recognized |
| `absentBefore` | Files for earlier dates lack the column. The file states its dates, or its own `absentFrom` is no later |
| `values` | For a `choice`, what to store for each published value |

A `code` or `modifier` value loses a trailing byte 0xFF, which three 2026 OPPS Addendum B files leave after two codes and no code has, so a Level I row is still recognized by its code.

Every loaded row keeps its file, archive member and row number, and each file the published name and position of every field.

## Downloads

- Only from `www.cms.gov`, `data.cms.gov` for CMS's [taxonomy crosswalk](bulk-and-edi.md#837p-files) and [Hospital Enrollments](payment-systems/opps.md#release-files), `www.federalregister.gov` and `www.govinfo.gov` for the notice of the [Part B deductible](adr/0078-yearly-values-from-documents.md), `medicare.fcso.com` for [First Coast's fees](payment-systems/contractor-fees.md), and `www.census.gov` and `www2.census.gov` for the Census Bureau's ZIP code areas ([decision 0041](adr/0041-zip-code-areas.md)), over Hypertext Transfer Protocol Secure (HTTPS); each redirect is checked too and stays on the host first asked (a mapping pack's GitHub downloads excepted). A dataset's landing pages, release pages and files stay on the site it is published on; a release whose file is elsewhere is held. An edit cannot add or change a field's constant, its part of the file name or a position in a file without column names; only a mapping pack can. A plain `http://` link to the host of the page that lists it, on the default port, as some CMS pages still write for their license pages, is read over HTTPS; any other is refused.
- One request a second at most, identified as Breaking B, and unchanged files are not sent again.
- A server error or timeout is retried up to three times, waiting as long as CMS asks, up to five minutes.
- The content type, file signature and size must fit. A web page instead of the file is never parsed.
- A transfer that takes over ten minutes is cut off.
- The file's SHA-256 checksum is recorded. It names the archived copy, shows when CMS replaces a file under the same address or lists one file twice, and ties an approval to the file reviewed.
- A missing file is looked for on the landing page again, in case it moved.
- Archives and workbooks are read without unpacking them to disk, with limits on their size and number of files and cells.

## Release lifecycle

```mermaid
stateDiagram-v2
  [*] --> discovered
  discovered --> downloaded
  downloaded --> parsed
  parsed --> validated
  validated --> staged
  staged --> published
  published --> rolled_back
  discovered --> held
  downloaded --> held
  parsed --> held
  validated --> held
  staged --> held
  held --> downloaded : fixed, retried or approved
  held --> rejected : by an Admin, or replaced by the publisher
  discovered --> rejected : same file as another release
```

`discovered` means listed, not downloaded. Every step is recorded with its time, cause and actor. A release loaded on request is tried again at each check as one in the window is. A held release has a reason:

| Reason | Means | Ends when |
| --- | --- | --- |
| `approval` | Every check passed; publication waits by choice | An Admin approves |
| `error` | Something unexpected went wrong, such as a full disk, which the hold names | The next check, which tries again, succeeds |
| `file` | The download failed, or the file is not what it should be | The next check downloads it, CMS replaces it, or a newer source definition reads it |
| `layout` | A column is new, missing or unknown | CMS replaces the file, or a newer source definition reads it |
| `license` | Nobody has accepted the license text CMS shows | An Admin accepts it |
| `link` | The link has a form Breaking B does not know | A newer definition knows it, or CMS changes the link |
| `terms` | The terms are unverified, or their page no longer states the words that permit the use; a new layout alone does not matter | They are verified again |
| `validation` | A [check](#checks) failed | An Admin approves, or what it was compared with changes and it passes |

An approval covers the file reviewed and the failed checks shown. If the release has changed since, or any check then fails in another way, it is held again.

## Checks

A release that fails a check is held: the file cannot be right as read.

| Check | Fails when |
| --- | --- |
| File | It is damaged, or has no rows |
| Structure | A column is new, missing or unknown, or a fixed-width layout differs |
| Values | One cannot be read as its type, is blank where it may not be, has no column name, or a key repeats |
| Dates | They leave a gap after or before another release, or partly overlap one; or the release corrects one that a later release has replaced for some dates |
| References | An ambulance locality is not in the ZIP code file |
| Formula | An [ambulance amount](payment-systems/ambulance.md#formula-check) differs from what the fee schedule formula makes of its row's inputs, or stands in a column that does not apply to its kind of service; or the [anesthesia conversion factors](payment-systems/anesthesia.md#formula-check) do not follow the national factors their columns' names state, or do not fit them under the release's own shares, if it has any; or a [yearly value](adr/0078-yearly-values-from-documents.md) is not the sum of its parts, not in whole dollars for the deductible, not the one built in for its year, or more than 25 percent a year from the one before |

A revision that reads again only files an earlier revision had is not held as correcting dates a later release has taken.

How much a release changes never holds it ([decision 0060](adr/0060-change-checks-report.md)). Each table's rows and amounts are compared with the release in use before it, or a revision with its own earlier revision in use, and each measurement gets a severity. A file that is one part of a release, such as one locality's fees, is compared with the same part only. CMS splits its code pairs by their first code, so each of those files is compared with the earlier pairs in its own range; the one that comes last also answers for the earlier pairs that none of the files has. Its own pairs are judged by their own number, those that no file has by the size of the earlier file that had them, and the worse counts, so a file cut short at an end is noticed as much whichever file comes last, and pairs that only moved to another file are not noticed. An earlier year loaded after a later one, with no release in use before it, is compared with the later one; the rows the later year added are not removals, so they count only toward the critical limit:

| Measurement | Critical | Warning |
| --- | --- | --- |
| Rows | More than 50 percent removed | More than 10 percent removed |
| Extreme amounts | Any amount more than doubles or halves |  |
| Amounts |  | More than 5 percent move over 25 percent, appear or disappear |

Anything else is info, including added rows: CMS's quarterly files are full files that grow. A release before it with no rows in a table has nothing to compare there. The limits are settings, except the 50 percent; [drugs have wider ones](specification/non-functional-requirements.md#design-values), from how much their prices have moved.

The Releases screen shows every measurement with its severity, folded under **Technical details** for one in use, and **In use, changed more than usual** lists the releases that have a critical or warning one. Opened, such a release shows the ten amounts that changed the most, before and now, and, when many rows were gone on the day it was loaded, how many and the first ten, with a link to the publisher's page for the file. An earlier copy whose dates a newer copy of the same file took says **Replaced by a newer copy** and has nothing to decide; only an [estimate priced as published](pricing-explanations.md#as-published-on-a-date) before the newer copy still uses it. Code pairs are counted as pairs, though the checks count rows: one is gone when none of its rows is left, and changed when one is left or came in its place, such as with an end date. One with only a later release to compare with says so, and shows its own amounts first. A critical finding sends the Admins a notice and a webhook message, written in the same transaction that publishes the release, and is noted on the Status screen until an Admin chooses **Dismiss this note** or **Roll back** on the Releases screen, or a corrected revision replaces the release. The release is in use all the while: nothing waits for the Admin ([decision 0072](adr/0072-large-changes-are-a-note.md)). A release held for approval states its critical findings; an Admin who approves it has decided, so no notice follows. These checks find anomalies. They cannot prove that a column still means what it did: a file whose columns shifted but still read prices until it is rolled back.

A release publishes by itself when its layout matches, every check passes, and automatic publication is on.

On the Releases screen, **Approve** is offered for a release held for approval or for a failed check, the holds an approval clears. A release held for its license loads once the license is accepted on the Licenses page, and one held for its layout once its mapping is fixed. Each held release says what went wrong and what happens next, with ingestion's own words one click further, and one button retries every release whose file could not be loaded. **Retry** looks for the file at its publisher first, so it never only repeats the last reading. A release an earlier version held for how much it changes ([decision 0060](adr/0060-change-checks-report.md)) is checked again as now. **Reject** and **Roll back** cannot be undone, so each first says what it does and asks for confirmation: a rejected or rolled-back release is never loaded again, though a corrected one published later is. **Dismiss this note** asks nothing and is done at once, since the release can still be rolled back. Ingestion carries out each other action when it next runs, which the screen calls the next data check; the release's card says what was asked, its buttons wait meanwhile, and the screen reads the releases again until ingestion is done.

Each publication starts a new _bundle_, the set of releases in use. An estimate names its bundle, and an earlier bundle still prices as it did. You can also price [as published on a date](pricing-explanations.md#as-published-on-a-date).

## When CMS changes something

1. **Tolerated:** a moved or renamed file, reordered columns, and known column names. The release publishes if its checks pass, and the alias used is recorded.
2. **Held:** anything else. Admins get a notice; for a layout, also the columns that appeared and disappeared, with the type the mapping expects for each that disappeared, and sample values and the type they look like for each that appeared, except from files that may hold [licensed content](#licensed-content). The Releases screen in administration shows it:

   ![A held release of the ambulance fee schedule on the Releases screen, why it is held, its failed and passed checks, the column that went and the one that came with their types and sample values, and the Reject and Retry buttons.](screenshots/held-release.png)

3. **Fixed,** without artificial intelligence, by a [mapping pack](#mapping-packs) or an Admin's own edit of the definition. An edit must have a higher version, list pages on `www.cms.gov`, never mark files free of Level I content, and never leave a table that prices use without a file on dates it has one for, and waits for an Admin to approve or reject it. On the Sources screen, beside the held release's layout change, an Admin can first try it on that release: ingestion reads the archived file with it and runs every check, changing nothing, and shows what it found. Once approved, the next check reads the held release with it, and the release must still pass every check.
4. **Proposed by AI,** when an Admin asks and AI is on: Microsoft Foundry reads the definition in use and the layout change, without sample values from files that may hold licensed content or any value shaped like a CPT code, and proposes a new list of files and columns, never code. Breaking B puts that list into the definition in use, so pages, links and terms stay as they were, saves it as a waiting edit with what the model was unsure of as comments, and tries it on the held release at once. It is approved or rejected like any edit. On the Releases screen, a release held for its layout shows **Ask Foundry to propose a mapping** while AI is on; the answer lists what the model was unsure of and points to the waiting edit on the Sources screen.

**Supplying the file.** When a release is held because its file cannot be retrieved (CMS refuses the download, for example behind an agreement Breaking B cannot accept, or its link has an unknown form), an Admin can download the file from CMS and supply it on the Releases screen. It is queued like any decision; ingestion reads the terms page again and gives the file the checks a download gets, under the same definition, terms and license. Its provenance records it as imported, with no download address. A release held for its terms or license takes no file until they are verified or accepted, and a dataset whose definition does not mark its files free of Level I content takes one only while a CPT license holds, since the file waits in the database unfiltered.

Each release records how it was adapted and who approved it.

## Licensed content

Some files hold CPT content, which needs a license. The [terms and license](data-licensing.md) decide, in this order:

1. The source's terms are not verified, or the page that states them has changed: held, not downloaded.
2. CMS links the file through a license page, and no Admin has accepted the text it shows: held, not downloaded.
3. The file may hold CPT content that no license covers: downloaded, but only rows with Level II codes are read, loaded and archived, and of those no description with a word that looks like a CPT code. One row that is neither kind holds the release, and nothing of it is archived.
4. Otherwise: read and archived whole. A file that may hold CPT content is also archived as that filtered copy, which serves when the license is withdrawn. Publishing records that the file's Level I rows were loaded (`release.artifact.level_one_published`), so pricing does not take the filtered copy to mean they are missing.

A file of CPT rows only, such as the anesthesia base units, leaves no rows in step 3: its release is held as a `file` problem that says so. Once a license covers them, the next check, or **Retry**, downloads the file again and loads it. CMS's older files, under `/medicare/` rather than `/files/`, have the same license page.

**Removal (CPT-06).** When an Admin removes CPT content, the next `ingest` command deletes, in one transaction, every loaded row whose code or modifier is Level I, every archived original that has a filtered copy, the embeddings of CPT descriptions, and the words and embeddings of document passages that may hold CPT content, then publishes a new bundle, so every replica stops pricing with them. Its outcome, with the counts, is in `release.cpt_removal_outcome`. [CPT content](data-licensing.md#cpt-content)

## CMS documents

Answers about a price will cite CMS's own words (DOC-01): manual chapters, notices, and the notes inside a release. `data/documents/documents.yaml` lists them, and [the inventory](reference/dataset-inventory.md#documents) shows the list. At each check a changed document replaces its last version in `search.document_chunk`, as passages of at most about 4,000 characters that keep to one section of a manual. The record of each version stays: its address, checksum, revision and when it was retrieved. A document that cannot be read leaves a notice, and its last version in use. A document can also be one part of a web page, named in the list by a CSS selector, without the site around it.

**Licensed content (DOC-02).** Manuals quote CPT codes. While CPT content is kept (CPT codes from CMS files, with or without your own AMA file), every passage keeps its words, and one put in use before then gets them at the next check. Otherwise a passage keeps its words only if both are true:

- Somebody searched that section, or that exact file, and recorded it in the list as free of CPT content. The list names the revisions that were searched, so a section CMS changes later is not covered, and a new version of the list withholds every passage until it is read again. The search was not a full reading, so a description with no code near it could be missed.
- A scan finds no word shaped like a CPT code or modifier, and no mention of CPT or its owner. Numbers of laws and notices are allowed.

Any other passage is listed by section and page alone. Either way, a passage that is not surely free of CPT content counts as holding it: it is sent to Foundry, for an answer or an embedding, only under the Foundry line of the AI use of CPT, and an answer uses it only for a channel that serves CPT content (CPT-10). Removing CPT content takes the words and embeddings of those passages again. The documents themselves are not archived.

**Policy changes (AI-06).** The Documents screen in administration lists each kept document with how many passages of its newest version changed. While AI is on, **Analyze changes** sends up to eight changed passages without CPT content, or dental codes unless the ADA license is confirmed, and the list of rules, to Foundry, which says which rules each change may affect and suggests a regression test. The analysis is labeled **AI analysis**, links each passage, and changes nothing: a rule changes only by hand, and a suggested test takes its expected values from CMS sources. **Set aside** removes a reviewed analysis from the list.

## Mapping packs

A pack delivers new source definitions without a new version of the application. It is the file `mapping-pack.zip` of the project's newest GitHub release, beside `mapping-pack.zip.sha256`:

```text
mapping-pack.zip
├── pack.yaml
└── sources/
    └── ambulance.yaml
```

```yaml
# pack.yaml
version: 1
fromApplication: "0.1" # the first version it works with
beforeApplication: "1.0" # the first it does not
```

Each release builds it with `scripts/build/mapping-pack.sh` from `data/mapping-pack/pack.yaml` and every definition in `data/sources/`; a pack can also be released alone, between application releases ([Releases](development.md#releases)). `ingest check` fetches it, checks the checksum, versions and definitions, and keeps definitions newer than those in use; one no newer than the application's own is skipped, so a pack older than the application changes nothing. They wait for an Admin unless **Apply mapping packs** is on. Either way, what they load must pass the same checks. The checksum shows damage; it does not show who made the pack.

## Loading on demand

The catalog (ING-23) lists every release CMS does, with a status: ready to price, available to load, loading, needs Admin review or awaiting license acceptance. One rule decides what a request can do about a date that is not loaded, looking at every dataset it needs:

| Outcome            | When                                                    |
| ------------------ | ------------------------------------------------------- |
| Price              | Everything is loaded                                    |
| Load               | A missing release is listed, and the caller may load it |
| Ask an Admin       | The caller may not load it                              |
| Loading            | It is on its way                                        |
| Needs Admin review | It is held, or its terms are not verified               |
| Not listed         | CMS lists no release for a past date                    |
| Not published yet  | The date is after everything listed                     |

Of several, the lowest in the table is the headline. A paid web lookup is open only if every missing dataset is not listed or needs an Admin to load it.

A request becomes a job that `ingest commands` carries out; later requests for the same release join it, and so does a request for a release an Admin is approving or retrying. Joining adds no job, so it never repeats an Admin's work; a new job is added only for a caller the load rights allow. Every request is audited.

One step loads everything a date needs ([decision 0045](adr/0045-one-click-data-and-grounded-gaps.md)). The rule decides the outcome from the datasets a line reports missing and those they depend on; when the caller may load them, the step also asks for every other dataset the line's payment systems read for the date that the caller may load, such as a hospital's wage index tables or the coding edit tables. A held or refused one of those does not stop the step; the reprice reports it if a line needs it. A line whose code set is missing names no payment system, so the step covers every system that reads the missing data.

In the web app, the **Medicare data** page starts with a year and one button, **Load all 2026 rates** (or the year chosen), which asks for everything of that year not loaded yet. Under it, each dataset says which dates of service it can price, with the files behind them folded. **Load** asks for a release and the releases it needs to price the same dates; **Load year** asks for every release a dataset's year still needs. The year's own button asks for every release of the year, for every payment system, in one step. The catalog in the Representational State Transfer (REST) application programming interface (API) and the Model Context Protocol (MCP) server returns that list for each year as `years`, and a load request that names the `year` instead of release IDs loads all of it, however many releases it holds, and joins those of it already loading. The page follows the load and says when it ends, or why a release was not loaded. The worksheet offers **Load data and reprice** where a result's next step is a load, saying how many releases it loads, and code search offers **Load data for `<date>`** when no code set is loaded for the date and the caller may load one; the REST code search returns those releases as `load`.

## Recovery

| Problem | Do |
| --- | --- |
| Wrong prices published | Roll the release back. The release before it serves again at once; the rows stay for audit |
| Run stopped midway | Nothing: the lock ends with the connection, and the next check resumes. An approval it was carrying out must be given again |
| Database connection lost | Nothing: requests not done stay queued, and the next check resumes |
| Publication failed | Nothing. It is one transaction, so either all of a release is in use or none of it |
| Landing page down or moved | Wait, or edit the definition's landing page. With web lookup on, the Sources screen offers **Search the web for the new page · Paid lookup** for a dataset whose pages cannot be read (AI-15), after a preview of what is sent: Breaking B fetches only candidates on the official sites, holds a license or user agreement page, and proposes a page only if it lists the dataset's releases as its definition reads them. The proposal is a waiting definition version; once approved, the next check reads the new page and validates each file as usual |
| Release held | See [its reason](#release-lifecycle) |

Open notices are in `release.notice`, firing alerts in `ops.alert` ([alerts](specification/operations.md#alerts)), both on the Status page, and every page of the web app shows Admins a banner while held releases need them or notices are open (ING-07, ING-14). A held release that the next check reads again by itself, as after a license is accepted, is left out until then. A check that fails with no notice of its own is named on the Status page until one succeeds. Every step is in `release.release_event`, and failed checks in `release.validation_result`. Anything unexpected makes the command fail, after it has done the rest; a page that cannot be read leaves a notice. Alerts and wider failures: [Operations](specification/operations.md#failures-and-recovery).

**Webhooks ([ADR 0017](adr/0017-notifications.md)).** After each `ingest` command, every notice not yet sent goes to every webhook an Admin registered, as JSON with only its type, kind, dataset, text, time and a link into administration, which needs sign-in. The link starts with the worker's `Notifications__AppUrl`, an `https` address. A notice is marked sent once every webhook took it, or after a day of trying; until then each run sends it again, so a webhook can get it more than once. Notices from before the first webhook are not sent. A webhook that did not take it is named on the command's error output by its host only.

## Settings

An Admin changes these in administration; they are stored as `ingestion` in `ops.setting`, with these defaults. Every field: [Settings reference](reference/settings.md#ingestion).

The Settings page shows what an Admin is likely to change. The applications that may load data, the settings of single datasets, and the limits other than rows removed and what counts as a large change are not on it: they keep their defaults, and change through the REST API or an import.

| Setting                              | Default                 |
| ------------------------------------ | ----------------------- |
| Check every                          | 24 hours                |
| Download automatically               | On                      |
| Publish automatically                | On                      |
| Earlier years to load                | 1                       |
| Apply mapping packs without approval | Off                     |
| Users may load data                  | On, any year            |
| Applications that may load data      | None                    |
| Limits for rows and amounts          | As in [Checks](#checks) |

Publication, earlier years and limits can differ by dataset, and a dataset can be paused. Who may load data takes effect with the API that asks.

## Related

- [Dataset inventory](reference/dataset-inventory.md)
- [Data licensing](data-licensing.md)
- [Database](architecture/database.md)
- [Ingestion specification](specification/ingestion.md)
