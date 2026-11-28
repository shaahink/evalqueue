using System.Text.RegularExpressions;

namespace EvalQueue.Core.Evaluation;

/// <summary>Splits text into lower-case words (letters, combining marks and digits), for any script.</summary>
public static partial class TextTokenizer
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "a", "an", "and", "are", "as", "at", "be", "but", "by", "can", "do", "does", "for", "from", "how",
        "i", "if", "in", "into", "is", "it", "its", "me", "my", "no", "not", "of", "on", "or", "our", "please",
        "s", "so", "than", "that", "the", "their", "them", "then", "there", "these", "they", "this", "those",
        "to", "up", "us", "was", "we", "were", "what", "when", "where", "which", "who", "why", "will", "with",
        "would", "you", "your",
    };

    public static IReadOnlyList<string> Words(string text) =>
        [.. Word().Matches(text).Select(m => m.Value.ToLowerInvariant())];

    /// <summary>Distinct non-stop-words in order of first appearance.</summary>
    public static IReadOnlyList<string> ContentTerms(string text) =>
        [.. Words(text).Where(w => !StopWords.Contains(w)).Distinct(StringComparer.Ordinal)];

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Word();
}
