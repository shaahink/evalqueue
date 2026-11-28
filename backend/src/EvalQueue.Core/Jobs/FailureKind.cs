namespace EvalQueue.Core.Jobs;

/// <summary>Classifies a failure so the retry policy can decide between backoff and dead-lettering.</summary>
public enum FailureKind
{
    /// <summary>Rate limit, timeout, provider 5xx: retry with exponential backoff.</summary>
    Transient,

    /// <summary>Will fail the same way every time (bad input, evaluator error): dead-letter immediately.</summary>
    Permanent,
}
