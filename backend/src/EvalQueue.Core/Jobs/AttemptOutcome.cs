namespace EvalQueue.Core.Jobs;

/// <summary>How a single processing attempt ended.</summary>
public enum AttemptOutcome
{
    InProgress,
    Succeeded,

    /// <summary>Failed with a transient error; the job was re-queued with backoff.</summary>
    RetryScheduled,

    /// <summary>Failed and the job was moved to <see cref="JobStatus.Failed"/>.</summary>
    DeadLettered,

    /// <summary>The worker stopped renewing its lease (crash); the job was reclaimed. Counts as an attempt.</summary>
    LeaseExpired,

    /// <summary>Graceful shutdown handed the job back; does not count as an attempt.</summary>
    Released,
}
