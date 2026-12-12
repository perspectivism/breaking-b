-- Whether an Admin confirmed a rule's modifiers otherwise than CMS's manual named them, so that results say so
-- (ADR 0021). Nothing else about the confirmation reaches pricing.
CREATE OR REPLACE VIEW release.payment_modifier AS
  SELECT m.role, m.modifiers, m.modifiers IS DISTINCT FROM m.cms_modifiers AS changed FROM ops.payment_modifier m
  WHERE coalesce((SELECT value ->> 'mode' FROM ops.setting WHERE key = 'cpt'), 'none') <> 'none';
