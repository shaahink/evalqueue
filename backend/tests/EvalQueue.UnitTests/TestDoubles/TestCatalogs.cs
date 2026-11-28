using EvalQueue.Core.Evaluation;
using EvalQueue.Core.Jobs;
using EvalQueue.Core.Llm;

namespace EvalQueue.UnitTests.TestDoubles;

/// <summary>The production evaluators and a small model allowlist, shared by tests.</summary>
public static class TestCatalogs
{
    public static EvaluatorRegistry Evaluators() =>
        new([new ConcisenessEvaluator(new ConcisenessOptions()), new RelevanceEvaluator()]);

    public static ModelCatalog Models() =>
        new(new Dictionary<LlmProvider, IReadOnlyCollection<string>>
        {
            [LlmProvider.OpenAI] = ["gpt-5", "gpt-5-mini"],
            [LlmProvider.Anthropic] = ["claude-sonnet-5-5", "claude-haiku-5-5"],
        });
}
