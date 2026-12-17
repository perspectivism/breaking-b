-- Which attempt holds a key's reservation (API-03). A request whose reservation lapsed, and was taken by a retry, can
-- no longer extend, release or complete it. Reservations made before this column get an attempt no request holds.
ALTER TABLE ops.idempotency_key ADD COLUMN attempt uuid NOT NULL DEFAULT uuidv7();
ALTER TABLE ops.idempotency_key ALTER COLUMN attempt DROP DEFAULT;
