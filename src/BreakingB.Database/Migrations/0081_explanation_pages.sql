-- The web pages an explanation used (AI-14, ADR 0082): title, address and when Breaking B fetched each, none of their text.
-- Null where the web was not read, so that it can be once web lookup is on; an empty list where no page was used.
ALTER TABLE search.code_explanation ADD COLUMN pages jsonb;
