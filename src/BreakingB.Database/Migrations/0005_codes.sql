-- HCPCS Level II codes and modifiers. Short and long descriptions stay apart (CODE-05). A NULL
-- description was blank, or could have quoted licensed text (CPT-09).

CREATE TABLE ref.hcpcs_code (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  code text NOT NULL CHECK (code ~ '^[A-V][0-9]{4}$'),
  short_description text,
  long_description text,
  coverage text,
  pricing text,
  multiple_pricing text,
  added date NOT NULL,
  last_day date CHECK (last_day >= added),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  EXCLUDE USING gist (release_id WITH =, code WITH =, service_dates WITH &&)
);

CREATE TABLE ref.hcpcs_modifier (
  release_id uuid NOT NULL REFERENCES release.release,
  service_dates daterange NOT NULL,
  modifier text NOT NULL CHECK (modifier ~ '^[A-Z][A-Z0-9]$'),
  short_description text,
  long_description text,
  coverage text,
  added date NOT NULL,
  last_day date CHECK (last_day >= added),
  not_applicable text[] NOT NULL,
  artifact_id uuid NOT NULL REFERENCES release.artifact,
  source_member text NOT NULL,
  source_row int NOT NULL,
  EXCLUDE USING gist (release_id WITH =, modifier WITH =, service_dates WITH &&)
);
