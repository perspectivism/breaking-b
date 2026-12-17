-- Whether a published file's Level I rows were loaded: read from the original under a license (CPT-04), and not removed
-- since (CPT-06). The archive keeps a filtered copy beside a licensed original, so a filtered checksum alone does not
-- say that pricing lacks the Level I rows; pricing reports them filtered only when this is false.
ALTER TABLE release.artifact ADD COLUMN level_one_published boolean NOT NULL DEFAULT false;

-- A file published before this column existed had its Level I rows loaded if any reference row of its release holds a
-- Level I code or modifier: loading and removal treat the same columns so, which are these. One scan of each column.
DO $$
DECLARE
  target text;
BEGIN
  FOREACH target IN ARRAY ARRAY[
    'anesthesia_base_units.code', 'dental_description.code', 'dental_description.modifier',
    'drug_not_payable.code', 'edit_add_on.add_on', 'edit_add_on.primary_code', 'edit_mue.code',
    'edit_ptp.column_one', 'edit_ptp.column_two', 'hcpcs_code.code', 'hcpcs_modifier.modifier',
    'ioce_code.code', 'ioce_modifier.modifier', 'opps_complexity.primary_code',
    'opps_complexity.secondary_code', 'opps_composite.code', 'opps_rank.code', 'rate_ambulance.code',
    'rate_asc_ancillary.code', 'rate_asc_surgical.code', 'rate_clfs.code', 'rate_clfs.modifier',
    'rate_contractor.code', 'rate_contractor.modifier', 'rate_dme.code', 'rate_dme.modifier',
    'rate_dme.modifier_2', 'rate_dme_area.code', 'rate_dme_area.modifier', 'rate_dme_area.modifier_2',
    'rate_dme_area.modifier_3', 'rate_dme_mail_order.code', 'rate_dme_mail_order.modifier',
    'rate_dme_mail_order.modifier_2', 'rate_dme_mail_order.modifier_3', 'rate_drug.code', 'rate_opps.code',
    'rate_pfs.code', 'rate_pfs.endoscopy_base', 'rate_pfs.modifier', 'rate_pfs_qp.code',
    'rate_pfs_qp.modifier'
  ] LOOP
    EXECUTE format(
      'UPDATE release.artifact a SET level_one_published = true FROM (SELECT DISTINCT release_id FROM ref.%I WHERE %I ~ ''^[0-9]'') r WHERE r.release_id = a.release_id AND NOT a.level_one_published',
      split_part(target, '.', 1), split_part(target, '.', 2));
  END LOOP;
END
$$;
