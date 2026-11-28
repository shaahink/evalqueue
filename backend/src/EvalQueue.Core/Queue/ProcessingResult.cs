using EvalQueue.Core.Jobs;

namespace EvalQueue.Core.Queue;

/// <summary>How one processing attempt ended. Never an exception: every outcome is classified.</summary>
public abstract record ProcessingResult
{
    private ProcessingResult()
    {
    }

    public sealed record Succeeded(LlmResponse Response, EvaluationOutcome Evaluation) : ProcessingResult;

    public sealed record Failed(FailureKind Kind, string Error) : ProcessingResult;

    /// <summary>The host is shutting down; the job should be released, not failed.</summary>
    public sealed record Cancelled : ProcessingResult;
}
