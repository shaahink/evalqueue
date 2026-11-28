using EvalQueue.Core.Queue;

namespace EvalQueue.Core.Jobs;

/// <summary>
/// Aggregate root: an evaluation job together with its queue state. The jobs table is the queue.
/// State changes happen only through the methods below, which reject invalid transitions:
/// <code>
/// Queued --Claim--> Processing --Succeed--------------------------> Succeeded
///   ^                   |------Fail / ExpireLease (retry)------> Queued (later NextAttemptAt)
///   |                   |------Fail / ExpireLease (dead-letter)-> Failed
///   +-----Release-------+   (graceful shutdown: attempt given back)
/// </code>
/// Every method that finishes an attempt requires the lease token of the claim, so a worker whose
/// lease was reclaimed cannot overwrite the job (the database enforces the same rule on save).
/// </summary>
public sealed class Job
{
    public const int MaxErrorLength = 4000;

    private const string LeaseExpiredError =
        "Lease expired before the attempt finished (worker crashed, stalled or was killed).";

    private readonly List<JobAttempt> _attempts = [];

    private Job()
    {
    } // EF Core

    public Guid Id { get; private init; }

    // --- Submitted request (never changes after submit) ---
    /// <summary>The prompt after sanitisation (see PromptSanitizer).</summary>
    public string Prompt { get; private init; } = null!;
    public LlmProvider Provider { get; private init; }
    public string Model { get; private init; } = null!;

    /// <summary>Provider settings as a raw JSON object (jsonb column); "{}" when none were given.</summary>
    public string ParametersJson { get; private init; } = null!;

    /// <summary>Normalised (lower-case) metric name, e.g. "conciseness" or "relevance".</summary>
    public string EvaluatorMetric { get; private init; } = null!;

    /// <summary>Heuristic prompt-injection signals found at submit (recorded, not enforced).</summary>
    public IReadOnlyList<string> PromptRiskSignals { get; private init; } = [];

    // --- Queue state ---
    public JobStatus Status { get; private set; }

    /// <summary>Attempts started so far (incremented on claim, given back on release).</summary>
    public int AttemptCount { get; private set; }

    /// <summary>Copied from configuration at submit so config changes don't affect jobs already queued.</summary>
    public int MaxAttempts { get; private init; }

    /// <summary>Earliest time a worker may claim the job; pushed out by backoff on retry.</summary>
    public DateTimeOffset NextAttemptAt { get; private set; }

    /// <summary>Set on claim, new for every claim; guards writes from a worker whose lease was reclaimed.</summary>
    public Guid? LeaseToken { get; private set; }
    public DateTimeOffset? LeaseExpiresAt { get; private set; }

    public string? LastError { get; private set; }

    // --- Outcome ---
    public LlmResponse? Response { get; private set; }
    public EvaluationOutcome? Evaluation { get; private set; }

    // --- Timestamps (UTC) ---
    public DateTimeOffset CreatedAt { get; private init; }
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>When the job reached a terminal status (Succeeded or Failed).</summary>
    public DateTimeOffset? CompletedAt { get; private set; }

    public IReadOnlyList<JobAttempt> Attempts => _attempts;

    public bool IsTerminal => Status is JobStatus.Succeeded or JobStatus.Failed;

