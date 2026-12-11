-- What the autoscaler reads (SCL-02, deployment design): how many bulk jobs and requests about data wait, and nothing
-- else. Only the columns its two counts need, so it never sees an owner, a file name or a result.

DO $$
BEGIN
  CREATE ROLE queue_reader NOLOGIN;
EXCEPTION WHEN duplicate_object OR unique_violation THEN
  NULL;
END
$$;

GRANT USAGE ON SCHEMA job, ops, release TO queue_reader;
GRANT SELECT (state, expires_at, lease_expires) ON job.job TO queue_reader;
GRANT SELECT (id) ON ops.release_command, ops.cpt_removal TO queue_reader;
GRANT SELECT (command_id) ON release.command_outcome TO queue_reader;
GRANT SELECT (removal_id) ON release.cpt_removal_outcome TO queue_reader;
