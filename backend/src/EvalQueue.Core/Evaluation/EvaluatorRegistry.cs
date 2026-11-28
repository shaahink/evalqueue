using System.Diagnostics.CodeAnalysis;

namespace EvalQueue.Core.Evaluation;

public interface IEvaluatorRegistry : IEvaluatorCatalog
{
    bool TryGet(string metric, [NotNullWhen(true)] out IEvaluator? evaluator);
}

/// <summary>All registered <see cref="IEvaluator"/>s, keyed by metric. Built once at startup.</summary>
public sealed class EvaluatorRegistry : IEvaluatorRegistry
{
    private readonly Dictionary<string, IEvaluator> _evaluators = new(StringComparer.Ordinal);

    public EvaluatorRegistry(IEnumerable<IEvaluator> evaluators)
    {
        ArgumentNullException.ThrowIfNull(evaluators);

        foreach (var evaluator in evaluators)
        {
            var metric = evaluator.Metric;
            if (string.IsNullOrWhiteSpace(metric) || metric.Length != metric.Trim().Length || metric.Any(char.IsUpper))
            {
                throw new ArgumentException(
                    $"Evaluator {evaluator.GetType().Name} has metric '{metric}'; metrics must be non-empty, trimmed and lower-case.",
                    nameof(evaluators));
            }

            if (!_evaluators.TryAdd(metric, evaluator))
            {
                throw new ArgumentException(
                    $"Metric '{metric}' is registered twice ({_evaluators[metric].GetType().Name}, {evaluator.GetType().Name}).",
                    nameof(evaluators));
            }
        }

        Metrics = [.. _evaluators.Keys.Order(StringComparer.Ordinal)];
    }

    public IReadOnlyCollection<string> Metrics { get; }

    public bool IsKnown(string metric) => _evaluators.ContainsKey(metric);

    public bool TryGet(string metric, [NotNullWhen(true)] out IEvaluator? evaluator) =>
        _evaluators.TryGetValue(metric, out evaluator);
}
