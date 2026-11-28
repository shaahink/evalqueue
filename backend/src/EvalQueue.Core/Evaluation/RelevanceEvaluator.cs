using System.Text.Json.Nodes;
using EvalQueue.Core.Jobs;

namespace EvalQueue.Core.Evaluation;

/// <summary>
/// Placeholder heuristic until the evaluation requirements are settled: the fraction of the
/// prompt's content terms (distinct, non-stop-words) that appear in the response.
/// </summary>
public sealed class RelevanceEvaluator : IEvaluator
{
    private const int MaxMissingTermsReported = 10;

    public string Metric => "relevance";

    public ValueTask<EvaluationOutcome> EvaluateAsync(EvaluationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var promptTerms = TextTokenizer.ContentTerms(context.Prompt);
        if (promptTerms.Count == 0)
        {
            var empty = new JsonObject
            {
                ["matchedTerms"] = 0,
                ["promptTerms"] = 0,
                ["reason"] = "The prompt has no content terms to match.",
            };
            return ValueTask.FromResult(new EvaluationOutcome(Metric, 0, empty.ToJsonString()));
        }

        var responseWords = TextTokenizer.Words(context.Response).ToHashSet(StringComparer.Ordinal);
        var missing = promptTerms.Where(t => !responseWords.Contains(t)).ToList();
        var matched = promptTerms.Count - missing.Count;
        var score = (double)matched / promptTerms.Count;

        var details = new JsonObject
        {
            ["matchedTerms"] = matched,
            ["promptTerms"] = promptTerms.Count,
            ["missingTerms"] = new JsonArray([.. missing.Take(MaxMissingTermsReported).Select(t => (JsonNode)t)]),
        };
        return ValueTask.FromResult(new EvaluationOutcome(Metric, Math.Round(score, 4), details.ToJsonString()));
    }
}
