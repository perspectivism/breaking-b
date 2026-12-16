-- The Provider Specific File's CCN, as CMS's Parquet files write it. The Medicare Claims Processing Manual, chapter 4,
-- section 50.1 (Rev. 12979), gives the provider number 6 characters, but the April and July 2026 outpatient files also
-- carry 7 to 11: 17 records each, dated 2000, write a 6-character CCN followed by a letter and four digits. They are
-- kept as published; a claim's CCN never matches them. The check still refuses blanks, lower case and punctuation,
-- which a shifted column would give.
ALTER TABLE ref.opps_provider
  DROP CONSTRAINT opps_provider_ccn_check,
  ADD CONSTRAINT opps_provider_ccn_check CHECK (ccn ~ '^[0-9A-Z]{6,11}$');
