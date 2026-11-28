using EvalQueue.Core.Jobs;

namespace EvalQueue.Core.Queue;

/// <summary>
/// Decides between retry and dead-letter, and computes exponential backoff with full jitter:
/// <c>delay = random[0,1) * min(BaseDelay * 2^(attempt-1), MaxDelay)</c>. Full jitter spreads
/// retries of jobs that failed together (e.g. a provider outage) instead of retrying in waves.
/// </summary>
public sealed class RetryPolicy(RetryOptions options, Random random)
{
    // 2^30 * any sensible base delay is far beyond MaxDelay, so larger exponents change nothing.
    private const int MaxExponent = 30;

    /// <param name="attemptCount">Attempts made so far, including the one that just failed.</param>
    /// <param name="maxAttempts">The job's own limit (copied at submit).</param>
    /// <param name="kind">How the attempt failed.</param>
    /// <param name="now">Current time.</param>
    public RetryDecision Decide(int attemptCount, int maxAttempts, FailureKind kind, DateTimeOffset now)
    {
        if (kind == FailureKind.Permanent || attemptCount >= maxAttempts)
        {
            return new RetryDecision.DeadLetter();
        }

        return new RetryDecision.Retry((now + Backoff(attemptCount)).ToUniversalTime());
    }

    /// <summary>Delay after the given (1-based) failed attempt.</summary>
    public TimeSpan Backoff(int attempt)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);

        var exponent = Math.Min(attempt - 1, MaxExponent);
        var cap = Math.Min(options.BaseDelay.Ticks * Math.Pow(2, exponent), options.MaxDelay.Ticks);
        return TimeSpan.FromTicks((long)(cap * random.NextDouble()));
    }
}
