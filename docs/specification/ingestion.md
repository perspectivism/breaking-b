# Ingestion

How files from the Centers for Medicare & Medicaid Services (CMS) become prices: discovery, loading, change handling and on-demand loads. Which files: [Dataset inventory](dataset-inventory.md).

Abbreviations: American Medical Association (AMA), architecture decision record (ADR), artificial intelligence (AI), Current Procedural Terminology (CPT), Hypertext Transfer Protocol Secure (HTTPS).

## Contents

- [Release lifecycle](#release-lifecycle)
- [One run](#one-run)
- [Source definitions and mappings](#source-definitions-and-mappings)
- [Validation](#validation)
- [When CMS changes something](#when-cms-changes-something)
- [Terms and CPT content](#terms-and-cpt-content)
- [Loading on demand](#loading-on-demand)
- [CMS documents](#cms-documents)
- [Entry points](#entry-points)
- [Related](#related)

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
  discovered --> held : terms, license or missing file
  downloaded --> held : wrong or failed file
  parsed --> held : unmatched layout
  validated --> held : failed check
  staged --> held : approval needed
  held --> discovered : retry
  held --> downloaded : retry
  held --> parsed : mapping fixed
  held --> validated : check fixed
  held --> staged : approved
  held --> rejected
  rejected --> [*]
```

Whatever happens to a new release, the last published one keeps serving. Each transition is recorded with its time, cause and actor.

## One run

```mermaid
sequenceDiagram
  participant T as Schedule or load request
  participant I as Ingestion
  participant W as CMS site
  participant B as Archive
  participant D as PostgreSQL
  participant A as Admin
  T->>I: Check a dataset
  I->>D: Take the dataset's lock
  I->>W: Read the landing page
  I->>I: Match links to the source definition
  I->>D: Compare recorded terms
  alt terms unverified, changed or not accepted
    I->>D: Hold
    I->>A: Notify
  else permitted
    I->>W: Download over HTTPS from an allowed host
    I->>I: Check type, signature, size, checksum
    I->>B: Archive, filtered if CPT is not licensed
    I->>D: Copy into staging
    I->>I: Validate
    alt all pass and policy allows
      I->>D: Build indexes, publish in one transaction
    else
      I->>D: Hold
      I->>A: Notify with the layout diff
    end
  end
  I->>D: Release the lock
```

On a failed download: a 404 or 410 rediscovers the file; a transient error retries with backoff; anything else holds the release (ING-21). Rerunning any stage changes nothing already done.

## Source definitions and mappings

Both are versioned data in `data/sources/`, checked against a schema, and together form the mapping pack. The shape, for the drug file:

```yaml
dataset: part-b-drugs
landingPages:
  - https://www.cms.gov/medicare/payment/part-b-drugs/asp-pricing-files
links:
  text: "<month> <year> ... payment limit" # pattern; set in B2
  formats: [zip]
licensePage: "/license/ama?file=<path>"
serviceDates: { from: stated, where: [link-text, file] } # never assumed from the quarter
revisions: latest-published
terms:
  route: direct
  verified: null # held until recorded (ING-20)
  levelOneContent: present
mapping:
  match: by-name
  fields:
    code: { column: "HCPCS Code", aliases: [], type: code }
    paymentLimit:
      {
        column: "Payment Limit",
        aliases: [],
        type: money,
        blank: missing,
        zero: missing,
      }
```

Column names here show the shape only; B2 takes them from the file. Columns match by name, ignoring case and spaces, never by position. Fixed-width files match the layout CMS publishes.

## Validation

| Check | Holds when |
| --- | --- |
| File | Type, signature or size is not what the definition expects |
| Structure | A column is new, missing or unknown |
| Types | A value does not parse; a blank would become zero |
| References | A code, locality or state is unknown |
| Dates | A gap or overlap with the release before |
| Change | Row counts or amounts move beyond the [publication bounds](non-functional-requirements.md#design-values) |
| Sample | An independent CMS sample, where one exists, disagrees |
| Formula | A published amount cannot be reproduced where [A1 showed it can](../payment-systems/anesthesia.md#formula-check) |

These detect anomalies; they do not prove that a column still means the same thing.

## When CMS changes something

| Layer | What changed | What happens |
| --- | --- | --- |
| 1 Tolerate | A file moved; columns reordered or renamed to a known alias | Publishes automatically if every check passes |
| 2 Hold | Anything else | Held; the Admin sees a layout diff, without CPT content unless licensed |
| 3 Recover |  | A mapping pack from the project, the Admin's own edit, or a Foundry proposal, each validated in staging. Edits and proposals always need approval; a pack needs it unless an Admin lets validated packs apply automatically |

Layer 3 never needs Foundry. Each fix records its source, approver and checks (ING-18).

## Terms and CPT content

Permission comes from recorded terms, never from how a file is linked.

| Situation | Action |
| --- | --- |
| Terms unverified or changed | Held; not downloaded |
| Terms require a license nobody accepted | Listed as awaiting acceptance |
| Accepted, and the page shows the accepted text | Downloaded automatically |
| Permitted without a license, but holds CPT rows | Rows dropped while parsing; only the filtered copy and both checksums kept |
| The site needs an agreement Breaking B cannot accept | An Admin who accepted it supplies the file through the import queue |

CMS also links some older files through `/apps/ama/license.asp?file=`, which ING-21 does not name. That pattern is added to the source definitions for drugs and surgical centers in B2, under the same path and terms checks.

**Preliminary drug files:** proposed to wait for the final file, because ING-22 loads final files only.

## Loading on demand

The catalog lists every release discovery finds, loaded or not (ING-23). For a request whose date is not covered, one rule looks at **every** release it needs:

```mermaid
flowchart TD
  q[Releases needed for this request] --> l{All loaded?}
  l -->|yes| price[Price]
  l -->|no| pub{Is a covering release listed?}
  pub -->|no, future period| np[Not published yet]
  pub -->|no, past date| alt[Other alternatives, including a paid rate lookup]
  pub -->|yes| held{Any held or awaiting a license?}
  held -->|yes| rev[Needs Admin review, naming it]
  held -->|no| loading{Any already loading?}
  loading -->|yes| join[Loading: join that job]
  loading -->|no| may{May this caller load them all?}
  may -->|yes| load[Load data and reprice]
  may -->|no| hand[Hand off to an Admin]
```

The diagram gives the headline; each missing release keeps its own state. A paid rate lookup is allowed only if **every** missing release permits it: no release listed for a past date, or the Admin handoff.

## CMS documents

Documents that ground AI answers (DOC-01), loaded in B3:

- Claims Processing Manual chapters 1, 4, 12, 14 to 18, 20 and 23
- The readme and record layout inside each dataset's archive
- The final rules and Medicare Learning Network articles that the [payment system documents](../payment-systems/physician-fee-schedule.md#sources) cite

**Classifying CPT content (DOC-02), proposed.** A chunk is _absent_ only if its document has been reviewed and recorded as free of CPT content **and** a scan for CPT-shaped strings finds none in the chunk. A scan alone cannot find descriptors, so an unreviewed document is _unknown_, which counts as containing it.

## Entry points

This design covers EP-09 (schedule and loads), EP-10 (inbound files), EP-15 (mapping packs) and EP-17 (catalog); approvals arrive through EP-06, and load requests also through EP-02, EP-07 and EP-08. The other [entry points](../../specs/02-application/spec.md#3-canonical-entry-points) do not bring in CMS data.

## Related

- [Database](database.md)
- [Dataset inventory](dataset-inventory.md)
- [Failures and recovery](operations.md#failures-and-recovery)
