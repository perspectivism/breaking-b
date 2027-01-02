-- Whether CMS's drug price file marks a drug as a clotting factor, whose limit includes a furnishing fee the 340B
-- reduction leaves alone (PS-OPPS; ADR 0053). Releases loaded before stay without it until they are read again, at the
-- next check for new files.
ALTER TABLE ref.rate_drug ADD COLUMN clotting_factor text;
