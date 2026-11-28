namespace EvalQueue.Core.Jobs;

/// <summary>
/// Result of running the job's evaluator. Provisional: the shape is finalised when the
/// evaluation requirements (conciseness, relevance, ...) are decided.
/// </summary>
public sealed record EvaluationOutcome(string Metric, double Score, string DetailsJson);
