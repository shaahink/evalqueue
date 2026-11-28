using System.Text.Json.Nodes;
using EvalQueue.Core.Jobs;
using EvalQueue.Core.Jobs.Submission;
using EvalQueue.UnitTests.TestDoubles;

namespace EvalQueue.UnitTests.Jobs.Submission;

public sealed class SubmitJobValidatorTests
{
    private readonly SubmitJobValidator _validator = new(
        TestCatalogs.Models(),
        TestCatalogs.Evaluators(),

        new SubmissionOptions { MaxPromptLength = 32_000, MaxParametersBytes = 16_384 });

    private static SubmitJobCommand Valid(
        string? prompt = "Summarise the article in two sentences.",
        string? provider = "openai",
        string? model = "gpt-5",
        string? parametersJson = """{"temperature":0.7,"max_tokens":256}""",
        string? metric = "conciseness") =>
        new(prompt, provider, model, parametersJson is null ? null : Parameters(parametersJson), metric);

    private static JsonObject Parameters(string json) => JsonNode.Parse(json)!.AsObject();

    // --- Valid request ---

    [Fact]
    public void Validate_ValidCommand_ReturnsDefinitionWithoutErrors()
    {
        var result = _validator.Validate(Valid());

        result.IsValid.ShouldBeTrue();
        result.Errors.ShouldBeEmpty();
        result.Definition.ShouldNotBeNull();
        result.Definition.Prompt.ShouldBe("Summarise the article in two sentences.");
        result.Definition.Provider.ShouldBe(LlmProvider.OpenAI);
        result.Definition.Model.ShouldBe("gpt-5");
        result.Definition.EvaluatorMetric.ShouldBe("conciseness");
        result.Definition.PromptRiskSignals.ShouldBeEmpty();
        JsonNode.DeepEquals(
                JsonNode.Parse(result.Definition.ParametersJson),
                Parameters("""{"temperature":0.7,"max_tokens":256}"""))
            .ShouldBeTrue();
    }

    // --- Prompt ---

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n\t ")]
    public void Validate_MissingPrompt_ReportsPromptError(string? prompt)
    {
        _validator.Validate(Valid(prompt: prompt)).Errors.Keys.ShouldBe(["prompt"]);
    }

    [Fact]
    public void Validate_PromptEmptyAfterSanitisation_ReportsPromptError()
    {
        var result = _validator.Validate(Valid(prompt: "\u200B\u2060\uFEFF\U000E0041"));

        result.Errors.Keys.ShouldBe(["prompt"]);
    }

    [Fact]
    public void Validate_PromptWithInvalidUnicode_ReportsPromptError()
    {
        var result = _validator.Validate(Valid(prompt: "bad " + (char)0xD800 + " text"));

        result.Errors.Keys.ShouldBe(["prompt"]);
    }

    [Fact]
    public void Validate_ValidCommand_DefinitionCarriesTheSanitisedPrompt()
    {
        var result = _validator.Validate(Valid(prompt: "  Hello\u200B world\U000E0041\r\n "));

        result.Definition!.Prompt.ShouldBe("Hello world");
        result.Sanitization!.TotalRemoved.ShouldBe(2);
    }

