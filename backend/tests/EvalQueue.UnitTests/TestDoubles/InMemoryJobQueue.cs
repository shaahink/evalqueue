using EvalQueue.Core.Jobs;
using EvalQueue.Core.Queue;

namespace EvalQueue.UnitTests.TestDoubles;

/// <summary>Same contract as the PostgreSQL queue, minus the database. Used to test the runner's logic.</summary>
public sealed class InMemoryJobQueue : IJobQueue
{
    public List<Job> Jobs { get; } = [];
    public List<Job> Saved { get; } = [];

    /// <summary>Simulates another claim or recovery having changed the job since it was claimed.</summary>
    public bool LoseLeaseOnSave { get; set; }

    public Task<Job?> ClaimNextAsync(Guid leaseToken, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        var job = Jobs
            .Where(j => j.Status == JobStatus.Queued && j.NextAttemptAt <= now)
            .OrderBy(j => j.NextAttemptAt)
            .FirstOrDefault();
        job?.Claim(leaseToken, now, leaseDuration);
        return Task.FromResult(job);
    }

    public Task<bool> SaveAsync(Job job, CancellationToken cancellationToken)
    {
        if (LoseLeaseOnSave)
        {
            return Task.FromResult(false);
        }

        Saved.Add(job);
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<Job>> RecoverExpiredLeasesAsync(
        DateTimeOffset now, Func<Job, RetryDecision> decide, int batchSize, CancellationToken cancellationToken)
    {
        var expired = Jobs.Where(j => j.IsLeaseExpired(now)).Take(batchSize).ToList();
        foreach (var job in expired)
        {
            job.ExpireLease(now, decide(job));
        }

        return Task.FromResult<IReadOnlyList<Job>>(expired);
    }
}

public sealed class RecordingPublisher : IJobUpdatePublisher
{
    private readonly List<string>? _events;

    public RecordingPublisher(List<string>? events = null) => _events = events;

    public List<JobUpdate> Updates { get; } = [];

    public Task PublishAsync(JobUpdate update, CancellationToken cancellationToken)
    {
        Updates.Add(update);
        _events?.Add("published");
        return Task.CompletedTask;
    }
}
