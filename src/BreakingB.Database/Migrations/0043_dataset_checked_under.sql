-- The CPT license state a dataset was last checked under: the newest acceptance, withdrawal and CPT content mode change.
-- A change makes the dataset due at once, so held files and the Level I rows of filtered ones follow an Admin's
-- acceptance without waiting for the next check (CPT-04). Both sides are read from the database, so no two clocks meet.
ALTER TABLE release.dataset ADD COLUMN checked_under text;
