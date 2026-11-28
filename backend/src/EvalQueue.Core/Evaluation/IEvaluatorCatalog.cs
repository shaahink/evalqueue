namespace EvalQueue.Core.Evaluation;

/// <summary>
/// The evaluator metrics a job may ask for. Backed by a fixed list until the evaluator registry
/// exists; the registry will implement this interface.
/// </summary>
public interface IEvaluatorCatalog
{
    /// <summary>Lower-case metric names, sorted.</summary>
    IReadOnlyCollection<string> Metrics { get; }

    /// <param name="metric">A metric name already trimmed and lower-cased.</param>
    bool IsKnown(string metric);
}
