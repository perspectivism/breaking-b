-- The version of the source definition a dataset was last checked with. A new version of Breaking B, or an Admin, can
-- change how a source is read, so a check made with another version is due again at once (ING-20). Null until the next
-- check: each dataset is then checked once.
ALTER TABLE release.dataset ADD COLUMN checked_definition integer;
