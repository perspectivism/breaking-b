-- An Admin may ask for every dataset to be checked for new files at once, not at its next scheduled check (ADM-06). The
-- request waits where the others about data do, so the autoscaler counts it as they are counted.
ALTER TABLE ops.cpt_removal
  DROP CONSTRAINT cpt_removal_scope_check,
  ADD CONSTRAINT cpt_removal_scope_check CHECK (scope IN ('check', 'cpt', 'dental', 'contractor', 'licenses', 'taxonomy'));
