using EvalQueue.Core.Jobs;

namespace EvalQueue.Core.Llm;

/// <summary>Allowlist of model ids per provider. Model ids are case-sensitive, as in the real APIs.</summary>
public sealed class ModelCatalog : IModelCatalog
{
    private readonly Dictionary<LlmProvider, string[]> _models;

    public ModelCatalog(IReadOnlyDictionary<LlmProvider, IReadOnlyCollection<string>> models)
    {
        ArgumentNullException.ThrowIfNull(models);
        _models = models.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Where(m => !string.IsNullOrWhiteSpace(m)).Distinct(StringComparer.Ordinal).ToArray());
    }

    public bool IsSupported(LlmProvider provider, string model) =>
        _models.TryGetValue(provider, out var models) && models.Contains(model, StringComparer.Ordinal);

    public IReadOnlyCollection<string> ModelsFor(LlmProvider provider) =>
        _models.TryGetValue(provider, out var models) ? models : [];
}
