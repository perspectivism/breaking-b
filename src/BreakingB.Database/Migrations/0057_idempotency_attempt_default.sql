-- Instances started before 0055 keep claiming keys during a rolling update (DB-05) without naming an attempt, so the
-- column keeps a default: such a reservation gets an attempt no newer request holds. Until those instances are
-- replaced, their own renewals, releases and completions do not check the attempt, as before 0055.
ALTER TABLE ops.idempotency_key ALTER COLUMN attempt SET DEFAULT uuidv7();
