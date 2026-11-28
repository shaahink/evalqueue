using System.Text.Json.Nodes;
using EvalQueue.Core.Evaluation;

namespace EvalQueue.UnitTests.Evaluation;

public sealed class RelevanceEvaluatorTests
{
    private static readonly RelevanceEvaluator Evaluator = new();

    private static async Task<(double Score, JsonObject Details)> Evaluate(string prompt, string response)
    {
        var outcome = await Evaluator.EvaluateAsync(new EvaluationContext(prompt, response, "{}"), CancellationToken.None);
        outcome.Metric.ShouldBe("relevance");
        return (outcome.Score, JsonNode.Parse(outcome.DetailsJson)!.AsObject());
    }

    [Fact]
    public void Metric_IsRelevance()
    {
        Evaluator.Metric.ShouldBe("relevance");
    }

    [Fact]
    public async Task Evaluate_ResponseCoversEveryPromptTerm_ScoresOne()
    {
        (await Evaluate("exponential backoff retries", "Retries use exponential backoff.")).Score.ShouldBe(1.0);
    }

    [Fact]
    public async Task Evaluate_NoSharedTerms_ScoresZero()
    {
        (await Evaluate("exponential backoff retries", "Bananas are yellow.")).Score.ShouldBe(0);
    }

    [Fact]
    public async Task Evaluate_PartialOverlap_ScoresTheFractionOfPromptTermsCovered()
    {
        var (score, details) = await Evaluate("queue worker lease backoff", "The worker takes a lease.");

        score.ShouldBe(0.5);
        details["matchedTerms"]!.GetValue<int>().ShouldBe(2);
        details["promptTerms"]!.GetValue<int>().ShouldBe(4);
        details["missingTerms"]!.AsArray().Select(n => n!.GetValue<string>()).ShouldBe(["queue", "backoff"]);
    }

    [Fact]
    public async Task Evaluate_IsCaseInsensitive()
    {
        (await Evaluate("POSTGRESQL Queue", "postgresql queue")).Score.ShouldBe(1.0);
    }

    [Fact]
    public async Task Evaluate_StopWordsAndPunctuation_AreIgnored()
    {
        // Content terms of the prompt: "what", "dead", "letter", "queue" minus stop words -> dead, letter, queue.
        (await Evaluate("What is a dead-letter queue?", "A dead letter queue.")).Score.ShouldBe(1.0);
    }

    [Fact]
    public async Task Evaluate_RepeatedPromptTerms_CountOnce()
    {
        (await Evaluate("queue queue queue lease", "queue")).Score.ShouldBe(0.5);
    }

    [Fact]
    public async Task Evaluate_PromptWithNoContentTerms_ScoresZeroWithReason()
    {
        var (score, details) = await Evaluate("is it the?", "Anything at all.");

        score.ShouldBe(0);
        details["promptTerms"]!.GetValue<int>().ShouldBe(0);
        details["reason"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Evaluate_EmptyResponse_ScoresZero()
    {
        (await Evaluate("exponential backoff", "")).Score.ShouldBe(0);
    }

    [Fact]
    public async Task Evaluate_NonLatinTerms_AreMatched()
    {
        // Persian: "queue" and "worker".
        (await Evaluate("\u0635\u0641 \u06A9\u0627\u0631\u06AF\u0631", "\u06A9\u0627\u0631\u06AF\u0631 \u0635\u0641")).Score.ShouldBe(1.0);
    }

    [Fact]
    public async Task Evaluate_MissingTerms_AreCappedAtTen()
    {
        var prompt = string.Join(' ', Enumerable.Range(1, 25).Select(i => $"term{i}"));

        var (_, details) = await Evaluate(prompt, "nothing relevant");

        details["missingTerms"]!.AsArray().Count.ShouldBe(10);
    }
}
