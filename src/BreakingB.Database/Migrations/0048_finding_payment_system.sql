-- A rate finding names the payment system the engine offers a supplied rate for (AI-04, ENG-13), and the engine's IDs
-- have hyphens, such as clinical-lab, part-b-drugs and physician-fee-schedule: 0017's check refused them.
ALTER TABLE search.lookup_finding DROP CONSTRAINT lookup_finding_payment_system_check;
ALTER TABLE search.lookup_finding ADD CONSTRAINT lookup_finding_payment_system_check CHECK (payment_system ~ '^[a-z][a-z_-]{0,39}$');

-- A rate keeps the kind of amount the page was read to give, and none when it gives none, instead of an assumed fee
-- schedule amount; only a kind of Medicare rate can be used as one (ENG-13), and a self-pay price is never a rate (PS-11).
ALTER TABLE search.lookup_finding DROP CONSTRAINT lookup_finding_check4;
-- Rates kept before were checked against the request, not the page, and stored an assumed kind of amount: they expire
-- now, so the next lookup checks the page again, and a self-pay price kept as a rate loses its kind.
UPDATE search.lookup_finding SET amount_type = NULL WHERE kind = 'rate' AND amount_type = 'selfPayPrice';
UPDATE search.lookup_finding SET expires_at = now() WHERE kind = 'rate' AND expires_at > now() AND created_at < now();
ALTER TABLE search.lookup_finding ADD CONSTRAINT lookup_finding_rate CHECK (kind <> 'rate' OR (amount IS NOT NULL AND amount_type IS DISTINCT FROM 'selfPayPrice'));