    /// <summary>Creates a new job, due immediately. Guards are a backstop: the validator runs first.</summary>
    public static Job Submit(JobDefinition definition, int maxAttempts, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Prompt);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Model);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.ParametersJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.EvaluatorMetric);
        ArgumentNullException.ThrowIfNull(definition.PromptRiskSignals);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAttempts, 1);

        var utcNow = now.ToUniversalTime();
        return new Job
        {
            Id = Guid.CreateVersion7(utcNow),
            Prompt = definition.Prompt,
            Provider = definition.Provider,
            Model = definition.Model,
            ParametersJson = definition.ParametersJson,
            EvaluatorMetric = definition.EvaluatorMetric,
            PromptRiskSignals = [.. definition.PromptRiskSignals],
            Status = JobStatus.Queued,
            AttemptCount = 0,
            MaxAttempts = maxAttempts,
            NextAttemptAt = utcNow,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
    }

    /// <summary>Queued -> Processing. Starts a new attempt under a fresh lease.</summary>
    public void Claim(Guid leaseToken, DateTimeOffset now, TimeSpan leaseDuration)
    {
        if (leaseToken == Guid.Empty)
        {
            throw new ArgumentException("Lease token must not be empty.", nameof(leaseToken));
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(leaseDuration, TimeSpan.Zero);
        var utcNow = now.ToUniversalTime();

        if (Status != JobStatus.Queued)
        {
            throw Invalid($"cannot be claimed while {Status}");
        }

        if (NextAttemptAt > utcNow)
        {
            throw Invalid($"is not due until {NextAttemptAt:O}");
        }

        if (AttemptCount >= MaxAttempts)
        {
            throw Invalid($"has used all {MaxAttempts} attempts");
        }

        AttemptCount++;
        Status = JobStatus.Processing;
        LeaseToken = leaseToken;
        LeaseExpiresAt = utcNow + leaseDuration;
        UpdatedAt = utcNow;
        _attempts.Add(JobAttempt.Start(Id, AttemptCount, leaseToken, utcNow));
    }

    /// <summary>Processing -> Succeeded.</summary>
    public void Succeed(Guid leaseToken, LlmResponse response, EvaluationOutcome evaluation, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(evaluation);
        var attempt = EnsureLeaseHeld(leaseToken, "succeed");
        var utcNow = now.ToUniversalTime();

        Status = JobStatus.Succeeded;
        Response = response;
        Evaluation = evaluation;
        LastError = null;
        CompletedAt = utcNow;
        Finish(utcNow);
        attempt?.Finish(AttemptOutcome.Succeeded, utcNow);
    }

    /// <summary>Processing -> Queued (retry at a later time) or Failed (dead-letter), as decided by the retry policy.</summary>
    public void Fail(Guid leaseToken, FailureKind kind, string error, RetryDecision decision, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        ArgumentNullException.ThrowIfNull(decision);
        var attempt = EnsureLeaseHeld(leaseToken, "fail");

        ApplyFailure(attempt, AttemptOutcome.RetryScheduled, kind, Truncate(error), decision, now.ToUniversalTime());
    }

    /// <summary>Processing -> Queued, immediately and without using up an attempt (graceful shutdown).</summary>
    public void Release(Guid leaseToken, DateTimeOffset now)
    {
        var attempt = EnsureLeaseHeld(leaseToken, "be released");
        var utcNow = now.ToUniversalTime();

        AttemptCount--;
        Status = JobStatus.Queued;
        NextAttemptAt = utcNow;
        Finish(utcNow);
        attempt?.Finish(AttemptOutcome.Released, utcNow);
    }

    public bool IsLeaseExpired(DateTimeOffset now) =>
        Status == JobStatus.Processing && LeaseExpiresAt is { } expiresAt && expiresAt <= now;

    /// <summary>
    /// Processing with an expired lease -> Queued or Failed. Used by crash recovery: the worker
    /// holding the lease is presumed dead, so the lost attempt counts as a transient failure.
    /// </summary>
    public void ExpireLease(DateTimeOffset now, RetryDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        var utcNow = now.ToUniversalTime();

        if (Status != JobStatus.Processing)
        {
            throw Invalid($"has no lease to expire while {Status}");
        }

        if (!IsLeaseExpired(utcNow))
        {
            throw Invalid($"lease is valid until {LeaseExpiresAt:O}");
        }

        var attempt = CurrentAttempt(LeaseToken!.Value);
        ApplyFailure(attempt, AttemptOutcome.LeaseExpired, FailureKind.Transient, LeaseExpiredError, decision, utcNow);
    }

    private void ApplyFailure(
        JobAttempt? attempt,
        AttemptOutcome retryOutcome,
        FailureKind kind,
        string error,
        RetryDecision decision,
        DateTimeOffset utcNow)
    {
        // Validate everything before mutating, so a rejected transition leaves the job unchanged.
        switch (decision)
        {
            case RetryDecision.Retry retry:
                var retryAt = retry.At.ToUniversalTime();
                ArgumentOutOfRangeException.ThrowIfLessThan(retryAt, utcNow, nameof(decision));
                if (AttemptCount >= MaxAttempts)
                {
                    throw Invalid($"cannot be retried: all {MaxAttempts} attempts are used");
                }

                LastError = error;
                Status = JobStatus.Queued;
                NextAttemptAt = retryAt;
                Finish(utcNow);
                attempt?.Finish(retryOutcome, utcNow, kind, error, retryAt);
                break;

            case RetryDecision.DeadLetter:
                LastError = error;
                Status = JobStatus.Failed;
                CompletedAt = utcNow;
                Finish(utcNow);
                var outcome = retryOutcome == AttemptOutcome.LeaseExpired ? AttemptOutcome.LeaseExpired : AttemptOutcome.DeadLettered;
                attempt?.Finish(outcome, utcNow, kind, error);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(decision), decision, "Unknown retry decision.");
        }
    }

    private JobAttempt? EnsureLeaseHeld(Guid leaseToken, string action)
    {
        if (Status != JobStatus.Processing)
        {
            throw Invalid($"cannot {action} while {Status}");
        }

        if (LeaseToken != leaseToken)
        {
            throw Invalid($"cannot {action}: the lease is held by another claim");
        }

        return CurrentAttempt(leaseToken);
    }

    // Tolerates a missing attempt row (e.g. data written by an older version) instead of failing the job.
    private JobAttempt? CurrentAttempt(Guid leaseToken) =>
        _attempts.LastOrDefault(a => a.LeaseToken == leaseToken && a.Outcome == AttemptOutcome.InProgress);

    private void Finish(DateTimeOffset utcNow)
    {
        LeaseToken = null;
        LeaseExpiresAt = null;
        UpdatedAt = utcNow;
    }

    private InvalidJobTransitionException Invalid(string reason) => new($"Job {Id} {reason}.");

    private static string Truncate(string error) => error.Length <= MaxErrorLength ? error : error[..MaxErrorLength];
}
