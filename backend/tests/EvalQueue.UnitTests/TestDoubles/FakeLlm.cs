using EvalQueue.Core.Jobs;
using EvalQueue.Core.Llm;

namespace EvalQueue.UnitTests.TestDoubles;

/// <summary>An LLM client whose behaviour is a delegate; records every request.</summary>
public sealed class FakeLlm(Func<LlmRequest, CancellationToken, Task<LlmResponse>> behaviour)
    : ILlmClient, ILlmClientResolver
{
    public static readonly LlmResponse DefaultResponse =
        new("Exponential backoff spaces out retries.", 5, 7, TimeSpan.FromMilliseconds(250));

    public List<LlmRequest> Requests { get; } = [];

    public static FakeLlm Returning(LlmResponse? response = null) =>
        new((_, _) => Task.FromResult(response ?? DefaultResponse));

    public static FakeLlm Throwing(Exception exception) => new((_, _) => Task.FromException<LlmResponse>(exception));

    /// <summary>Never completes on its own; ends only when the token is cancelled.</summary>
    public static FakeLlm Hanging(TimeProvider clock) =>
        new(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, clock, ct);
            return DefaultResponse;
        });

    public ILlmClient ForProvider(LlmProvider provider) => this;

    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return behaviour(request, cancellationToken);
    }
}
