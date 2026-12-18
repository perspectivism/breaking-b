-- What hospital outpatient payment reads from 2027 (PS-OPPS, ADR 0053): the impact file's cost-of-living factor for
-- Alaska and Hawaii, which the 2026 file does not have, and the drug price file's notes, which say how a limit was set.
ALTER TABLE ref.opps_hospital ADD COLUMN cost_of_living numeric CHECK (cost_of_living > 0);
ALTER TABLE ref.rate_drug ADD COLUMN notes text;
