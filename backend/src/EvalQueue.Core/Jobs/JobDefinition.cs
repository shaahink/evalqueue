namespace EvalQueue.Core.Jobs;

/// <summary>What was submitted for evaluation, already sanitised and validated.</summary>
public sealed record JobDefinition(
    string Prompt,
    LlmProvider Provider,
    string Model,
    string ParametersJson,
    string EvaluatorMetric,
    IReadOnlyList<string> PromptRiskSignals);
