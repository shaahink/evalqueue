namespace EvalQueue.Core.Queue;

public enum RunOutcome
{
    /// <summary>Nothing was due.</summary>
    Idle,
    Succeeded,
    RetryScheduled,
    DeadLettered,

    /// <summary>Shutdown: the job went back to the queue without using an attempt.</summary>
    Released,

    /// <summary>The job was recovered or re-claimed while this worker held it; the result was discarded.</summary>
    LeaseLost,
}

/// <summary>
/// One unit of worker work: claim -> process -> transition -> lease-guarded save -> publish.
/// Crash-safety comes from the ordering: the claim is committed before processing starts, and the
/// result is committed only if the lease is still ours. A crash anywhere in between leaves the job
/// Processing with a lease that expires, and <see cref="RecoverExpiredLeasesAsync"/> takes it from there
/// (at-least-once processing).
/// </summary>
public sealed class JobRunner(
    IJobQueue queue,
    JobProcessor processor,
    RetryPolicy retryPolicy,
    IJobUpdatePublisher publisher,
    TimeProvider clock,
    WorkerOptions options)
{
    public async Task<RunOutcome> RunNextAsync(CancellationToken stoppingToken)
    {
        var leaseToken = Guid.NewGuid();
        var job = await queue.ClaimNextAsync(leaseToken, clock.GetUtcNow(), options.LeaseDuration, stoppingToken)
            .ConfigureAwait(false);
        if (job is null)
        {
            return RunOutcome.Idle;
        }

        await publisher.PublishAsync(JobUpdate.From(job), CancellationToken.None).ConfigureAwait(false);

        var result = await processor.ProcessAsync(job, stoppingToken).ConfigureAwait(false);
        var finishedAt = clock.GetUtcNow();

        RunOutcome outcome;
        switch (result)
        {
            case ProcessingResult.Succeeded success:
                job.Succeed(leaseToken, success.Response, success.Evaluation, finishedAt);
                outcome = RunOutcome.Succeeded;
                break;

            case ProcessingResult.Failed failure:
                var decision = retryPolicy.Decide(job.AttemptCount, job.MaxAttempts, failure.Kind, finishedAt);
                job.Fail(leaseToken, failure.Kind, failure.Error, decision, finishedAt);
                outcome = decision is RetryDecision.Retry ? RunOutcome.RetryScheduled : RunOutcome.DeadLettered;
                break;

            case ProcessingResult.Cancelled:
                job.Release(leaseToken, finishedAt);
                outcome = RunOutcome.Released;
                break;

            default:
                throw new InvalidOperationException($"Unhandled processing result {result.GetType().Name}.");
        }

        // Not tied to the stopping token: the outcome must be recorded even while shutting down.
        if (!await queue.SaveAsync(job, CancellationToken.None).ConfigureAwait(false))
        {
            return RunOutcome.LeaseLost;
        }

        await publisher.PublishAsync(JobUpdate.From(job), CancellationToken.None).ConfigureAwait(false);
        return outcome;
    }

    /// <summary>Re-queues or dead-letters jobs whose worker died. Returns how many were recovered.</summary>
    public async Task<int> RecoverExpiredLeasesAsync(CancellationToken cancellationToken)
    {
        var recovered = await queue.RecoverExpiredLeasesAsync(
                clock.GetUtcNow(),
                job => retryPolicy.Decide(job.AttemptCount, job.MaxAttempts, Jobs.FailureKind.Transient, clock.GetUtcNow()),
                options.LeaseRecoveryBatchSize,
                cancellationToken)
            .ConfigureAwait(false);

        foreach (var job in recovered)
        {
            await publisher.PublishAsync(JobUpdate.From(job), CancellationToken.None).ConfigureAwait(false);
        }

        return recovered.Count;
    }
}
