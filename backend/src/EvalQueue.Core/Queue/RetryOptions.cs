namespace EvalQueue.Core.Queue;

/// <summary>Configuration section "Retry": dead-lettering threshold and exponential backoff.</summary>
public sealed class RetryOptions
{
    public const string SectionName = "Retry";

    /// <summary>Attempts before a job is dead-lettered (marked Failed). Copied onto each job at submit.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Delay before the first retry; doubles for each further attempt.</summary>
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Upper bound for any single backoff delay.</summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(60);
}
