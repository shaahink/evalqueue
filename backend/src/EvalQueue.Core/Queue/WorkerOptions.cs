namespace EvalQueue.Core.Queue;

/// <summary>Configuration section "Worker": the background queue workers.</summary>
public sealed class WorkerOptions
{
    public const string SectionName = "Worker";

    public bool Enabled { get; set; } = true;

    /// <summary>Jobs processed in parallel by this process. Safe across processes too (SKIP LOCKED).</summary>
    public int Concurrency { get; set; } = 4;

    /// <summary>How often an idle worker checks for due jobs (new submissions also wake it directly).</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long a claim is valid. Must exceed <see cref="AttemptTimeout"/>: an attempt can't outlive
    /// its lease, so no lease renewal is needed and only a dead worker lets one expire.
    /// </summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Upper bound for one attempt (LLM call + evaluation). Exceeding it is a transient failure.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often expired leases (crashed workers) are looked for. Also runs once at startup.</summary>
    public TimeSpan LeaseRecoveryInterval { get; set; } = TimeSpan.FromSeconds(15);

    public int LeaseRecoveryBatchSize { get; set; } = 50;

    /// <summary>Pause after an unexpected worker-loop error (e.g. database unavailable) before trying again.</summary>
    public TimeSpan ErrorDelay { get; set; } = TimeSpan.FromSeconds(5);

    public bool IsValid =>
        Concurrency >= 1
        && PollInterval > TimeSpan.Zero
        && AttemptTimeout > TimeSpan.Zero
        && LeaseDuration > AttemptTimeout
        && LeaseRecoveryInterval > TimeSpan.Zero
        && LeaseRecoveryBatchSize >= 1
        && ErrorDelay >= TimeSpan.Zero;
}
