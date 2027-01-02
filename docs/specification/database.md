# Database

The PostgreSQL schema: areas, main tables, effective dating, publication and roles. What is built: [Database](../architecture/database.md), with the generated [schema](../reference/database-schema.md) authoritative for columns.

Abbreviations: Centers for Medicare & Medicaid Services (CMS), Current Procedural Terminology (CPT), hierarchical navigable small world (HNSW), National Correct Coding Initiative (NCCI), protected health information (PHI), Structured Query Language (SQL).

## Contents

- [Areas](#areas)
- [Releases and reference data](#releases-and-reference-data)
- [Rates and rules](#rates-and-rules)
- [Operations and jobs](#operations-and-jobs)
- [Publication](#publication)
- [Indexes](#indexes)
- [Roles](#roles)
- [Connections](#connections)
- [Entry points](#entry-points)
- [Related](#related)

## Areas

One PostgreSQL schema per area (DB-01). There is no table of people's pricing requests.

| Schema | Holds | Kept |
| --- | --- | --- |
| `release` | Datasets, releases, artifacts, documents, terms, validation, bundles | Always; history is never overwritten |
| `ref` | Codes, modifiers, geography, rates, edits | Per release |
| `staging` | The release being loaded | Until published or rejected |
| `ops` | Settings, audit, attestations, mappings, proposals, rate-limit counters, AI ledger | Settings and audit always; counters per window |
| `job` | Bulk jobs, pricing inputs, results | 24 hours by default (ADM-09) |
| `search` | Embeddings, document chunks, plain-language explanations, lookup findings | Until replaced, expired or removed |

## Releases and reference data

```mermaid
erDiagram
  DATASET ||--o{ RELEASE : has
  RELEASE ||--o{ ARTIFACT : "loaded from"
  ARTIFACT }o--|| TERMS : "governed by"
  RELEASE ||--o{ VALIDATION_RESULT : checked
  RELEASE ||--o{ ADAPTATION : "adapted by"
  RELEASE ||--o{ RELEASE_EVENT : "moves through"
  BUNDLE ||--o{ BUNDLE_RELEASE : contains
  RELEASE ||--o{ BUNDLE_RELEASE : "member of"
  RELEASE ||--o{ CODE : defines
  CODE ||--o{ DESCRIPTION : "described by"
  RELEASE ||--o{ MODIFIER : defines
  RELEASE ||--o{ ZIP_LOCALITY : maps
  RELEASE {
    uuid id PK
    text dataset_id FK
    text name
    text status
    daterange service_dates
    date publisher_date "null when none is stated"
    timestamptz first_observed_at
    timestamptz published_at
  }
  ARTIFACT {
    uuid id PK
    text file_name
    text landing_url
    text download_url
    text sha256
    text filtered_sha256 "when CPT rows were removed"
    uuid terms_id FK
    text supplied_by "download or import queue"
  }
  CODE {
    uuid release_id FK
    text code
    daterange valid
    text coverage_indicator
    int source_row
  }
  DESCRIPTION {
    text code
    text source
    text type
    text body
    boolean level_one
  }
  ZIP_LOCALITY {
    text zip
    text plus_four
    text contractor
    text locality
    text state
    text rural_indicator
    daterange valid
  }
```

Every reference row also records its artifact, archive member or worksheet, and row (EXP-03); the diagram shows it once. Field names and positions live in the mapping version, not on each row. `level_one` rows are what CPT removal deletes (CPT-06).

## Rates and rules

Each payment system has its own rate table, because their columns differ and one wide table would be mostly empty.

| Table | Key, within a release | Main values | From |
| --- | --- | --- | --- |
| `rate_dme` | code, modifiers, state | Amount, rural amount, category | R1 |
| `rate_dme_area` | code, modifiers, former competitive bidding area | Amount | R1 |
| `rate_dme_mail_order` | code, modifiers | Amount, for diabetic testing supplies | R1 |
| `rate_dme_nutrition` | code, modifiers, state | Amount and rural amount for parenteral and enteral nutrition | R1 |
| `rate_ambulance` | code, contractor, locality | Urban, rural and super-rural amounts | R1 |
| `drug_not_payable` | code | Drugs Part B does not pay for | R1 |
| `rate_drug` | code | Payment limit, coinsurance percentage, dosage | R1 |
| `rate_pfs`, `pfs_locality`, `pfs_factor` | code and component; locality; participant status | Relative values, indicators; indices; factors | R2 |
| `anesthesia_base`, `anesthesia_factor` | code; locality and participant status | Base units; factors | R2 |
| `rate_lab` | code | Rate | R2 |
| `rate_contractor` | code, contractor, locality, rate type | Amount | R2 |
| `edit_pair`, `edit_unit`, `edit_addon` | code pair; code and setting; add-on code | Indicators, limits, primary codes | R2 |
| `rate_asc` | code | Rate, indicators | R3 |
| `rate_opps`, `apc`, `hospital`, `wage_index` | code; group; certification number; area | Status, rate, copayment, index | R3 |
| `yearly_value` | name | An amount a document sets for a year: the Part B deductible, the laboratory rate per mile and its parts | R1, R2 |
| `zip_designation` | ZIP code, kind (rural, former bidding area, shortage area) | Area, dates | R1, R2 |

Coinsurance, sequestration and the limit on insulin's coinsurance are not here: they come from law and notices, not files, so each is a dated, cited entry in `data/rules/policy.json`, built into the engine. The deductible and the laboratory rate per mile are there too; an amount in `yearly_value` is used before them on the days it covers ([decision 0078](../adr/0078-yearly-values-from-documents.md)).

**Effective dating (DB-02).** Service dates are a `daterange`. An exclusion constraint over release, key and dates refuses two rates for one date:

```sql
EXCLUDE USING gist (release_id WITH =, code WITH =, area WITH =,
                    modifiers WITH =, service_dates WITH &&)
```

A correction is a new release with its own rows. A missing amount is `NULL`; zero is stored only where the layout defines it (ING-05).

## Operations and jobs

```mermaid
erDiagram
  SETTING ||--o{ AUDIT_ENTRY : "changes logged in"
  LICENSE_TEXT ||--o{ ATTESTATION : accepted
  MAPPING_VERSION ||--o{ PROPOSAL : "may come from"
  JOB ||--o{ JOB_INPUT : "prices"
  JOB ||--o{ JOB_CLAIM : "locates and links"
  JOB ||--o{ JOB_SKIPPED : "lists"
  JOB ||--o{ JOB_RESULT : produces
  JOB ||--o{ REMITTANCE_FILE : "has attached"
  REMITTANCE_FILE ||--o{ REMITTANCE_CLAIM : holds
  JOB ||--o| RECONCILIATION : "is reconciled by"
  RECONCILIATION ||--o{ RECONCILIATION_LINE : reports
  BUNDLE ||--o{ JOB : pins
  JOB {
    uuid id PK
    text owner "user or application identity"
    text format "csv, 837p or 837i"
    text state
    boolean provisional
    bigint bundle_id FK
    int lease_number
    timestamptz lease_expires
    int attempts
    int remittance_files_started "numbers 835 files"
    bytea upload_key "random, per job"
    bytea upload_digest "keyed by upload_key"
    timestamptz expires_at
  }
  JOB_INPUT {
    uuid job_id FK
    int claim
    int line
    text control_number "treated as PHI"
    jsonb fields "approved pricing inputs only"
    jsonb original_fields "where the user edited"
    jsonb flag "why the line needs review"
  }
  JOB_CLAIM {
    uuid job_id FK
    int claim
    text patient_state
    text patient_zip
    text service_zip
    boolean service_at_billing
    text pickup_zip
    int patient "counts from 1 in the job"
    int provider "counts from 1 in the job"
    boolean unlinked
  }
  JOB_SKIPPED {
    uuid job_id FK
    int claim
    text position
    text reason
    text control_number "PHI; 837 only, for matching remittances"
    boolean other_insurer "nothing to correct"
  }
  JOB_RESULT {
    uuid job_id FK
    int claim
    int line
    text status
    boolean flagged
    boolean claim_flagged "any line of the claim"
    text reason
    text payment_system
    text charge_review
    text date_basis
    date reference_date "provisional only"
    numeric allowed
    jsonb result
  }
  REMITTANCE_FILE {
    uuid job_id FK
    int file
    timestamptz attached_at
    jsonb payments "total payment and provider-level adjustments"
    int claims_read
    int claims_skipped
    bytea digest "keyed by upload_key"
  }
  REMITTANCE_CLAIM {
    uuid job_id FK
    int file FK
    int claim
    text control_number "treated as PHI"
    jsonb fields "the fields reconciliation uses"
    jsonb skipped "position and reason"
  }
  RECONCILIATION {
    uuid job_id PK
    uuid run "new after a delete"
    text state
    date published_as_of
    int lease_number
    timestamptz lease_expires
    int attempts
  }
  RECONCILIATION_LINE {
    uuid job_id FK
    int row_number
    text kind
    text status
    jsonb result
  }
```

A worker's write commits only if, in the same transaction, its lease number is current, the lease has not expired and the job is still running (BULK-10). An idempotency key, kept in `ops`, is unique for its owner and held by one attempt at a time; an upload's job becomes reviewable or queued in the transaction that records it under the key (API-03). The view `job.waiting` counts queued jobs and running jobs whose lease expired, and the same for the payment reconciliations of complete jobs, for the autoscaler (BULK-04). An 835 attached to a job keeps only the fields [ADR 0009](../adr/0009-upload-privacy.md#decision-outcome) lists for it; a reconciliation runs under its own lease, and a new file or cutoff starts it again with a new lease number ([ADR 0042](../adr/0042-payment-reconciliation.md)). A reconciliation deleted and attached again gets a new `run`, which its leases carry too, and its 835 files never reuse a deleted file's number, so a worker or reader of the deleted one writes nothing into it. An 837P claim keeps the ZIP codes that locate its lines ([ADR 0027](../adr/0027-claim-locations.md)) and the numbers of its patient and billing provider, which count from 1 within the job and link claims for rules that span them (EDI-14); `unlinked` marks a claim that could not be matched reliably. The identifiers themselves are never stored ([ADR 0009](../adr/0009-upload-privacy.md#linking-claims)).

## Publication

1. Load into `staging` with binary `COPY`, without indexes.
2. Validate, then build indexes.
3. In one transaction: attach the rows to `ref`, mark the release published and create a bundle, which records the dates of service each release prices. Of two that cover a date, the one listed later does, or an end-of-year file.
4. Notify the `api` pods, which load the new snapshot and swap it; they also poll, in case a notice is lost.

A reader uses one bundle throughout, so it never sees half a release. Rolling back publishes a new bundle without the bad release; the release's rows stay for audit.

## Indexes

Added only with a query-plan test that fails without it (DB-03). Expected:

| Query | Index |
| --- | --- |
| Rate by code, place and date | Composite, plus the exclusion constraint's own |
| Code and description search | Trigram and full-text |
| Semantic search | HNSW over vectors of one model version |
| ZIP code to locality | ZIP code and date |
| NCCI pair by date | Code pair and date |
| Next job | Partial: queued, or running with an expired lease |
| Reconciliation rows by status or kind | Job, status or kind, and row number |

## Roles

| Role | May |
| --- | --- |
| `app_reader` | Read `release` and `ref` |
| `ops_reader` | Read `ops` (settings, attestations, mappings) |
| `ingestion_writer` | Write `release`, `staging`, `ref` and `search` (documents and embeddings); add mapping packs, audit entries and first confirmations of payment lists to `ops`; read and delete the files Admins supply |
| `jobs_writer` | Write `job` |
| `ops_writer` | Write `ops` and `search`; add audit entries, never change them |
| `ledger_writer` | Add to the AI usage ledger and evaluation scores, and take web lookup slots in `ops` |
| `migrator` | Change the schema; used only by the migration Job |
| `queue_reader` | Read the counts of waiting bulk jobs and data requests, column by column, and whether search by meaning is due; used only by the autoscaler (KEDA) |
| People, through `db-connect.sh` | Read everything except `job` and webhook addresses |

`ops_reader`, `ops_writer` and `ledger_writer` are added to the list in DB-06, so the API can save settings without being able to change prices.

| Unit | Roles |
| --- | --- |
| `api` | `app_reader`, `ops_reader`, `ops_writer`, `jobs_writer`, `ledger_writer` |
| `worker` | `app_reader`, `ops_reader`, `jobs_writer` |
| `ingest` | `app_reader`, `ops_reader`, `ingestion_writer`, `ledger_writer` |
| `migrate` | `migrator` |
| `scaler` (KEDA) | `queue_reader` |

**Admin actions on data.** For approve, reject, keep, roll back and CPT removal, `api` records the decision and its audit entry in `ops`; an `ingest` Job then carries it out, so no web-facing process can write prices itself. Withdrawing CPT permission takes effect at once, because every unit checks it in `ops` before serving, processing or sending. Deletion follows: `ingest` removes reference data, embeddings, findings and archives; a background task in `api` removes job data holding CPT content, and proposals and mapping samples in `ops`.

**Expired jobs** are refused the moment they expire, and the same background task deletes them every few minutes, one `api` pod at a time. It does not depend on workers, which may be at zero.

## Connections

A budget per size preset (SCL-12), set by the Helm chart's connection pools and checked against it by `scripts/build/check-connection-budget.mjs`, far below the [server's user connection limit](https://learn.microsoft.com/azure/postgresql/configure-maintain/concepts-limits) (retrieved 2026-12-08):

| Use | Small | Standard | Large |
| --- | --- | --- | --- |
| API pods at their maximum, 15 each | 3 pods: 45 | 6 pods: 90 | 12 pods: 180 |
| Workers at their maximum, 5 each | 2: 10 | 5: 25 | 10: 50 |
| Ingestion runs, 3 each (checks, data requests, embedding), and migration, 3 | 12 | 12 | 12 |
| Autoscaler, administration, spare | 15 | 15 | 15 |
| **Total** | **82** | **142** | **257** |
| Server and its limit | B2s: 414 | D2ds_v5: 844 | D4ds_v5: 1,703 |

The smallest server, B1ms, allows only 35, so it is not a preset. So there is no PgBouncer ([ADR 0006](../adr/0006-postgresql.md), an architecture decision record).

## Entry points

The database stands behind every entry point except EP-12 (deployment) and EP-16 (local AI setup, artificial intelligence), which never read it. EP-14 is the only direct access by a person.

## Related

- [Architecture](architecture.md)
- [Ingestion](ingestion.md)
- [Dataset inventory](dataset-inventory.md)
