-- Price references (PS-11): a provider's published self-pay price for a service Medicare does not pay, kept as a
-- lookup finding. Verified on the provider's own publication, an unverified lead from another page, or a link only:
-- a fetched page to check, with no amount and no quote.
ALTER TABLE search.lookup_finding
  DROP CONSTRAINT lookup_finding_kind_check,
  ADD CONSTRAINT lookup_finding_kind_check CHECK (kind IN ('code', 'description', 'priceReference', 'rate')),
  DROP CONSTRAINT lookup_finding_status_check,
  ADD CONSTRAINT lookup_finding_status_check CHECK (status IN ('linkOnly', 'unverified', 'verified')),
  DROP CONSTRAINT lookup_finding_amount_type_check,
  ADD CONSTRAINT lookup_finding_amount_type_check CHECK (amount_type IN ('contractorFee', 'feeSchedule', 'paymentLimit', 'selfPayPrice')),
  -- The provider as the page names it, for a price.
  ADD COLUMN provider text CHECK (length(provider) BETWEEN 1 AND 200),
  ALTER COLUMN quote DROP NOT NULL,
  ADD CONSTRAINT lookup_finding_link_only CHECK ((status = 'linkOnly') = (quote IS NULL)),
  ADD CONSTRAINT lookup_finding_link_only_kind CHECK (status <> 'linkOnly' OR (kind = 'priceReference' AND amount IS NULL)),
  ADD CONSTRAINT lookup_finding_price CHECK (kind <> 'priceReference' OR status = 'linkOnly'
    OR (amount IS NOT NULL AND amount_type = 'selfPayPrice' AND provider IS NOT NULL));
