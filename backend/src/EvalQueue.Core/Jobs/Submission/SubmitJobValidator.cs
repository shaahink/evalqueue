using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EvalQueue.Core.Evaluation;
using EvalQueue.Core.Llm;
using EvalQueue.Core.Llm.Simulation;
using EvalQueue.Core.Prompts;

namespace EvalQueue.Core.Jobs.Submission;

/// <summary>
/// Validates and normalises a submission. Pure: no I/O. Reports every problem at once, keyed by the
/// request field name ("prompt", "parameters.temperature", ...).
/// </summary>
public sealed class SubmitJobValidator(
    IModelCatalog models,
    IEvaluatorCatalog evaluators,
    SubmissionOptions options)
{
    public SubmitJobValidation Validate(SubmitJobCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        var errors = new Errors();
        var (prompt, sanitization) = ValidatePrompt(command.Prompt, errors);
        var provider = ValidateProvider(command.Provider, errors);
        var model = ValidateModel(command.Model, provider, errors);
        var parametersJson = ValidateParameters(command.Parameters, errors);
        var metric = ValidateMetric(command.EvaluatorMetric, errors);

        if (errors.Count > 0)
        {
            return new SubmitJobValidation(null, sanitization, errors.ToDictionary());
        }

        var definition = new JobDefinition(prompt!, provider!.Value, model!, parametersJson!, metric!, []);
        return new SubmitJobValidation(definition, sanitization, errors.ToDictionary());
    }

    private (string? Prompt, PromptSanitizationResult? Sanitization) ValidatePrompt(string? prompt, Errors errors)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            errors.Add("prompt", "Prompt is required.");
            return (null, null);
        }

        var sanitization = PromptSanitizer.Sanitize(prompt);
        if (sanitization.ContainsInvalidUnicode)
        {
            errors.Add("prompt", "Prompt contains invalid Unicode (an unpaired surrogate).");
            return (null, sanitization);
        }

        if (sanitization.Text.Length == 0)
        {
            errors.Add("prompt", "Prompt is empty after removing invisible and control characters.");
            return (null, sanitization);
        }

        var length = sanitization.Text.EnumerateRunes().Count();
        if (length > options.MaxPromptLength)
        {
            errors.Add("prompt", Invariant(
                $"Prompt must be at most {options.MaxPromptLength} characters after sanitisation (was {length})."));
            return (null, sanitization);
        }

        return (sanitization.Text, sanitization);
    }

    private static LlmProvider? ValidateProvider(string? provider, Errors errors)
    {
        if (string.IsNullOrWhiteSpace(provider))
        {
            errors.Add("provider", "Provider is required.");
            return null;
        }

        if (!LlmProviderNames.TryParse(provider, out var parsed))
        {
            errors.Add("provider", $"Unknown provider '{provider}'. Supported: {string.Join(", ", LlmProviderNames.All)}.");
            return null;
        }

        return parsed;
    }

    private string? ValidateModel(string? model, LlmProvider? provider, Errors errors)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            errors.Add("model", "Model is required.");
            return null;
        }

        var trimmed = model.Trim();
        if (provider is { } known && !models.IsSupported(known, trimmed))
        {
            errors.Add("model", $"Model '{trimmed}' is not supported for provider '{LlmProviderNames.ToName(known)}'. "
                + $"Supported: {string.Join(", ", models.ModelsFor(known))}.");
            return null;
        }

        return trimmed;
    }

    private string? ValidateParameters(JsonObject? parameters, Errors errors)
    {
        if (parameters is null)
        {
            return "{}";
        }

        var json = parameters.ToJsonString();
        if (Encoding.UTF8.GetByteCount(json) > options.MaxParametersBytes)
        {
            errors.Add("parameters", Invariant($"Parameters must be at most {options.MaxParametersBytes} bytes of JSON."));
            return null;
        }

        var before = errors.Count;
        ValidateNumberInRange(parameters, "temperature", 0, 2, errors);
        ValidateNumberInRange(parameters, "top_p", 0, 1, errors);
        ValidatePositiveInteger(parameters, "max_tokens", errors);
        ValidateSimulationDirective(parameters, errors);

        return errors.Count == before ? json : null;
    }

    private static void ValidateSimulationDirective(JsonObject parameters, Errors errors)
    {
        if (parameters.TryGetPropertyValue(SimulationDirective.ParameterName, out var node)
            && !SimulationDirective.TryParse(node, out _, out var error))
        {
            errors.Add($"parameters.{SimulationDirective.ParameterName}", error);
        }
    }

    private string? ValidateMetric(string? metric, Errors errors)
    {
        if (string.IsNullOrWhiteSpace(metric))
        {
            errors.Add("evaluatorMetric", "Evaluator metric is required.");
            return null;
        }

        var normalized = metric.Trim().ToLowerInvariant();
        if (!evaluators.IsKnown(normalized))
        {
            errors.Add("evaluatorMetric",
                $"Unknown evaluator metric '{metric.Trim()}'. Supported: {string.Join(", ", evaluators.Metrics)}.");
            return null;
        }

        return normalized;
    }

    private static void ValidateNumberInRange(JsonObject parameters, string key, double min, double max, Errors errors)
    {
        if (!parameters.TryGetPropertyValue(key, out var node))
        {
            return;
        }

        if (node is JsonValue value
            && value.GetValueKind() == JsonValueKind.Number
            && value.TryGetValue<double>(out var number)
            && number >= min
            && number <= max)
        {
            return;
        }

        errors.Add($"parameters.{key}", Invariant($"Must be a number between {min} and {max}."));
    }

    private static void ValidatePositiveInteger(JsonObject parameters, string key, Errors errors)
    {
        if (!parameters.TryGetPropertyValue(key, out var node))
        {
            return;
        }

        if (node is JsonValue value
            && value.GetValueKind() == JsonValueKind.Number
            && value.TryGetValue<int>(out var number)
            && number > 0)
        {
            return;
        }

        errors.Add($"parameters.{key}", "Must be a positive whole number (at most 2147483647).");
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private sealed class Errors
    {
        private readonly Dictionary<string, List<string>> _errors = new(StringComparer.Ordinal);

        public int Count => _errors.Count;

        public void Add(string key, string message)
        {
            if (!_errors.TryGetValue(key, out var messages))
            {
                _errors[key] = messages = [];
            }

            messages.Add(message);
        }

        public Dictionary<string, string[]> ToDictionary() =>
            _errors.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal);
    }
}
