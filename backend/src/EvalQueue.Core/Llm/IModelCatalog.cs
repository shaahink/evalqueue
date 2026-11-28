using EvalQueue.Core.Jobs;

namespace EvalQueue.Core.Llm;

/// <summary>Which models may be requested for each provider (allowlist from configuration).</summary>
public interface IModelCatalog
{
    bool IsSupported(LlmProvider provider, string model);

    IReadOnlyCollection<string> ModelsFor(LlmProvider provider);
}
