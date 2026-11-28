using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EvalQueue.Core.Llm.Simulation;

public enum SimulatedFailureKind
{
    Transient,
    Permanent,

    /// <summary>The call hangs until the worker's per-attempt timeout cancels it (a transient failure).</summary>
    Timeout,
}

/// <summary>
/// <c>parameters.simulate</c>: forces the first <see cref="FailTimes"/> attempts to fail, so retries and
/// dead-lettering can be shown on demand. Honoured only when the simulator allows request overrides
/// (Development); validated everywhere so typos are caught at submit.
/// </summary>
public sealed record SimulationDirective(int FailTimes, SimulatedFailureKind FailureKind)
{
    public const string ParameterName = "simulate";
    public const int MaxFailTimes = 10;

    private const string Shape = "Must be an object like {\"failTimes\": 2, \"failureKind\": \"transient\"}.";

    public static bool TryParse(
        JsonNode? node,
        [NotNullWhen(true)] out SimulationDirective? directive,
        [NotNullWhen(false)] out string? error)
    {
        directive = null;
        if (node is not JsonObject properties)
        {
            error = Shape;
            return false;
        }

        var failTimes = 1;
        var kind = SimulatedFailureKind.Transient;
        foreach (var (key, value) in properties)
        {
            switch (key)
            {
                case "failTimes":
                    if (value is not JsonValue number
                        || number.GetValueKind() != JsonValueKind.Number
                        || !number.TryGetValue(out failTimes)
                        || failTimes is < 0 or > MaxFailTimes)
                    {
                        error = $"failTimes must be a whole number from 0 to {MaxFailTimes}.";
                        return false;
                    }

                    break;

                case "failureKind":
                    if (value is not JsonValue text
                        || text.GetValueKind() != JsonValueKind.String
                        || !TryParseKind(text.GetValue<string>(), out kind))
                    {
                        error = "failureKind must be \"transient\", \"permanent\" or \"timeout\".";
                        return false;
                    }

                    break;

                default:
                    error = $"Unknown key '{key}'. Allowed: failTimes, failureKind.";
                    return false;
            }
        }

        directive = new SimulationDirective(failTimes, kind);
        error = null;
        return true;
    }

    /// <summary>Lenient read for the simulator: null when absent or malformed.</summary>
    public static SimulationDirective? Read(JsonObject? parameters) =>
        parameters is not null
        && parameters.TryGetPropertyValue(ParameterName, out var node)
        && TryParse(node, out var directive, out _)
            ? directive
            : null;

    private static bool TryParseKind(string value, out SimulatedFailureKind kind)
    {
        switch (value.Trim().ToUpperInvariant())
        {
            case "TRANSIENT":
                kind = SimulatedFailureKind.Transient;
                return true;
            case "PERMANENT":
                kind = SimulatedFailureKind.Permanent;
                return true;
            case "TIMEOUT":
                kind = SimulatedFailureKind.Timeout;
                return true;
            default:
                kind = default;
                return false;
        }
    }
}
