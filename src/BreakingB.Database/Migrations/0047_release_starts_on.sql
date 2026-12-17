-- The day a release takes effect, when its own page states one within the period its link names (ING-22): CMS's
-- RVU24AR, for example, took effect on March 9, 2024, within the quarter its name gives. Null when the page states none,
-- or the definition does not read one; the release then covers its whole period.
ALTER TABLE release.release ADD starts_on date;

-- How a release ranks among those it replaces for the same period (ING-22): 0 for none, 1 for RVU24AR, 2 for a second
-- replacement such as RVU18AR1; a revised laboratory quarter ranks by its version. The higher is listed later, so it serves.
ALTER TABLE release.release ADD replaces integer NOT NULL DEFAULT 0 CHECK (replaces >= 0);
