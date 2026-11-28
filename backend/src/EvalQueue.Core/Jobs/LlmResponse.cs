namespace EvalQueue.Core.Jobs;

/// <summary>Result of the (simulated) LLM call. Stored as columns on the job.</summary>
public sealed record LlmResponse(string Text, int PromptTokens, int CompletionTokens, TimeSpan Latency);
