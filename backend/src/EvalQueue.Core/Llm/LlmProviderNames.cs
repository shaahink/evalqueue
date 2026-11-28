using EvalQueue.Core.Jobs;

namespace EvalQueue.Core.Llm;

/// <summary>The provider names used in the public API ("openai", "anthropic").</summary>
public static class LlmProviderNames
{
    public const string OpenAI = "openai";
    public const string Anthropic = "anthropic";

    public static IReadOnlyList<string> All { get; } = [OpenAI, Anthropic];

    /// <summary>Case-insensitive, whitespace-tolerant. Numeric strings are rejected (unlike Enum.TryParse).</summary>
    public static bool TryParse(string? value, out LlmProvider provider)
    {
        switch (value?.Trim().ToUpperInvariant())
        {
            case "OPENAI":
                provider = LlmProvider.OpenAI;
                return true;
            case "ANTHROPIC":
                provider = LlmProvider.Anthropic;
                return true;
            default:
                provider = default;
                return false;
        }
    }

    public static string ToName(LlmProvider provider) => provider switch
    {
        LlmProvider.OpenAI => OpenAI,
        LlmProvider.Anthropic => Anthropic,
        _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Unknown provider."),
    };
}
