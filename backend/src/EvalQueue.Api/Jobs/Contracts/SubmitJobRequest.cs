using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using EvalQueue.Core.Jobs.Submission;

namespace EvalQueue.Api.Jobs.Contracts;

/// <summary>
/// Body of POST /jobs. Validation happens in the submission service, not in model binding, so every
/// field is nullable here and a missing field is reported as a validation error.
/// </summary>
public sealed record SubmitJobRequest(
    [property: Required, Description("Prompt to send to the (simulated) LLM. 1-32,000 characters after sanitisation.")]
    string? Prompt,
    [property: Required, Description("LLM provider: \"openai\" or \"anthropic\" (case-insensitive).")]
    string? Provider,
    [property: Required, Description("Model id; must be on the allowlist for the provider, e.g. \"gpt-5\", \"claude-sonnet-5-5\".")]
    string? Model,
    [property: Required, Description("Evaluator metric, e.g. \"conciseness\" or \"relevance\" (case-insensitive).")]
    string? EvaluatorMetric,
    [property: Description("Optional provider settings as a JSON object. Known keys are checked: temperature (0-2), top_p (0-1), max_tokens (positive integer). Other keys are stored as given.")]
    JsonObject? Parameters = null)
{
    public SubmitJobCommand ToCommand() => new(Prompt, Provider, Model, Parameters, EvaluatorMetric);
}
