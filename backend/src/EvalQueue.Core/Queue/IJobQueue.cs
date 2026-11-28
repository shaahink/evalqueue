using EvalQueue.Core.Jobs;

namespace EvalQueue.Core.Queue;

/// <summary>
/// The durable queue (the jobs table). Implementations must make <see cref="ClaimNextAsync"/> safe
/// for any number of concurrent workers and processes, and <see cref="SaveAsync"/> must refuse to
/// write a job whose lease changed since it was claimed.
/// </summary>
public interface IJobQueue
{
    /// <summary>
    /// Claims the oldest due Queued job (applies <see cref="Job.Claim"/> and commits it), or returns
    /// null when nothing is due. No two callers ever receive the same claim.
    /// </summary>
    Task<Job?> ClaimNextAsync(Guid leaseToken, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken);

    /// <summary>
    /// Persists the transition made on a claimed job. Returns false, writing nothing, when the lease
    /// was lost (the job was recovered or re-claimed meanwhile).
    /// </summary>
    Task<bool> SaveAsync(Job job, CancellationToken cancellationToken);

    /// <summary>Applies <see cref="Job.ExpireLease"/> to up to <paramref name="batchSize"/> jobs whose lease ran out.</summary>
    Task<IReadOnlyList<Job>> RecoverExpiredLeasesAsync(
        DateTimeOffset now,
        Func<Job, RetryDecision> decide,
        int batchSize,
        CancellationToken cancellationToken);
}
