namespace EvalQueue.Core.Jobs;

/// <summary>Lifecycle of a job. A retry returns the job to <see cref="Queued"/> with a future NextAttemptAt.</summary>
public enum JobStatus
{
    Queued,
    Processing,
    Succeeded,

    /// <summary>Terminal: attempts exhausted or a permanent failure (dead-lettered).</summary>
    Failed,
}
