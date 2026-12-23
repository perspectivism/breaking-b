-- An Admin may choose at setup to use the payment modifiers and code lists CMS's documents name as soon as each is first
-- read (ADR 0021). Ingestion then confirms them in that Admin's name: it adds a list, and says so in the audit log, but
-- can neither change nor remove one.
GRANT INSERT ON ops.payment_modifier, ops.audit_entry TO ingestion_writer;
