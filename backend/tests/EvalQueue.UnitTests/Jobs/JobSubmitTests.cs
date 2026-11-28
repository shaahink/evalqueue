using EvalQueue.Core.Jobs;
using Microsoft.Extensions.Time.Testing;

namespace EvalQueue.UnitTests.Jobs;

public sealed class JobSubmitTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 10, 30, 0, TimeSpan.Zero);

    private static JobDefinition Definition(
        string prompt = "Summarise this text.",
        string model = "gpt-5",
        string parametersJson = """{"temperature":0.2}""",
        string metric = "conciseness",
        IReadOnlyList<string>? signals = null) =>
        new(prompt, LlmProvider.OpenAI, model, parametersJson, metric, signals ?? []);

    [Fact]
    public void Submit_ValidDefinition_CreatesQueuedJobDueNow()
    {
        var clock = new FakeTimeProvider(Now);

        var job = Job.Submit(Definition(), maxAttempts: 3, clock.GetUtcNow());

        job.Status.ShouldBe(JobStatus.Queued);
        job.AttemptCount.ShouldBe(0);
        job.NextAttemptAt.ShouldBe(Now);
        job.CreatedAt.ShouldBe(Now);
        job.UpdatedAt.ShouldBe(Now);
        job.LeaseToken.ShouldBeNull();
        job.LeaseExpiresAt.ShouldBeNull();
        job.LastError.ShouldBeNull();
        job.Response.ShouldBeNull();
        job.Evaluation.ShouldBeNull();
        job.CompletedAt.ShouldBeNull();
        job.Attempts.ShouldBeEmpty();
    }

    [Fact]
    public void Submit_ValidDefinition_CopiesSubmittedFields()
    {
        var definition = new JobDefinition(
            "Explain queues.", LlmProvider.Anthropic, "claude-sonnet-5-5", """{"max_tokens":256}""", "relevance",
            ["instruction_override"]);

        var job = Job.Submit(definition, maxAttempts: 3, Now);

        job.Prompt.ShouldBe("Explain queues.");
        job.Provider.ShouldBe(LlmProvider.Anthropic);
        job.Model.ShouldBe("claude-sonnet-5-5");
        job.ParametersJson.ShouldBe("""{"max_tokens":256}""");
        job.EvaluatorMetric.ShouldBe("relevance");
        job.PromptRiskSignals.ShouldBe(["instruction_override"]);
    }

    [Fact]
    public void Submit_RiskSignalsListMutatedAfterwards_JobIsUnaffected()
    {
        var signals = new List<string> { "instruction_override" };

        var job = Job.Submit(Definition(signals: signals), maxAttempts: 3, Now);
        signals.Add("role_marker_spoofing");

        job.PromptRiskSignals.ShouldBe(["instruction_override"]);
    }

    [Fact]
    public void Submit_NonUtcTimestamp_IsStoredAsTheSameInstantInUtc()
    {
        var tehran = new DateTimeOffset(2026, 11, 28, 14, 0, 0, TimeSpan.FromHours(3.5));

        var job = Job.Submit(Definition(), maxAttempts: 3, tehran);

        job.CreatedAt.Offset.ShouldBe(TimeSpan.Zero);
        job.CreatedAt.ShouldBe(tehran);
        job.NextAttemptAt.Offset.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public void Submit_AssignsVersion7Id()
    {
        var job = Job.Submit(Definition(), maxAttempts: 3, Now);

        job.Id.ShouldNotBe(Guid.Empty);
        job.Id.Version.ShouldBe(7);
    }

    [Fact]
    public void Submit_ConsecutiveSubmits_IdsSortByCreationTime()
    {
        var first = Job.Submit(Definition(), maxAttempts: 3, Now);
        var second = Job.Submit(Definition(), maxAttempts: 3, Now.AddMilliseconds(1));

        // Canonical (database) order of uuids is the order of their string form.
        string.CompareOrdinal(first.Id.ToString(), second.Id.ToString()).ShouldBeLessThan(0);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(10)]
    public void Submit_MaxAttempts_IsCopiedOntoTheJob(int maxAttempts)
    {
        Job.Submit(Definition(), maxAttempts, Now).MaxAttempts.ShouldBe(maxAttempts);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Submit_MaxAttemptsBelowOne_Throws(int maxAttempts)
    {
        Should.Throw<ArgumentOutOfRangeException>(() => Job.Submit(Definition(), maxAttempts, Now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Submit_BlankPrompt_Throws(string prompt)
    {
        Should.Throw<ArgumentException>(() => Job.Submit(Definition(prompt: prompt), 3, Now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Submit_BlankModel_Throws(string model)
    {
        Should.Throw<ArgumentException>(() => Job.Submit(Definition(model: model), 3, Now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Submit_BlankMetric_Throws(string metric)
    {
        Should.Throw<ArgumentException>(() => Job.Submit(Definition(metric: metric), 3, Now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Submit_BlankParametersJson_Throws(string parametersJson)
    {
        Should.Throw<ArgumentException>(() => Job.Submit(Definition(parametersJson: parametersJson), 3, Now));
    }

    [Fact]
    public void Submit_NullDefinition_Throws()
    {
        Should.Throw<ArgumentNullException>(() => Job.Submit(null!, 3, Now));
    }
}
