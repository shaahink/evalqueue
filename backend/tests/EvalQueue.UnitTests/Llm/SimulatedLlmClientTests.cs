using EvalQueue.Core.Jobs;
using EvalQueue.Core.Llm;
using EvalQueue.Core.Llm.Simulation;
using EvalQueue.UnitTests.TestDoubles;
using Microsoft.Extensions.Time.Testing;

namespace EvalQueue.UnitTests.Llm;

public sealed class SimulatedLlmClientTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _clock = new(Now);

    private SimulatedLlmClient Client(
        LlmProvider provider = LlmProvider.OpenAI,
        double random = 0.5,
        double transientRate = 0,
        double permanentRate = 0,
        bool allowOverrides = true,
        int latencyMs = 0) =>
        new(
            provider,
            new SimulatorOptions
            {
                AllowRequestOverrides = allowOverrides,
                TransientFailureRate = transientRate,
                PermanentFailureRate = permanentRate,
                MinLatency = TimeSpan.FromMilliseconds(latencyMs),
                MaxLatency = TimeSpan.FromMilliseconds(latencyMs),
            },
            _clock,
            new FixedRandom(random));

    private static LlmRequest Request(
        string prompt = "Explain exponential backoff for queue retries.",
        string parametersJson = "{}",
        int attempt = 1,
        LlmProvider provider = LlmProvider.OpenAI) =>
        new(provider, provider == LlmProvider.OpenAI ? "gpt-5" : "claude-sonnet-5-5", prompt, parametersJson, attempt);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- Successful responses ---

    [Fact]
    public async Task Complete_SameRequest_ReturnsTheSameText()
    {
        var first = await Client().CompleteAsync(Request(), Ct);
        var second = await Client().CompleteAsync(Request(), Ct);

        first.Text.ShouldBe(second.Text);
    }

    [Fact]
    public async Task Complete_ResponseNamesTheModelAndMentionsPromptTerms()
    {
        var response = await Client().CompleteAsync(Request(), Ct);

        response.Text.ShouldContain("gpt-5");
        response.Text.ShouldContain("exponential");
        response.Text.ShouldContain("backoff");
    }

    [Fact]
    public async Task Complete_ProvidersProduceDifferentStyles()
    {
        var openAi = await Client(LlmProvider.OpenAI).CompleteAsync(Request(provider: LlmProvider.OpenAI), Ct);
        var anthropic = await Client(LlmProvider.Anthropic).CompleteAsync(Request(provider: LlmProvider.Anthropic), Ct);

        openAi.Text.ShouldNotBe(anthropic.Text);
        anthropic.Text.ShouldContain("claude-sonnet-5-5");
    }

    [Fact]
    public async Task Complete_TokenCountsAreEstimatedFromLength()
    {
        var request = Request(prompt: new string('a', 40));

        var response = await Client().CompleteAsync(request, Ct);

        response.PromptTokens.ShouldBe(10);
        response.CompletionTokens.ShouldBe((response.Text.Length + 3) / 4);
    }

    [Fact]
    public async Task Complete_MaxTokens_LimitsTheCompletion()
    {
        var response = await Client().CompleteAsync(Request(parametersJson: """{"max_tokens":5}"""), Ct);

        response.CompletionTokens.ShouldBeLessThanOrEqualTo(5);
        response.Text.Length.ShouldBeLessThanOrEqualTo(20);
    }

    [Fact]
    public async Task Complete_HigherTemperature_GivesALongerResponse()
    {
        var cold = await Client().CompleteAsync(Request(parametersJson: """{"temperature":0}"""), Ct);
        var hot = await Client().CompleteAsync(Request(parametersJson: """{"temperature":2}"""), Ct);

        hot.Text.Length.ShouldBeGreaterThan(cold.Text.Length);
    }

    [Fact]
    public async Task Complete_MalformedParameters_AreIgnored()
    {
        var response = await Client().CompleteAsync(Request(parametersJson: "not json"), Ct);

        response.Text.ShouldNotBeNullOrWhiteSpace();
    }

    // --- Latency (simulated with the injected clock) ---

    [Fact]
    public async Task Complete_WaitsForTheSimulatedLatency()
    {
        var task = Client(latencyMs: 500).CompleteAsync(Request(), Ct);

        _clock.Advance(TimeSpan.FromMilliseconds(499));
        task.IsCompleted.ShouldBeFalse();

        _clock.Advance(TimeSpan.FromMilliseconds(1));
        (await task).Latency.ShouldBe(TimeSpan.FromMilliseconds(500));
    }

    [Fact]
    public async Task Complete_CancelledDuringLatency_Throws()
    {
        using var cts = new CancellationTokenSource();
        var task = Client(latencyMs: 500).CompleteAsync(Request(), cts.Token);

        await cts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => task);
    }

    // --- Random failures from configuration ---

    [Fact]
    public async Task Complete_RollBelowTransientRate_ThrowsTransient()
    {
        var ex = await Should.ThrowAsync<LlmCallException>(
            () => Client(random: 0.05, transientRate: 0.1).CompleteAsync(Request(), Ct));

        ex.Kind.ShouldBe(FailureKind.Transient);
        ex.Message.ShouldContain("Simulated");
    }

    [Fact]
    public async Task Complete_RollBelowPermanentRate_ThrowsPermanent()
    {
        var ex = await Should.ThrowAsync<LlmCallException>(
            () => Client(random: 0.01, permanentRate: 0.02, transientRate: 0.5).CompleteAsync(Request(), Ct));

        ex.Kind.ShouldBe(FailureKind.Permanent);
    }

    [Fact]
    public async Task Complete_RollAboveAllRates_Succeeds()
    {
        var response = await Client(random: 0.5, transientRate: 0.1, permanentRate: 0.1).CompleteAsync(Request(), Ct);

        response.Text.ShouldNotBeNullOrWhiteSpace();
    }

    // --- parameters.simulate (Development-only override) ---

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Complete_OverrideFailTimes_FailsTheFirstAttempts(int attempt)
    {
        const string parameters = """{"simulate":{"failTimes":2,"failureKind":"transient"}}""";

        var ex = await Should.ThrowAsync<LlmCallException>(
            () => Client().CompleteAsync(Request(parametersJson: parameters, attempt: attempt), Ct));

        ex.Kind.ShouldBe(FailureKind.Transient);
        ex.Message.ShouldContain("parameters.simulate");
    }

    [Fact]
    public async Task Complete_OverrideFailTimes_SucceedsAfterThem()
    {
        const string parameters = """{"simulate":{"failTimes":2,"failureKind":"transient"}}""";

        var response = await Client().CompleteAsync(Request(parametersJson: parameters, attempt: 3), Ct);

        response.Text.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Complete_OverridePermanent_ThrowsPermanent()
    {
        const string parameters = """{"simulate":{"failTimes":1,"failureKind":"permanent"}}""";

        var ex = await Should.ThrowAsync<LlmCallException>(
            () => Client().CompleteAsync(Request(parametersJson: parameters), Ct));

        ex.Kind.ShouldBe(FailureKind.Permanent);
    }

    [Fact]
    public async Task Complete_OverrideTimeout_HangsUntilCancelled()
    {
        const string parameters = """{"simulate":{"failTimes":1,"failureKind":"timeout"}}""";
        using var cts = new CancellationTokenSource();

        var task = Client(latencyMs: 10).CompleteAsync(Request(parametersJson: parameters), cts.Token);
        _clock.Advance(TimeSpan.FromHours(1));
        task.IsCompleted.ShouldBeFalse();

        await cts.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task Complete_OverrideWhenNotAllowed_IsIgnored()
    {
        const string parameters = """{"simulate":{"failTimes":5,"failureKind":"permanent"}}""";

        var response = await Client(allowOverrides: false).CompleteAsync(Request(parametersJson: parameters), Ct);

        response.Text.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Complete_OverridePresent_RandomFailureRatesAreSkipped()
    {
        const string parameters = """{"simulate":{"failTimes":0}}""";

        var response = await Client(random: 0, transientRate: 1).CompleteAsync(Request(parametersJson: parameters), Ct);

        response.Text.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Complete_MismatchedProvider_Throws()
    {
        await Should.ThrowAsync<ArgumentException>(
            () => Client(LlmProvider.OpenAI).CompleteAsync(Request(provider: LlmProvider.Anthropic), Ct));
    }
}
