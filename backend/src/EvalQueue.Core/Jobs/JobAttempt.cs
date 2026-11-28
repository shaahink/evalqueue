namespace EvalQueue.Core.Jobs;

/// <summary>One processing attempt of a <see cref="Job"/> (job_attempts table): the audit trail for retries.</summary>
public sealed class JobAttempt
{
    private JobAttempt()
    {
    } // EF Core

    public Guid Id { get; private init; }
    public Guid JobId { get; private init; }

    /// <summary>
    /// 1-based; equals Job.AttemptCount at claim time. A <see cref="AttemptOutcome.Released"/>
    /// attempt gives its number back, so the next attempt reuses it.
    /// </summary>
    public int AttemptNumber { get; private init; }

    /// <summary>The lease token of the claim that started this attempt.</summary>
    public Guid LeaseToken { get; private init; }

    public DateTimeOffset StartedAt { get; private init; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public AttemptOutcome Outcome { get; private set; }
    public FailureKind? FailureKind { get; private set; }
    public string? Error { get; private set; }

    /// <summary>When the job became claimable again after this attempt (retries only).</summary>
    public DateTimeOffset? RetryAt { get; private set; }

    internal static JobAttempt Start(Guid jobId, int attemptNumber, Guid leaseToken, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        JobId = jobId,
        AttemptNumber = attemptNumber,
        LeaseToken = leaseToken,
        StartedAt = now,
        Outcome = AttemptOutcome.InProgress,
    };

    internal void Finish(
        AttemptOutcome outcome,
        DateTimeOffset now,
        FailureKind? failureKind = null,
        string? error = null,
        DateTimeOffset? retryAt = null)
    {
        Outcome = outcome;
        FinishedAt = now;
        FailureKind = failureKind;
        Error = error;
        RetryAt = retryAt;
    }
}
