using EvalQueue.Core.Jobs;

namespace EvalQueue.Core.Llm;

/// <summary>One call to a (simulated) LLM. <paramref name="AttemptNumber"/> is 1-based.</summary>
public sealed record LlmRequest(LlmProvider Provider, string Model, string Prompt, string ParametersJson, int AttemptNumber);

/// <summary>
/// An LLM provider client. In this system every implementation is a simulator: no real provider
/// API is ever called. Failures are reported as <see cref="LlmCallException"/>.
/// </summary>
public interface ILlmClient
{
    Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken);
}

/// <summary>Resolves the client for a provider.</summary>
public interface ILlmClientResolver
{
    ILlmClient ForProvider(LlmProvider provider);
}

/// <summary>A failed LLM call, classified so the retry policy can choose backoff or dead-letter.</summary>
public sealed class LlmCallException : Exception
{
    public LlmCallException()
        : this(FailureKind.Transient, "LLM call failed.")
    {
    }

    public LlmCallException(string message)
        : this(FailureKind.Transient, message)
    {
    }

    public LlmCallException(string message, Exception innerException)
        : base(message, innerException)
    {
        Kind = FailureKind.Transient;
    }

    public LlmCallException(FailureKind kind, string message)
        : base(message)
    {
        Kind = kind;
    }

    public FailureKind Kind { get; }
}
