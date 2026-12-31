-- CMS publishes the whole table of procedure-to-procedure (PTP) edits every quarter, and almost every row is the last
-- quarter's again. Each row is now stored once, with the first list that has it and the first later one that does not, so
-- a new quarter writes only what CMS added or ended, and taking a quarter out of use writes none of them (ADR 0086, DB-03).
--
-- ref.edit_ptp becomes a view of the same columns, a release at a time, so everything that reads it, the version before
-- included, reads what it did.
--
-- Locks: a load of coding edits waits while the rows are converted; pricing goes on until the view takes the table's place.

-- The files CMS splits a table into change by themselves: each is a series of lists of its own.
CREATE TABLE ref.edit_ptp_series (
  id smallint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  dataset_id text NOT NULL REFERENCES release.dataset,
  part text NOT NULL,
  UNIQUE (dataset_id, part)
);

-- One release's list: a quarter's file. Lists are numbered as they are loaded, whatever quarter they are of.
CREATE TABLE ref.edit_ptp_list (
  release_id uuid PRIMARY KEY REFERENCES release.release,
  series_id smallint NOT NULL REFERENCES ref.edit_ptp_series,
  number int NOT NULL CHECK (number > 0),
  service_dates daterange NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  UNIQUE (series_id, number)
);

-- What thousands of edits have in common.
CREATE TABLE ref.edit_ptp_terms (
  id int GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  effective date NOT NULL,
  deletion date CHECK (deletion >= effective),
  modifier_indicator text NOT NULL CHECK (modifier_indicator IN ('0', '1', '9')),
  rationale text NOT NULL,
  not_applicable text[] NOT NULL,
  UNIQUE NULLS NOT DISTINCT (effective, deletion, modifier_indicator, rationale, not_applicable)
);

-- A PTP edit, in every list from listed_from up to listed_until (none: also in the last one loaded). The row is its place in the first.
CREATE TABLE ref.edit_ptp_pair (
  series_id smallint NOT NULL,
  terms_id int NOT NULL,
  listed_from int NOT NULL,
  listed_until int,
  source_row int NOT NULL,
  column_one text NOT NULL,
  column_two text NOT NULL,
  CHECK (listed_until > listed_from)
);

SET LOCAL max_parallel_maintenance_workers = 0;
SET LOCAL maintenance_work_mem = '256MB';
SET LOCAL work_mem = '128MB';
LOCK TABLE ref.edit_ptp IN EXCLUSIVE MODE;

INSERT INTO ref.edit_ptp_series (dataset_id, part)
SELECT DISTINCT r.dataset_id, trim(replace(r.name, coalesce(r.part_of, r.name), ''))
FROM release.release r WHERE EXISTS (SELECT FROM ref.edit_ptp e WHERE e.release_id = r.id) ORDER BY 1, 2;

INSERT INTO ref.edit_ptp_list (release_id, series_id, number, service_dates, artifact_id, source_member)
SELECT r.id, s.id, row_number() OVER (PARTITION BY s.id ORDER BY lower(one.service_dates), r.published_at, r.id), one.service_dates, one.artifact_id, one.source_member
FROM release.release r
  JOIN ref.edit_ptp_series s ON (s.dataset_id, s.part) = (r.dataset_id, trim(replace(r.name, coalesce(r.part_of, r.name), '')))
  CROSS JOIN LATERAL (SELECT service_dates, artifact_id, source_member FROM ref.edit_ptp e WHERE e.release_id = r.id ORDER BY column_one, column_two LIMIT 1) one;

INSERT INTO ref.edit_ptp_terms (effective, deletion, modifier_indicator, rationale, not_applicable)
SELECT DISTINCT effective, deletion, modifier_indicator, rationale, not_applicable FROM ref.edit_ptp;

ANALYZE ref.edit_ptp_list, ref.edit_ptp_terms;

-- Rows in lists that follow each other are one; an edit CMS dropped and listed again later is two.
INSERT INTO ref.edit_ptp_pair (series_id, terms_id, listed_from, listed_until, source_row, column_one, column_two)
SELECT series_id, terms_id, min(number), nullif(max(number), lists) + 1, (min(ARRAY[number, source_row]))[2], column_one, column_two
FROM (
  SELECT l.series_id, l.lists, l.number, t.id AS terms_id, e.source_row, e.column_one, e.column_two,
    l.number - row_number() OVER (PARTITION BY l.series_id, e.column_one, e.column_two, t.id ORDER BY l.number) AS run
  FROM ref.edit_ptp e
    JOIN (SELECT *, max(number) OVER (PARTITION BY series_id) AS lists FROM ref.edit_ptp_list) l USING (release_id)
    JOIN ref.edit_ptp_terms t ON (t.effective, coalesce(t.deletion, 'infinity'), t.modifier_indicator, t.rationale, t.not_applicable)
      = (e.effective, coalesce(e.deletion, 'infinity'), e.modifier_indicator, e.rationale, e.not_applicable)) listed
GROUP BY series_id, column_one, column_two, terms_id, run, lists;

-- No edit is stored twice for the same lists, however it is loaded.
ALTER TABLE ref.edit_ptp_pair
  ADD UNIQUE NULLS NOT DISTINCT (series_id, column_one, column_two, terms_id, listed_until),
  ADD FOREIGN KEY (series_id) REFERENCES ref.edit_ptp_series,
  ADD FOREIGN KEY (terms_id) REFERENCES ref.edit_ptp_terms;
ANALYZE ref.edit_ptp_pair;

DROP TABLE ref.edit_ptp;
CREATE VIEW ref.edit_ptp AS
SELECT l.release_id, l.service_dates, p.column_one, p.column_two, t.effective, t.deletion, t.modifier_indicator, t.rationale, t.not_applicable,
  f.artifact_id, f.source_member, p.source_row
FROM ref.edit_ptp_list l
  JOIN ref.edit_ptp_pair p ON p.series_id = l.series_id AND p.listed_from <= l.number AND (p.listed_until IS NULL OR p.listed_until > l.number)
  JOIN ref.edit_ptp_terms t ON t.id = p.terms_id
  JOIN ref.edit_ptp_list f ON f.series_id = p.series_id AND f.number = p.listed_from;
