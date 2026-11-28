using System.Text.Json.Nodes;
using EvalQueue.Core.Jobs;

namespace EvalQueue.Core.Evaluation;

/// <summary>Configuration section "Evaluation:Conciseness".</summary>
public sealed class ConcisenessOptions
{
    public const string SectionName = "Evaluation:Conciseness";

    /// <summary>Responses at or under this many words score 1.</summary>
    public int TargetWords { get; set; } = 60;
}

/// <summary>
/// Placeholder heuristic until the evaluation requirements are settled: 1 at or under the target
/// word count, then <c>target / words</c>, so twice the target scores 0.5. An empty response scores 0.
/// </summary>
public sealed class ConcisenessEvaluator : IEvaluator
{
    private readonly int _targetWords;

    public ConcisenessEvaluator(ConcisenessOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.TargetWords, 1, nameof(options));
        _targetWords = options.TargetWords;
    }

    public string Metric => "conciseness";

    public ValueTask<EvaluationOutcome> EvaluateAsync(EvaluationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var wordCount = TextTokenizer.Words(context.Response).Count;
        var score = wordCount switch
        {
            0 => 0.0,
            _ when wordCount <= _targetWords => 1.0,
            _ => (double)_targetWords / wordCount,
        };

        var details = new JsonObject { ["wordCount"] = wordCount, ["targetWords"] = _targetWords };
        return ValueTask.FromResult(new EvaluationOutcome(Metric, Math.Round(score, 4), details.ToJsonString()));
    }
}
