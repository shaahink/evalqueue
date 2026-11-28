using EvalQueue.Core.Jobs;

namespace EvalQueue.Core.Queue;

/// <summary>A committed change to a job, pushed to real-time subscribers.</summary>
public sealed record JobUpdate(
    Guid JobId,
    JobStatus Status,
    int AttemptCount,
    int MaxAttempts,
    DateTimeOffset NextAttemptAt,
    string? LastError,
    double? Score,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt)
{
    public static JobUpdate From(Job job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return new JobUpdate(
            job.Id,
            job.Status,
            job.AttemptCount,
            job.MaxAttempts,
            job.NextAttemptAt,
            job.LastError,
            job.Evaluation?.Score,
            job.UpdatedAt,
            job.CompletedAt);
    }
}

/// <summary>
/// Publishes job updates (SignalR in the API). Called only after the change is committed.
/// Implementations must not throw: a lost notification must never fail a job.
/// </summary>
public interface IJobUpdatePublisher
{
    Task PublishAsync(JobUpdate update, CancellationToken cancellationToken);
}
