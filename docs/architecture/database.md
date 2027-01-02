# Database

How Breaking B uses PostgreSQL. Every column: [Database schema](../reference/database-schema.md). What is still to come: [specification](../specification/database.md).

## Contents

- [Areas](#areas)
- [Tables](#tables)
- [Dates and history](#dates-and-history)
- [Publication and rollback](#publication-and-rollback)
- [Queries and indexes](#queries-and-indexes)
- [Migrations](#migrations)
- [Roles](#roles)
- [Privacy and retention](#privacy-and-retention)
- [Backup and restore](#backup-and-restore)
- [Size](#size)
- [Related](#related)

## Areas

| Schema | Holds |
| --- | --- |
| `release` | Datasets, releases, their files and terms, checks, pricing bundles, notices |
| `ref` | The data that prices: rates and places |
| `staging` | The release being loaded; empty otherwise |
| `ops` | Settings, audit, people's requests, source definitions, accepted licenses, alerts firing in Prometheus |
| `job` | Bulk jobs: their pricing inputs, skipped claims and results, and the 835 fields and report of their payment reconciliations, until deleted or expired |
| `search` | Search data: embeddings, and the descriptions of uploaded CPT files |

Nobody's individual pricing requests are stored.

## Tables

Each line is a foreign key; tables without one are left out.

<!-- generated diagram -->

```mermaid
erDiagram
  "job.job" ||--o{ "job.job_claim" : job_id
  "job.job" ||--o{ "job.job_input" : job_id
  "job.job" ||--o{ "job.job_result" : job_id
  "job.job" ||--o{ "job.job_skipped" : job_id
  "job.job" ||--o{ "job.job_tally" : job_id
  "job.job" ||--o{ "job.reconciliation" : job_id
  "job.job" ||--o{ "job.remittance_file" : job_id
  "job.reconciliation" ||--o{ "job.reconciliation_line" : job_id
  "job.remittance_file" ||--o{ "job.remittance_claim" : job_id
  "ops.alert" ||--o{ "ops.alert_delivery" : alert_id
  "ops.cpt_removal" ||--o{ "release.cpt_removal_outcome" : removal_id
  "ops.cpt_upload" ||--o{ "search.code_explanation" : upload_id
  "ops.cpt_upload" ||--o{ "search.cpt_description" : upload_id
  "ops.definition_version" ||--o{ "ops.release_command" : definition_id
  "ops.license_acceptance" ||--o{ "ops.ai_attestation" : acceptance_id
  "ops.license_acceptance" ||--o{ "ops.cpt_upload" : acceptance_id
  "ops.release_command" ||--o{ "ops.release_import" : command_id
  "ops.release_command" ||--o{ "release.command_outcome" : command_id
  "ops.webhook" ||--o{ "ops.alert_delivery" : webhook_id
  "ref.edit_ptp_series" ||--o{ "ref.edit_ptp_list" : series_id
  "ref.edit_ptp_series" ||--o{ "ref.edit_ptp_pair" : series_id
  "ref.edit_ptp_terms" ||--o{ "ref.edit_ptp_pair" : terms_id
  "release.artifact" ||--o{ "ref.anesthesia_base_units" : artifact_id
  "release.artifact" ||--o{ "ref.anesthesia_conversion" : artifact_id
  "release.artifact" ||--o{ "ref.anesthesia_share" : artifact_id
  "release.artifact" ||--o{ "ref.asc_code_pair" : artifact_id
  "release.artifact" ||--o{ "ref.asc_county_cbsa" : artifact_id
  "release.artifact" ||--o{ "ref.asc_device" : artifact_id
  "release.artifact" ||--o{ "ref.asc_wage_index" : artifact_id
  "release.artifact" ||--o{ "ref.dental_description" : artifact_id
  "release.artifact" ||--o{ "ref.dmepos_area_zip" : artifact_id
  "release.artifact" ||--o{ "ref.dmepos_rural_zip" : artifact_id
  "release.artifact" ||--o{ "ref.drug_not_payable" : artifact_id
  "release.artifact" ||--o{ "ref.edit_add_on" : artifact_id
  "release.artifact" ||--o{ "ref.edit_mue" : artifact_id
  "release.artifact" ||--o{ "ref.edit_ptp_list" : artifact_id
  "release.artifact" ||--o{ "ref.hcpcs_code" : artifact_id
  "release.artifact" ||--o{ "ref.hcpcs_modifier" : artifact_id
  "release.artifact" ||--o{ "ref.hospital_enrollment" : artifact_id
  "release.artifact" ||--o{ "ref.hpsa_zip" : artifact_id
  "release.artifact" ||--o{ "ref.ioce_addon_software" : artifact_id
  "release.artifact" ||--o{ "ref.ioce_code" : artifact_id
  "release.artifact" ||--o{ "ref.ioce_comprehensive" : artifact_id
  "release.artifact" ||--o{ "ref.ioce_device_offset" : artifact_id
  "release.artifact" ||--o{ "ref.ioce_modifier" : artifact_id
  "release.artifact" ||--o{ "ref.ioce_version" : artifact_id
  "release.artifact" ||--o{ "ref.ipps_outmigration" : artifact_id
  "release.artifact" ||--o{ "ref.ipps_wage_index" : artifact_id
  "release.artifact" ||--o{ "ref.level_one_description" : artifact_id
  "release.artifact" ||--o{ "ref.opps_apc" : artifact_id
  "release.artifact" ||--o{ "ref.opps_complexity" : artifact_id
  "release.artifact" ||--o{ "ref.opps_composite" : artifact_id
  "release.artifact" ||--o{ "ref.opps_drug_cost" : artifact_id
  "release.artifact" ||--o{ "ref.opps_hospital" : artifact_id
  "release.artifact" ||--o{ "ref.opps_prior_wage_index" : artifact_id
  "release.artifact" ||--o{ "ref.opps_provider" : artifact_id
  "release.artifact" ||--o{ "ref.opps_rank" : artifact_id
  "release.artifact" ||--o{ "ref.opps_remedy_offset" : artifact_id
  "release.artifact" ||--o{ "ref.opps_special_wage_index" : artifact_id
  "release.artifact" ||--o{ "ref.pfs_gpci" : artifact_id
  "release.artifact" ||--o{ "ref.provider_taxonomy" : artifact_id
  "release.artifact" ||--o{ "ref.rate_ambulance" : artifact_id
  "release.artifact" ||--o{ "ref.rate_asc_ancillary" : artifact_id
  "release.artifact" ||--o{ "ref.rate_asc_surgical" : artifact_id
  "release.artifact" ||--o{ "ref.rate_clfs" : artifact_id
  "release.artifact" ||--o{ "ref.rate_contractor" : artifact_id
  "release.artifact" ||--o{ "ref.rate_dme" : artifact_id
  "release.artifact" ||--o{ "ref.rate_dme_area" : artifact_id
  "release.artifact" ||--o{ "ref.rate_dme_mail_order" : artifact_id
  "release.artifact" ||--o{ "ref.rate_dme_nutrition" : artifact_id
  "release.artifact" ||--o{ "ref.rate_drug" : artifact_id
  "release.artifact" ||--o{ "ref.rate_opps" : artifact_id
  "release.artifact" ||--o{ "ref.rate_pfs" : artifact_id
  "release.artifact" ||--o{ "ref.rate_pfs_qp" : artifact_id
  "release.artifact" ||--o{ "ref.rate_vaccine_administration" : artifact_id
  "release.artifact" ||--o{ "ref.service_group" : artifact_id
  "release.artifact" ||--o{ "ref.yearly_value" : artifact_id
  "release.artifact" ||--o{ "ref.zcta_county" : artifact_id
  "release.artifact" ||--o{ "ref.zip_locality" : artifact_id
  "release.artifact" ||--o{ "ref.zip_plus_four" : artifact_id
  "release.artifact" ||--o{ "release.source_field" : artifact_id
  "release.bundle" ||--o{ "job.job" : bundle_id
  "release.bundle" ||--o{ "release.bundle_release" : bundle_id
  "release.dataset" ||--o{ "ref.edit_ptp_series" : dataset_id
  "release.dataset" ||--o{ "release.notice" : dataset_id
  "release.dataset" ||--o{ "release.release" : dataset_id
  "release.document" ||--o{ "release.document_version" : document_id
  "release.document" ||--o{ "release.notice" : document_id
  "release.document_version" ||--o{ "ops.payment_modifier" : version_id
  "release.document_version" ||--o{ "ops.policy_analysis" : document_version_id
  "release.document_version" ||--o{ "ops.policy_analysis" : previous_version_id
  "release.document_version" ||--o{ "release.payment_modifier_reading" : version_id
  "release.document_version" ||--o{ "search.document_chunk" : version_id
  "release.release" ||--o{ "ops.release_command" : release_id
  "release.release" ||--o{ "ref.anesthesia_base_units" : release_id
  "release.release" ||--o{ "ref.anesthesia_conversion" : release_id
  "release.release" ||--o{ "ref.anesthesia_share" : release_id
  "release.release" ||--o{ "ref.asc_code_pair" : release_id
  "release.release" ||--o{ "ref.asc_county_cbsa" : release_id
  "release.release" ||--o{ "ref.asc_device" : release_id
  "release.release" ||--o{ "ref.asc_wage_index" : release_id
  "release.release" ||--o{ "ref.dental_description" : release_id
  "release.release" ||--o{ "ref.dmepos_area_zip" : release_id
  "release.release" ||--o{ "ref.dmepos_rural_zip" : release_id
  "release.release" ||--o{ "ref.drug_not_payable" : release_id
  "release.release" ||--o{ "ref.edit_add_on" : release_id
  "release.release" ||--o{ "ref.edit_mue" : release_id
  "release.release" ||--o{ "ref.edit_ptp_list" : release_id
  "release.release" ||--o{ "ref.hcpcs_code" : release_id
  "release.release" ||--o{ "ref.hcpcs_modifier" : release_id
  "release.release" ||--o{ "ref.hospital_enrollment" : release_id
  "release.release" ||--o{ "ref.hpsa_zip" : release_id
  "release.release" ||--o{ "ref.ioce_addon_software" : release_id
  "release.release" ||--o{ "ref.ioce_code" : release_id
  "release.release" ||--o{ "ref.ioce_comprehensive" : release_id
  "release.release" ||--o{ "ref.ioce_device_offset" : release_id
  "release.release" ||--o{ "ref.ioce_modifier" : release_id
  "release.release" ||--o{ "ref.ioce_version" : release_id
  "release.release" ||--o{ "ref.ipps_outmigration" : release_id
  "release.release" ||--o{ "ref.ipps_wage_index" : release_id
  "release.release" ||--o{ "ref.level_one_description" : release_id
  "release.release" ||--o{ "ref.opps_apc" : release_id
  "release.release" ||--o{ "ref.opps_complexity" : release_id
  "release.release" ||--o{ "ref.opps_composite" : release_id
  "release.release" ||--o{ "ref.opps_drug_cost" : release_id
  "release.release" ||--o{ "ref.opps_hospital" : release_id
  "release.release" ||--o{ "ref.opps_prior_wage_index" : release_id
  "release.release" ||--o{ "ref.opps_provider" : release_id
  "release.release" ||--o{ "ref.opps_rank" : release_id
  "release.release" ||--o{ "ref.opps_remedy_offset" : release_id
  "release.release" ||--o{ "ref.opps_special_wage_index" : release_id
  "release.release" ||--o{ "ref.pfs_gpci" : release_id
  "release.release" ||--o{ "ref.provider_taxonomy" : release_id
  "release.release" ||--o{ "ref.rate_ambulance" : release_id
  "release.release" ||--o{ "ref.rate_asc_ancillary" : release_id
  "release.release" ||--o{ "ref.rate_asc_surgical" : release_id
  "release.release" ||--o{ "ref.rate_clfs" : release_id
  "release.release" ||--o{ "ref.rate_contractor" : release_id
  "release.release" ||--o{ "ref.rate_dme" : release_id
  "release.release" ||--o{ "ref.rate_dme_area" : release_id
  "release.release" ||--o{ "ref.rate_dme_mail_order" : release_id
  "release.release" ||--o{ "ref.rate_dme_nutrition" : release_id
  "release.release" ||--o{ "ref.rate_drug" : release_id
  "release.release" ||--o{ "ref.rate_opps" : release_id
  "release.release" ||--o{ "ref.rate_pfs" : release_id
  "release.release" ||--o{ "ref.rate_pfs_qp" : release_id
  "release.release" ||--o{ "ref.rate_vaccine_administration" : release_id
  "release.release" ||--o{ "ref.service_group" : release_id
  "release.release" ||--o{ "ref.yearly_value" : release_id
  "release.release" ||--o{ "ref.zcta_county" : release_id
  "release.release" ||--o{ "ref.zip_locality" : release_id
  "release.release" ||--o{ "ref.zip_plus_four" : release_id
  "release.release" ||--o{ "release.adaptation" : release_id
  "release.release" ||--o{ "release.artifact" : release_id
  "release.release" ||--o{ "release.bundle_release" : release_id
  "release.release" ||--o{ "release.layout_diff" : release_id
  "release.release" ||--o{ "release.notice" : release_id
  "release.release" ||--o{ "release.release" : duplicate_of
  "release.release" ||--o{ "release.release_event" : release_id
  "release.release" ||--o{ "release.validation_result" : release_id
  "release.release" ||--o{ "search.code_explanation" : release_id
  "release.release_event" ||--o{ "ops.release_command" : reviewed_event
  "release.terms" ||--o{ "release.artifact" : terms_id
  "release.terms" ||--o{ "release.document_version" : terms_id
  "search.document_chunk" ||--o{ "search.chunk_embedding" : version_id
  "search.embedding_index" ||--o{ "search.chunk_embedding" : index_id
  "search.embedding_index" ||--o{ "search.code_embedding" : index_id
  "search.embedding_index" ||--o{ "search.licensed_code_embedding" : index_id
  "search.fetched_page" ||--o{ "search.lookup_finding" : page_id
```

<!-- end -->

Each payment system has its own rate table, because their columns differ. Every row of `ref` names its release, file, archive member and row number. The procedure-to-procedure coding edits are the exception, since each quarter's table repeats nearly all of the last one: `ref.edit_ptp_pair` has each edit once, with the first list that has it and the first later one that does not, and the view `ref.edit_ptp` shows each release its rows ([ADR 0086](../adr/0086-coding-edit-pairs-stored-once.md)). Its row number is that of the first file loaded with the edit. `release.source_field` adds the published name and position of each field, once for each file.

## Dates and history

- `service_dates` says which dates of service a row or release covers. An exclusion constraint, or for ZIP codes a primary key, refuses two rows for the same thing and date in one release.
- A correction is a new release with its own rows. Nothing published is changed or deleted, except that a coding edit pair is marked ended by the first later list without it ([ADR 0086](../adr/0086-coding-edit-pairs-stored-once.md)), and that rows a withdrawn license covers are removed.
- `published_at` is when Breaking B put a release in use; `publisher_date` is the publisher's date, where stated. `release.active_releases(cutoff)` gives the releases in use and the dates each prices, now or as the publisher had them on a date.
- A missing amount is `NULL`, never zero. `not_applicable` lists the fields a file marks so.
- The steps of a release, its checks and its bundles can be added to, not changed: ingestion's role has no right to.

## Publication and rollback

1. Copy a file into its own `staging` table, without indexes, using binary `COPY`.
2. Check it, then build indexes.
3. In one transaction: move the rows into `ref` (of the coding edits, only what the last list did not have), mark the release published, add a bundle and notify listeners on `pricing_bundle`.

A **bundle** is the set of releases in use at one moment, each with the dates of service it prices (`serves`), so that one release prices each date. The newest bundle is current. Readers stay with one bundle, so they never see half a release. A rollback adds a bundle without the bad release.

## Queries and indexes

Data access is [Dapper](https://github.com/DapperLib/Dapper) over Npgsql, with hand-written SQL (Structured Query Language), in one folder of each module, and parameters for every value. A table or column name that varies comes from a fixed list in the code.

An index needs a query that uses it. `QueryPlanTests` runs the reads of one release among many through `EXPLAIN (ANALYZE)` and fails on a sequential scan. The indexes of the constraints above serve them all, except code search.

Code search (SRCH-01) has its own indexes on `ref.hcpcs_code`, because the [load test](scaling.md#load-test-results) measured search above its target and the query plan showed each search reading and stemming every code of the release. Its query runs one lookup per kind of match, within the release serving the date, and scores only those rows:

| Match | Index |
| --- | --- |
| The code, or its start | B-tree on `code` with `text_pattern_ops` |
| Words of the descriptions | Generalized inverted index (GIN) on the stored `search_words` text-search vector |
| Similar words, such as a misspelling | GIN trigram index on the long description, else the short one |

Similar words are looked for only while the other kinds left room among the 20 results, since they are the slowest to find. `SearchPlanTests` runs the search's own query for each kind of match over ten synthetic releases and fails on a sequential scan of `ref.hcpcs_code`.

CPT descriptions, uploaded (CPT-03) in `search.cpt_description` and CMS's (CPT-02) in `ref.level_one_description`, are searched in the same ways by one query, each table through its own indexes: a B-tree on `code` with `text_pattern_ops`, a GIN index on `search_words`, and a GIN trigram index on the text. A kind of match is looked for only while the kinds ranked before it left room among the 20 results, and similar words not at all for a query of common words only, such as _with_. `SearchPlanTests` runs that query over two synthetic uploads and two synthetic releases of 9,999 codes, three rows a code in each, and fails on a sequential scan. An upload's rows wait in the GIN indexes' pending lists until autovacuum merges them; until then, a search may read every row.

Codes found by their service group (`ref.service_group`) are read through a GIN index on the words of the group's name, then each code through the B-tree on `code` of its own table; `SearchPlanTests` checks both.

Search by meaning finds descriptions through hierarchical navigable small world (HNSW) indexes, on `search.code_embedding` for Level II and `search.licensed_code_embedding` for CPT: the 200 closest texts of each, then the codes they describe on the date searched. PostgreSQL may read every text instead while there are few. `SearchPlanTests` fails when a query cannot use its index, or when the index finds under 90 percent of the 200 closest of 6,000 or more synthetic texts. Dental descriptions, about a thousand, are compared one by one. In the development container, with 17,007 Level II texts from CMS's files and made-up vectors, finding the codes took 57 ms with the index and 474 ms without it (medians, 2026-12-31).

Pricing reads a job's claims a page at a time, each page bounded by its first and last claim, so it is read through the primary key. A file just uploaded is not in the table's statistics yet, and a page found any other way could read the whole file each time; `JobPlanTests` checks a page of such a file. The earlier claims of the same patient are found for a page the same way, each step in its own lateral query, so PostgreSQL cannot join the page to the whole file; `JobPlanTests` checks that query too.

A payment reconciliation report is numbered in its order, the most money to check first, in the transaction that completes it, then paged in row order, filtered by status, by kind or by code (RCN-05). In the development container, numbering 200,000 synthetic rows of about 2 kB took 9.2 seconds once, in the worker, and reading a page after it 2 ms; ordering each page by difference instead would sort the whole report every time. A rare status, kind or code would otherwise read every row of the job before a page fills, so `job.reconciliation_line` has a B-tree index on each of `(job_id, status, row_number)`, `(job_id, kind, row_number)` and `(job_id, code, row_number)`. `ReconciliationPlanTests` runs the page query over three synthetic reports of 20,000 rows, filtered by a status, a kind and a code that 1 row in 100 has, and fails unless each reads its index.

## Migrations

Plain SQL scripts in `src/BreakingB.Database/Migrations`, applied in order by `BreakingB.Worker migrate`, one runner at a time. A published script is never edited, and a release only adds, so the version before it keeps working ([ADR 0007](../adr/0007-migrations.md), an architecture decision record); the one exception is [ADR 0086](../adr/0086-coding-edit-pairs-stored-once.md). Run `make docs` after adding one.

## Roles

The migrations create roles that cannot sign in; each running unit's login is a member of those it needs.

| Role | May |
| --- | --- |
| `app_reader` | Read `release`, `ref` and `search`; of the `ops` settings, only whether Current Procedural Terminology (CPT) content is enabled, through the view `release.cpt_content`, and the confirmed payment modifiers while it is, through the view `release.payment_modifier`; never the modifiers read from CMS's manuals |
| `ingestion_writer` | Write `release`, `staging`, `ref` and `search`, except uploaded CPT descriptions, which it reads to embed them; add source definitions, audit entries and first confirmations of payment lists to `ops`; read and delete the files Admins supply |
| `jobs_writer` | Write `job` |
| `ledger_writer` | Record artificial intelligence (AI) usage and evaluation scores, and take web lookup slots in `ops` |
| `migrator` | Nothing yet; later, change the schema |
| `ops_reader` | Read `ops`, except the audit log |
| `ops_writer` | Write settings, requests and trials, definitions and their rejections, license acceptances and withdrawals, AI attestations, CPT uploads and removals, payment modifier confirmations, webhooks, supplied files and the alerts it reads from Prometheus; count requests and keep idempotency keys; add to the audit log; write `search` |
| `queue_reader` | Read only the columns that count waiting bulk jobs, payment reconciliations and data requests, and whether search by meaning is due, for the autoscaler: never an owner, a file name or a result |
| `people_reader` | Read `release`, `ref`, `search` and the `ops` records of settings, decisions, licenses, removals and the audit log; never `job`, request counters, idempotency keys, load requests, CPT descriptions, payment modifiers, webhook addresses or supplied files |

The web application asks and ingestion acts: a request to approve or roll back is a row in `ops.release_command`, so nothing that faces the web can change a price. [Which unit has which roles](../specification/database.md#roles).

## Privacy and retention

Protected health information can only ever be in `job`, whose rows will expire after 24 hours by default ([ADR 0009](../adr/0009-upload-privacy.md)). `ops` holds the identities of people who change things. The AI usage ledger in `ops` keeps what each call to Foundry used and how it ended, never its prompt, its reply or who asked. Request counters (an unlogged table, lost on a crash) go two hours after their window; idempotency keys, which keep a hash of the request and never the request, go when they expire. Releases and audit entries are kept.

`level_one` in `ref.drug_not_payable` and `ref.rate_drug` marks rows that are CPT content, so that they can be removed ([Data licensing](../data-licensing.md)).

## Backup and restore

Prices can be loaded again from the archived files or the publisher, as long as it still lists them. The rest needs a backup: the Azure deployment keeps PostgreSQL backups for 7 days, for a point-in-time restore ([operations](../specification/operations.md#backup-and-restore)). Before a restored database is used, `restore prepare` deletes every job and turns CPT content off, and an `ingest` run removes that content ([restore runbook](../runbooks/restore.md)).

## Size

One measurement: with 2026 and 2027 data and two quarters of coding edits, the database was 1.3 GB, the coding edit pairs 475 MB of it ([ADR 0086](../adr/0086-coding-edit-pairs-stored-once.md)). Not measured with more years. Reference tables are not partitioned ([ADR 0020](../adr/0020-partitioning.md)); connection budgets are [specified](../specification/database.md#connections).

## Related

- [Database schema](../reference/database-schema.md)
- [Data pipeline](../data-pipeline.md)
- [ADR 0006: PostgreSQL](../adr/0006-postgresql.md)
