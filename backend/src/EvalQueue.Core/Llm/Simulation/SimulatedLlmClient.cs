using System.Text.Json;
using System.Text.Json.Nodes;
using EvalQueue.Core.Evaluation;
using EvalQueue.Core.Jobs;

namespace EvalQueue.Core.Llm.Simulation;

/// <summary>
/// Stands in for a provider API. Nothing leaves the process: the "response" is built from the
/// prompt deterministically, latency is a delay on the injected clock, and failures come from
/// configured rates or a <c>parameters.simulate</c> directive.
/// </summary>
public sealed class SimulatedLlmClient(
    LlmProvider provider,
    SimulatorOptions options,
    TimeProvider clock,
    Random random) : ILlmClient
{
    private const double DefaultTemperature = 0.7;
    private const int MaxFocusTerms = 8;

    private static readonly string[] Filler =
    [
        "Start with the core idea, then add detail only where it changes the outcome.",
        "In practice this means trading a little latency for much better reliability.",
        "A common pitfall is retrying too aggressively, which amplifies an outage.",
        "Measure the effect before and after, so the improvement is visible.",
        "Keep the failure modes explicit and observable.",
        "The same reasoning applies at larger scale, with more moving parts.",
        "Edge cases deserve their own tests, because they fail in production first.",
    ];

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Provider != provider)
        {
            throw new ArgumentException($"This client simulates {provider}, not {request.Provider}.", nameof(request));
        }

        var parameters = ParseParameters(request.ParametersJson);
        var directive = options.AllowRequestOverrides ? SimulationDirective.Read(parameters) : null;
        var forceFailure = directive is not null && request.AttemptNumber <= directive.FailTimes;

        if (forceFailure && directive!.FailureKind == SimulatedFailureKind.Timeout)
        {
            // Hang until the worker's per-attempt timeout (or shutdown) cancels the call.
            await Task.Delay(Timeout.InfiniteTimeSpan, clock, cancellationToken).ConfigureAwait(false);
        }

        var latency = NextLatency();
        if (latency > TimeSpan.Zero)
        {
            await Task.Delay(latency, clock, cancellationToken).ConfigureAwait(false);
        }

        if (forceFailure)
        {
            var kind = directive!.FailureKind == SimulatedFailureKind.Permanent ? FailureKind.Permanent : FailureKind.Transient;
            throw new LlmCallException(kind,
                $"Simulated {kind.ToString().ToLowerInvariant()} failure forced by parameters.simulate "
                + $"(attempt {request.AttemptNumber} of the first {directive.FailTimes}).");
        }

        if (directive is null)
        {
            ThrowOnRandomFailure();
        }

        var text = BuildText(request, parameters);
        return new LlmResponse(text, EstimateTokens(request.Prompt), EstimateTokens(text), latency);
    }

    private void ThrowOnRandomFailure()
    {
        var roll = random.NextDouble();
        if (roll < options.PermanentFailureRate)
        {
            throw new LlmCallException(FailureKind.Permanent, "Simulated invalid request (HTTP 400) from the provider.");
        }

        if (roll < options.PermanentFailureRate + options.TransientFailureRate)
        {
            throw new LlmCallException(FailureKind.Transient, "Simulated rate limit (HTTP 429) from the provider.");
        }
    }

    private TimeSpan NextLatency()
    {
        var spread = (options.MaxLatency - options.MinLatency).Ticks;
        return options.MinLatency + TimeSpan.FromTicks((long)(spread * random.NextDouble()));
    }

    private string BuildText(LlmRequest request, JsonObject? parameters)
    {
        var opening = provider == LlmProvider.Anthropic
            ? $"[simulated {request.Model}] Happy to help with that."
            : $"[simulated {request.Model}] Here is a direct answer.";

        var terms = TextTokenizer.ContentTerms(request.Prompt).Take(MaxFocusTerms).ToList();
        var focus = terms.Count > 0 ? $" This covers {string.Join(", ", terms)}." : string.Empty;

        // Higher temperature -> chattier: 1 sentence at 0, 5 at 2.
        var temperature = Math.Clamp(ReadNumber(parameters, "temperature") ?? DefaultTemperature, 0, 2);
        var sentences = 1 + (int)Math.Round(temperature * 2, MidpointRounding.AwayFromZero);
        var start = (int)(StableHash(request.Prompt) % (uint)Filler.Length);
        var body = string.Join(' ', Enumerable.Range(0, sentences).Select(i => Filler[(start + i) % Filler.Length]));

        var text = $"{opening}{focus} {body}";
        if (ReadNumber(parameters, "max_tokens") is { } maxTokens && maxTokens >= 1)
        {
            var maxChars = (int)Math.Min(text.Length, maxTokens * 4);
            text = text[..maxChars];
        }

        return text;
    }

    private static JsonObject? ParseParameters(string json)
    {
        try
        {
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static double? ReadNumber(JsonObject? parameters, string key) =>
        parameters?[key] is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<double>(out var number)
            ? number
            : null;

    // ~4 characters per token, the usual rule of thumb.
    private static int EstimateTokens(string text) => Math.Max(1, (text.Length + 3) / 4);

    // FNV-1a: stable across processes, unlike string.GetHashCode.
    private static uint StableHash(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text)
        {
            hash = (hash ^ c) * 16777619u;
        }

        return hash;
    }
}
