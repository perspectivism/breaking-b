-- The publication bounds report instead of holding (ING-13, ADR 0060): a check that measures how much a release changes
-- passes and states how much it matters. Critical findings tell the Admins in a notice once the release is published.
ALTER TABLE release.validation_result ADD COLUMN severity text CHECK (severity IN ('critical', 'warning', 'info'));

ALTER TABLE release.notice DROP CONSTRAINT notice_kind_check;
ALTER TABLE release.notice ADD CONSTRAINT notice_kind_check CHECK (kind IN ('document', 'findings', 'held', 'landing_page', 'mapping_pack'));

-- An Admin answers critical findings by keeping the release or rolling it back.
ALTER TABLE ops.release_command DROP CONSTRAINT release_command_action_check,
  ADD CONSTRAINT release_command_action_check CHECK (action IN ('approve', 'import', 'keep', 'load', 'reject', 'retry', 'roll_back', 'trial'));
