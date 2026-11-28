using EvalQueue.Core.Jobs;

namespace EvalQueue.Core.Evaluation;

/// <summary>What an evaluator sees: the prompt, the model's response and the job's parameters.</summary>
public sealed record EvaluationContext(string Prompt, string Response, string ParametersJson);

/// <summary>
/// A pluggable evaluation metric. To add one: implement this interface and register it with
/// <c>services.AddEvaluator&lt;T&gt;()</c>. The metric then becomes valid in POST /jobs.
/// An evaluator that throws fails the job permanently (evaluators are expected to be deterministic).
/// </summary>
public interface IEvaluator
{
    /// <summary>Unique, trimmed, lower-case name used in requests, e.g. "conciseness".</summary>
    string Metric { get; }

    /// <summary>Scores the response. <see cref="EvaluationOutcome.Score"/> is in [0, 1].</summary>
    ValueTask<EvaluationOutcome> EvaluateAsync(EvaluationContext context, CancellationToken cancellationToken);
}
