using System.Text.Json.Nodes;

namespace EvalQueue.Core.Jobs.Submission;

/// <summary>Input to the submission service. Fields are nullable: nothing is trusted until validated.</summary>
public sealed record SubmitJobCommand(
    string? Prompt,
    string? Provider,
    string? Model,
    JsonObject? Parameters,
    string? EvaluatorMetric);
