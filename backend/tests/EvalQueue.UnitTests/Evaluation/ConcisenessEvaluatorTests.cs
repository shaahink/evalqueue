using System.Text.Json.Nodes;
using EvalQueue.Core.Evaluation;

namespace EvalQueue.UnitTests.Evaluation;

public sealed class ConcisenessEvaluatorTests
{
    private static readonly ConcisenessEvaluator Evaluator = new(new ConcisenessOptions { TargetWords = 10 });

    private static async Task<(double Score, JsonObject Details)> Evaluate(string response, string prompt = "Explain queues.")
    {
        var outcome = await Evaluator.EvaluateAsync(new EvaluationContext(prompt, response, "{}"), CancellationToken.None);
        outcome.Metric.ShouldBe("conciseness");
        return (outcome.Score, JsonNode.Parse(outcome.DetailsJson)!.AsObject());
    }

    private static string Words(int count) => string.Join(' ', Enumerable.Range(1, count).Select(i => $"word{i}"));

    [Fact]
    public void Metric_IsConciseness()
    {
        Evaluator.Metric.ShouldBe("conciseness");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(10)]
    public async Task Evaluate_AtOrUnderTarget_ScoresOne(int words)
    {
        (await Evaluate(Words(words))).Score.ShouldBe(1.0);
    }

    [Theory]
    [InlineData(20, 0.5)]
    [InlineData(40, 0.25)]
    [InlineData(11, 0.9091)]
    public async Task Evaluate_OverTarget_ScoreDecaysAsTargetOverWordCount(int words, double expected)
    {
        (await Evaluate(Words(words))).Score.ShouldBe(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n\t ")]
    [InlineData("... !!! ---")]
    public async Task Evaluate_NoWords_ScoresZero(string response)
    {
        var (score, details) = await Evaluate(response);

        score.ShouldBe(0);
        details["wordCount"]!.GetValue<int>().ShouldBe(0);
    }

    [Fact]
    public async Task Evaluate_ReportsWordCountAndTargetInDetails()
    {
        var (_, details) = await Evaluate(Words(20));

        details["wordCount"]!.GetValue<int>().ShouldBe(20);
        details["targetWords"]!.GetValue<int>().ShouldBe(10);
    }

    [Fact]
    public async Task Evaluate_PunctuationDoesNotCountAsWords()
    {
        var (_, details) = await Evaluate("Hello, world! It's -- fine.");

        details["wordCount"]!.GetValue<int>().ShouldBe(5); // hello, world, it, s, fine
    }

    [Fact]
    public async Task Evaluate_NonLatinWords_AreCounted()
    {
        var (_, details) = await Evaluate("\u0633\u0644\u0627\u0645 \u062F\u0646\u06CC\u0627 \u4F60\u597D");

        details["wordCount"]!.GetValue<int>().ShouldBe(3);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Constructor_NonPositiveTarget_Throws(int target)
    {
        Should.Throw<ArgumentOutOfRangeException>(() => new ConcisenessEvaluator(new ConcisenessOptions { TargetWords = target }));
    }
}
