namespace EvalQueue.Core.Llm.Simulation;

/// <summary>Configuration section "Simulator".</summary>
public sealed class SimulatorOptions
{
    public const string SectionName = "Simulator";

    /// <summary>Honour <c>parameters.simulate</c> on requests. Development only.</summary>
    public bool AllowRequestOverrides { get; set; }

    /// <summary>Probability (0-1) that a call fails with a retryable error (simulated 429).</summary>
    public double TransientFailureRate { get; set; }

    /// <summary>Probability (0-1) that a call fails with a non-retryable error (simulated 400).</summary>
    public double PermanentFailureRate { get; set; }

    public TimeSpan MinLatency { get; set; } = TimeSpan.FromMilliseconds(300);

    public TimeSpan MaxLatency { get; set; } = TimeSpan.FromMilliseconds(1200);

    public bool IsValid =>
        TransientFailureRate is >= 0 and <= 1
        && PermanentFailureRate is >= 0 and <= 1
        && TransientFailureRate + PermanentFailureRate <= 1
        && MinLatency >= TimeSpan.Zero
        && MaxLatency >= MinLatency;
}
