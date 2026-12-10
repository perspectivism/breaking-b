-- Where an 837P claim's lines can be priced (ADR 0027), kept so a line whose code or date changes in review is
-- located again for its payment system. Of the claim's addresses, only these ZIP codes and the patient's state are
-- kept, with the rest of the job's inputs and for as long (ADR 0009).
CREATE TABLE job.job_claim (
  job_id uuid NOT NULL REFERENCES job.job ON DELETE CASCADE,
  claim int NOT NULL CHECK (claim > 0),
  -- Where the patient lives, from the subscriber's address: prices equipment.
  patient_state text CHECK (patient_state ~ '^[A-Z]{2}$'),
  patient_zip text CHECK (patient_zip ~ '^[0-9]{5}([0-9]{4})?$'),
  -- Where the services were performed: the service facility's ZIP code, or the billing provider's when the claim
  -- names no service facility (service_at_billing).
  service_zip text CHECK (service_zip ~ '^[0-9]{5}([0-9]{4})?$'),
  service_at_billing boolean NOT NULL,
  -- Where an ambulance picked the patient up.
  pickup_zip text CHECK (pickup_zip ~ '^[0-9]{5}([0-9]{4})?$'),
  PRIMARY KEY (job_id, claim)
);

-- A line's own service facility and pickup ZIP codes, when it has them; they take precedence over its claim's.
ALTER TABLE job.job_input
  ADD COLUMN service_zip text CHECK (service_zip ~ '^[0-9]{5}([0-9]{4})?$'),
  ADD COLUMN pickup_zip text CHECK (pickup_zip ~ '^[0-9]{5}([0-9]{4})?$');
