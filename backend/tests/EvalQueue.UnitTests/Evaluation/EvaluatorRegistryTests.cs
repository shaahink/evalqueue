using EvalQueue.Core.Evaluation;
using EvalQueue.Core.Jobs;

namespace EvalQueue.UnitTests.Evaluation;

public sealed class EvaluatorRegistryTests
{
    private sealed class StubEvaluator(string metric) : IEvaluator
    {
        public string Metric => metric;

        public ValueTask<EvaluationOutcome> EvaluateAsync(EvaluationContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new EvaluationOutcome(metric, 1, "{}"));
    }

    [Fact]
    public void Registry_ExposesSortedMetricsAndResolvesEvaluators()
    {
        var relevance = new StubEvaluator("relevance");
        var conciseness = new StubEvaluator("conciseness");

        var registry = new EvaluatorRegistry([relevance, conciseness]);

        registry.Metrics.ShouldBe(["conciseness", "relevance"]);
        registry.IsKnown("relevance").ShouldBeTrue();
        registry.TryGet("conciseness", out var resolved).ShouldBeTrue();
        resolved.ShouldBeSameAs(conciseness);
    }

    [Fact]
    public void Registry_UnknownMetric_IsNotResolved()
    {
        var registry = new EvaluatorRegistry([new StubEvaluator("relevance")]);

        registry.IsKnown("bleu").ShouldBeFalse();
        registry.TryGet("bleu", out var evaluator).ShouldBeFalse();
        evaluator.ShouldBeNull();
    }

    [Fact]
    public void Registry_LookupIsExact_CallersNormaliseFirst()
    {
        new EvaluatorRegistry([new StubEvaluator("relevance")]).IsKnown("Relevance").ShouldBeFalse();
    }

    [Fact]
    public void Registry_NewEvaluatorPlugsInWithoutOtherChanges()
    {
        var registry = new EvaluatorRegistry([new StubEvaluator("relevance"), new StubEvaluator("toxicity")]);

        registry.IsKnown("toxicity").ShouldBeTrue();
    }

    [Fact]
    public void Registry_DuplicateMetric_Throws()
    {
        Should.Throw<ArgumentException>(() =>
            new EvaluatorRegistry([new StubEvaluator("relevance"), new StubEvaluator("relevance")]));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Relevance")]
    [InlineData(" relevance")]
    public void Registry_MetricNameNotTrimmedLowerCase_Throws(string metric)
    {
        Should.Throw<ArgumentException>(() => new EvaluatorRegistry([new StubEvaluator(metric)]));
    }

    [Fact]
    public void Registry_Empty_IsAllowed()
    {
        new EvaluatorRegistry([]).Metrics.ShouldBeEmpty();
    }
}
