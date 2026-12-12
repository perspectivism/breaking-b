-- Whether this instance uses CPT content (CPT-01), so pricing can say why a licensed table is missing (EXP-08). A view,
-- so the pricing role reads this one fact and nothing else of the settings.
CREATE VIEW release.cpt_content AS
  SELECT coalesce((SELECT value ->> 'mode' FROM ops.setting WHERE key = 'cpt'), 'none') <> 'none' AS enabled;
