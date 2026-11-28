using EvalQueue.Core.Evaluation;
using EvalQueue.Core.Jobs;
using EvalQueue.Core.Llm;
using EvalQueue.Core.Queue;
using EvalQueue.UnitTests.TestDoubles;
using Microsoft.Extensions.Time.Testing;

namespace EvalQueue.UnitTests.Queue;

public sealed class JobProcessorTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(30);

    private readonly FakeTimeProvider _clock = new(Now);

    private JobProcessor Processor(FakeLlm llm, IEvaluatorRegistry? evaluators = null) =>
        new(llm, evaluators ?? TestCatalogs.Evaluators(), _clock, new WorkerOptions { AttemptTimeout = AttemptTimeout });

    private static Job ClaimedJob(string metric = "relevance", string prompt = "Exponential backoff for retries.")
    {
        var job = Job.Submit(
            new JobDefinition(prompt, LlmProvider.Anthropic, "claude-sonnet-5-5", """{"temperature":0.1}""", metric, []),
            maxAttempts: 3,
            Now);
        job.Claim(Guid.NewGuid(), Now, TimeSpan.FromSeconds(60));
        return job;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Process_LlmAndEvaluatorSucceed_ReturnsResponseAndEvaluation()
    {
        var llm = FakeLlm.Returning();

        var result = await Processor(llm).ProcessAsync(ClaimedJob(), Ct);

        var succeeded = result.ShouldBeOfType<ProcessingResult.Succeeded>();
        succeeded.Response.ShouldBe(FakeLlm.DefaultResponse);
        succeeded.Evaluation.Metric.ShouldBe("relevance");
        succeeded.Evaluation.Score.ShouldBe(1.0); // exponential, backoff, retries all appear in the response
    }

    [Fact]
    public async Task Process_SendsTheJobToTheLlmWithItsAttemptNumber()
    {
        var llm = FakeLlm.Returning();
        var job = ClaimedJob();

        await Processor(llm).ProcessAsync(job, Ct);

        llm.Requests.ShouldHaveSingleItem().ShouldBe(
            new LlmRequest(LlmProvider.Anthropic, "claude-sonnet-5-5", job.Prompt, job.ParametersJson, AttemptNumber: 1));
    }

    [Fact]
    public async Task Process_EvaluatorReceivesPromptAndResponse()
    {
        var evaluator = new RecordingEvaluator();

        await Processor(FakeLlm.Returning(), new EvaluatorRegistry([evaluator])).ProcessAsync(ClaimedJob("recording"), Ct);

        evaluator.Context.ShouldBe(new EvaluationContext("Exponential backoff for retries.", FakeLlm.DefaultResponse.Text, """{"temperature":0.1}"""));
    }

    [Theory]
    [InlineData(FailureKind.Transient)]
    [InlineData(FailureKind.Permanent)]
    public async Task Process_LlmCallFails_ReturnsFailureWithItsKind(FailureKind kind)
    {
        var result = await Processor(FakeLlm.Throwing(new LlmCallException(kind, "Simulated rate limit (HTTP 429).")))
            .ProcessAsync(ClaimedJob(), Ct);

        result.ShouldBe(new ProcessingResult.Failed(kind, "Simulated rate limit (HTTP 429)."));
    }

    [Fact]
    public async Task Process_LlmExceedsAttemptTimeout_ReturnsTransientFailure()
    {
        var task = Processor(FakeLlm.Hanging(_clock)).ProcessAsync(ClaimedJob(), Ct);

        _clock.Advance(AttemptTimeout - TimeSpan.FromMilliseconds(1));
        task.IsCompleted.ShouldBeFalse();
        _clock.Advance(TimeSpan.FromMilliseconds(1));

        var failed = (await task).ShouldBeOfType<ProcessingResult.Failed>();
        failed.Kind.ShouldBe(FailureKind.Transient);
        failed.Error.ShouldContain("timed out after 30");
    }

    [Fact]
    public async Task Process_ShutdownDuringLlmCall_ReturnsCancelled()
    {
        using var stopping = new CancellationTokenSource();
        var task = Processor(FakeLlm.Hanging(_clock)).ProcessAsync(ClaimedJob(), stopping.Token);

        await stopping.CancelAsync();

        (await task).ShouldBeOfType<ProcessingResult.Cancelled>();
    }

    [Fact]
    public async Task Process_ShutdownAlreadyRequested_ReturnsCancelledWithoutCallingTheLlm()
    {
        var llm = FakeLlm.Returning();
        using var stopping = new CancellationTokenSource();
        await stopping.CancelAsync();

        var result = await Processor(llm).ProcessAsync(ClaimedJob(), stopping.Token);

        result.ShouldBeOfType<ProcessingResult.Cancelled>();
        llm.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task Process_LlmThrowsUnexpectedException_ReturnsTransientFailure()
    {
        var result = await Processor(FakeLlm.Throwing(new InvalidOperationException("socket closed")))
            .ProcessAsync(ClaimedJob(), Ct);

        var failed = result.ShouldBeOfType<ProcessingResult.Failed>();
        failed.Kind.ShouldBe(FailureKind.Transient);
        failed.Error.ShouldContain("InvalidOperationException");
        failed.Error.ShouldContain("socket closed");
    }

    [Fact]
    public async Task Process_LlmThrowsCancellationThatIsNotOurs_ReturnsTransientFailure()
    {
        // e.g. an HTTP client's own timeout: not shutdown, not our attempt timeout.
        var result = await Processor(FakeLlm.Throwing(new TaskCanceledException("client timeout")))
            .ProcessAsync(ClaimedJob(), Ct);

        result.ShouldBeOfType<ProcessingResult.Failed>().Kind.ShouldBe(FailureKind.Transient);
    }

    [Fact]
    public async Task Process_EvaluatorThrows_ReturnsPermanentFailure()
    {
        var registry = new EvaluatorRegistry([new ThrowingEvaluator()]);

        var result = await Processor(FakeLlm.Returning(), registry).ProcessAsync(ClaimedJob("broken"), Ct);

        var failed = result.ShouldBeOfType<ProcessingResult.Failed>();
        failed.Kind.ShouldBe(FailureKind.Permanent);
        failed.Error.ShouldContain("broken");
        failed.Error.ShouldContain("division by zero");
    }

    [Fact]
    public async Task Process_MetricWithNoRegisteredEvaluator_ReturnsPermanentFailure()
    {
        var llm = FakeLlm.Returning();

        var result = await Processor(llm, new EvaluatorRegistry([])).ProcessAsync(ClaimedJob("relevance"), Ct);

        result.ShouldBeOfType<ProcessingResult.Failed>().Kind.ShouldBe(FailureKind.Permanent);
        llm.Requests.ShouldBeEmpty(); // fail fast: no point calling the LLM
    }

    [Fact]
    public async Task Process_JobNotProcessing_Throws()
    {
        var queued = Job.Submit(new JobDefinition("p", LlmProvider.OpenAI, "gpt-5", "{}", "relevance", []), 3, Now);

        await Should.ThrowAsync<ArgumentException>(() => Processor(FakeLlm.Returning()).ProcessAsync(queued, Ct));
    }

    private sealed class RecordingEvaluator : IEvaluator
    {
        public EvaluationContext? Context { get; private set; }

        public string Metric => "recording";

        public ValueTask<EvaluationOutcome> EvaluateAsync(EvaluationContext context, CancellationToken cancellationToken)
        {
            Context = context;
            return ValueTask.FromResult(new EvaluationOutcome(Metric, 1, "{}"));
        }
    }

    private sealed class ThrowingEvaluator : IEvaluator
    {
        public string Metric => "broken";

        public ValueTask<EvaluationOutcome> EvaluateAsync(EvaluationContext context, CancellationToken cancellationToken) =>
            throw new DivideByZeroException("division by zero");
    }
}
