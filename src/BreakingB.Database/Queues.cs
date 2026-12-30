namespace BreakingB.Database;

/// <summary>
/// The counts the autoscaler reads (SCL-02), run as <c>queue_reader</c>. The chart's KEDA triggers hold the same text;
/// a test keeps them equal.
/// </summary>
public static class Queues
{
    /// <summary>
    /// Bulk jobs and payment reconciliations a worker could take now: queued, or running under an expired lease
    /// (BULK-10); a reconciliation only once its job is complete (RCN-01).
    /// </summary>
    public const string WaitingJobs =
        "SELECT (SELECT count(*) FROM job.job WHERE expires_at > now() AND (state = 'queued' OR (state = 'running' AND lease_expires <= now())))"
        + " + (SELECT count(*) FROM job.reconciliation r JOIN job.job j ON j.id = r.job_id WHERE j.expires_at > now() AND j.state = 'complete'"
        + " AND (r.state = 'queued' OR (r.state = 'running' AND r.lease_expires <= now())))";

    /// <summary>The CPT license state a check runs under: the newest acceptance and withdrawal, and the last change of the CPT content mode.</summary>
    public const string LicenseState =
        "SELECT concat((SELECT max(accepted_at) FROM ops.license_acceptance), '|', (SELECT max(withdrawn_at) FROM ops.license_acceptance), '|',"
        + " (SELECT updated_at FROM ops.setting WHERE key = 'cpt'))";

    /// <summary>The part of <see cref="LicenseState"/> that can let more of a file in: the newest acceptance.</summary>
    public const string AcceptanceState = "SELECT concat((SELECT max(accepted_at) FROM ops.license_acceptance))";

    /// <summary>Requests about data that an ingest run carries out: commands and CPT removals not done yet.</summary>
    public const string WaitingRequests =
        "SELECT (SELECT count(*) FROM ops.release_command c WHERE NOT EXISTS (SELECT FROM release.command_outcome o WHERE o.command_id = c.id))"
        + " + (SELECT count(*) FROM ops.cpt_removal r WHERE NOT EXISTS (SELECT FROM release.cpt_removal_outcome o WHERE o.removal_id = r.id))";

    /// <summary>1 when a run that prepares search by meaning is due (ADR 0079), else 0.</summary>
    public const string DueEmbedding = "SELECT waiting FROM search.embedding_due";
}
