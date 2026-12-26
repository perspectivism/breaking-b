-- The code editor's lists of codes that the imaging modifiers (CT, FX, FY) and the off-campus department modifier (PN)
-- apply to (PS-OPPS; IOCE specification, sections 5.19 and 5.24.1). 1 marks each. Releases loaded before stay without
-- them until they are read again, at the next check for new files.
ALTER TABLE ref.ioce_code
  ADD COLUMN ct_scan text CHECK (ct_scan IN ('0', '1')),
  ADD COLUMN film_xray text CHECK (film_xray IN ('0', '1')),
  ADD COLUMN section_603_exclusion text CHECK (section_603_exclusion IN ('0', '1')),
  ADD COLUMN section_603_override text CHECK (section_603_override IN ('0', '1')),
  ADD COLUMN deductible_na text CHECK (deductible_na IN ('0', '1')),
  ADD COLUMN deductible_coinsurance_na text CHECK (deductible_coinsurance_na IN ('0', '1')),
  ADD COLUMN coinsurance_na text CHECK (coinsurance_na IN ('0', '1'));