    [Fact]
    public void Validate_PromptAtMaxLength_IsAccepted()
    {
        _validator.Validate(Valid(prompt: new string('a', 32_000))).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void Validate_PromptOneOverMaxLength_ReportsPromptError()
    {
        _validator.Validate(Valid(prompt: new string('a', 32_001))).Errors.Keys.ShouldBe(["prompt"]);
    }

    [Fact]
    public void Validate_PromptOverMaxOnlyBecauseOfInvisibleCharacters_IsAccepted()
    {
        var prompt = new string('a', 32_000) + new string('\u200B', 50);

        _validator.Validate(Valid(prompt: prompt)).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void Validate_PromptLength_IsCountedInCodePoints()
    {
        // 32,000 emoji = 64,000 UTF-16 code units but 32,000 characters.
        var prompt = string.Concat(Enumerable.Repeat("\U0001F600", 32_000));

        _validator.Validate(Valid(prompt: prompt)).IsValid.ShouldBeTrue();
    }

    // --- Provider ---

    [Theory]
    [InlineData("openai", LlmProvider.OpenAI)]
    [InlineData("OpenAI", LlmProvider.OpenAI)]
    [InlineData("ANTHROPIC", LlmProvider.Anthropic)]
    [InlineData(" anthropic ", LlmProvider.Anthropic)]
    public void Validate_ProviderInAnyCase_IsAccepted(string provider, LlmProvider expected)
    {
        var model = expected == LlmProvider.OpenAI ? "gpt-5" : "claude-sonnet-5-5";

        _validator.Validate(Valid(provider: provider, model: model)).Definition!.Provider.ShouldBe(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("google")]
    [InlineData("0")] // numeric enum values must not sneak through
    [InlineData("1")]
    public void Validate_MissingOrUnknownProvider_ReportsProviderError(string? provider)
    {
        _validator.Validate(Valid(provider: provider)).Errors.Keys.ShouldBe(["provider"]);
    }

    // --- Model ---

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Validate_MissingModel_ReportsModelError(string? model)
    {
        _validator.Validate(Valid(model: model)).Errors.Keys.ShouldBe(["model"]);
    }

    [Theory]
    [InlineData("gpt-4")]
    [InlineData("GPT-5")] // model ids are case-sensitive
    public void Validate_ModelNotOnAllowlist_ReportsModelError(string model)
    {
        _validator.Validate(Valid(model: model)).Errors.Keys.ShouldBe(["model"]);
    }

    [Fact]
    public void Validate_ModelOfAnotherProvider_ReportsModelError()
    {
        _validator.Validate(Valid(provider: "openai", model: "claude-sonnet-5-5")).Errors.Keys.ShouldBe(["model"]);
    }

    // --- Parameters ---

    [Fact]
    public void Validate_NullParameters_BecomeEmptyObject()
    {
        _validator.Validate(Valid(parametersJson: null)).Definition!.ParametersJson.ShouldBe("{}");
    }

    [Theory]
    [InlineData("""{"temperature":0}""")]
    [InlineData("""{"temperature":2}""")]
    [InlineData("""{"temperature":1.25}""")]
    [InlineData("""{"top_p":0}""")]
    [InlineData("""{"top_p":1}""")]
    [InlineData("""{"max_tokens":1}""")]
    [InlineData("""{"max_tokens":2147483647}""")]
    public void Validate_KnownParametersWithinRange_AreAccepted(string json)
    {
        _validator.Validate(Valid(parametersJson: json)).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("""{"temperature":-0.1}""", "parameters.temperature")]
    [InlineData("""{"temperature":2.1}""", "parameters.temperature")]
    [InlineData("""{"temperature":"hot"}""", "parameters.temperature")]
    [InlineData("""{"temperature":null}""", "parameters.temperature")]
    [InlineData("""{"temperature":true}""", "parameters.temperature")]
    [InlineData("""{"top_p":-0.01}""", "parameters.top_p")]
    [InlineData("""{"top_p":1.01}""", "parameters.top_p")]
    [InlineData("""{"top_p":"0.5"}""", "parameters.top_p")]
    [InlineData("""{"max_tokens":0}""", "parameters.max_tokens")]
    [InlineData("""{"max_tokens":-5}""", "parameters.max_tokens")]
    [InlineData("""{"max_tokens":1.5}""", "parameters.max_tokens")]
    [InlineData("""{"max_tokens":"x"}""", "parameters.max_tokens")]
    [InlineData("""{"max_tokens":2147483648}""", "parameters.max_tokens")]
    [InlineData("""{"max_tokens":[100]}""", "parameters.max_tokens")]
    public void Validate_KnownParameterInvalid_ReportsErrorForThatKey(string json, string expectedKey)
    {
        _validator.Validate(Valid(parametersJson: json)).Errors.Keys.ShouldBe([expectedKey]);
    }

    [Fact]
    public void Validate_UnknownParameters_PassThroughUnchanged()
    {
        const string json = """{"stop":["\n\n"],"seed":42,"response_format":{"type":"json_object"}}""";

        var result = _validator.Validate(Valid(parametersJson: json));

        result.IsValid.ShouldBeTrue();
        JsonNode.DeepEquals(JsonNode.Parse(result.Definition!.ParametersJson), Parameters(json)).ShouldBeTrue();
    }

    [Theory]
    [InlineData("""{"simulate":{"failTimes":2,"failureKind":"transient"}}""")]
    [InlineData("""{"simulate":{"failTimes":0}}""")]
    [InlineData("""{"simulate":{}}""")]
    [InlineData("""{"simulate":{"failTimes":10,"failureKind":"TIMEOUT"}}""")]
    [InlineData("""{"simulate":{"failureKind":"permanent"}}""")]
    public void Validate_WellFormedSimulateDirective_IsAccepted(string json)
    {
        _validator.Validate(Valid(parametersJson: json)).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("""{"simulate":true}""")]
    [InlineData("""{"simulate":"fail"}""")]
    [InlineData("""{"simulate":{"failTimes":-1}}""")]
    [InlineData("""{"simulate":{"failTimes":11}}""")]
    [InlineData("""{"simulate":{"failTimes":1.5}}""")]
    [InlineData("""{"simulate":{"failTimes":"2"}}""")]
    [InlineData("""{"simulate":{"failureKind":"crash"}}""")]
    [InlineData("""{"simulate":{"failureKind":1}}""")]
    [InlineData("""{"simulate":{"failtimes":2}}""")] // typo: unknown keys are rejected
    public void Validate_MalformedSimulateDirective_ReportsSimulateError(string json)
    {
        _validator.Validate(Valid(parametersJson: json)).Errors.Keys.ShouldBe(["parameters.simulate"]);
    }

    [Fact]
    public void Validate_ParametersOverSizeLimit_ReportsParametersError()
    {
        var json = $$"""{"notes":"{{new string('x', 16_384)}}"}""";

        _validator.Validate(Valid(parametersJson: json)).Errors.Keys.ShouldBe(["parameters"]);
    }

    // --- Evaluator metric ---

    [Theory]
    [InlineData("conciseness", "conciseness")]
    [InlineData("Relevance", "relevance")]
    [InlineData(" CONCISENESS ", "conciseness")]
    public void Validate_KnownMetricInAnyCase_IsNormalisedToLowerCase(string metric, string expected)
    {
        _validator.Validate(Valid(metric: metric)).Definition!.EvaluatorMetric.ShouldBe(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bleu")]
    public void Validate_MissingOrUnknownMetric_ReportsMetricError(string? metric)
    {
        _validator.Validate(Valid(metric: metric)).Errors.Keys.ShouldBe(["evaluatorMetric"]);
    }

    // --- All errors at once ---

    [Fact]
    public void Validate_SeveralInvalidFields_ReportsEveryErrorTogether()
    {
        var command = new SubmitJobCommand("", "nope", "", Parameters("""{"temperature":5}"""), "nope");

        var result = _validator.Validate(command);

        result.IsValid.ShouldBeFalse();
        result.Definition.ShouldBeNull();
        result.Errors.Keys.ShouldBe(
            ["prompt", "provider", "model", "parameters.temperature", "evaluatorMetric"],
            ignoreOrder: true);
        result.Errors.Values.ShouldAllBe(messages => messages.Length > 0);
    }

    [Fact]
    public void Validate_NullCommand_Throws()
    {
        Should.Throw<ArgumentNullException>(() => _validator.Validate(null!));
    }
}
