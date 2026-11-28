namespace EvalQueue.Core.Queue;

/// <summary>What to do with a job after a failed attempt.</summary>
public abstract record RetryDecision
{
    private RetryDecision()
    {
    }

    /// <summary>Re-queue the job; it becomes claimable again at <paramref name="At"/>.</summary>
    public sealed record Retry(DateTimeOffset At) : RetryDecision;

    /// <summary>Stop retrying: mark the job Failed.</summary>
    public sealed record DeadLetter : RetryDecision;
}
