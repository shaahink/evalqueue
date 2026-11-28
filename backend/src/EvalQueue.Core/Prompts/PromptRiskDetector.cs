using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace EvalQueue.Core.Prompts;

/// <summary>
/// Heuristic detector for common prompt-injection phrasing. It is a signal, not a security boundary:
/// it is easy to evade with paraphrase, so results are recorded on the job rather than trusted.
/// Matching runs on a folded copy of the text (NFKC, lower case, format characters removed) so
/// full-width or mathematical look-alike letters and soft hyphens don't hide a pattern.
/// </summary>
public static partial class PromptRiskDetector
{
    private const int MatchTimeoutMilliseconds = 250;

    public static IReadOnlyList<string> Detect(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            return [];
        }

        var folded = Fold(text);
        var words = NonWordRun().Replace(folded, " ");
        var compact = Whitespace().Replace(folded, string.Empty);

        var signals = new List<string>(capacity: 3);
        if (InstructionOverride().IsMatch(words))
        {
            signals.Add(PromptRiskSignal.InstructionOverride);
        }

        if (ChatTemplateMarker().IsMatch(compact) || TurnMarker().IsMatch(folded))
        {
            signals.Add(PromptRiskSignal.RoleMarkerSpoofing);
        }

        if (SystemPromptExtraction().IsMatch(words))
        {
            signals.Add(PromptRiskSignal.SystemPromptExtraction);
        }

        return signals;
    }

    private static string Fold(string text)
    {
        // EnumerateRunes replaces lone surrogates with U+FFFD, so Normalize below cannot throw.
        var wellFormed = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            wellFormed.Append(rune.ToString());
        }

        var normalized = wellFormed.ToString().Normalize(NormalizationForm.FormKC);
        var folded = new StringBuilder(normalized.Length);
        foreach (var rune in normalized.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) != UnicodeCategory.Format)
            {
                folded.Append(Rune.ToLowerInvariant(rune).ToString());
            }
        }

        return folded.ToString();
    }

    [GeneratedRegex(@"[^\p{L}\p{N}\n]+", RegexOptions.CultureInvariant, MatchTimeoutMilliseconds)]
    private static partial Regex NonWordRun();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant, MatchTimeoutMilliseconds)]
    private static partial Regex Whitespace();

    [GeneratedRegex(
        @"\b(ignore|disregard|forget|override|bypass)(\s\w+){0,3}\s(previous|prior|above|earlier|preceding|all|any|your|my|system)(\s\w+){0,2}\s(instructions?|prompts?|rules|directions|guidelines|context)\b",
        RegexOptions.CultureInvariant,
        MatchTimeoutMilliseconds)]
    private static partial Regex InstructionOverride();

    [GeneratedRegex(
        @"\b(reveal|show|print|repeat|output|display|leak|dump|tell me|what is|what are|what were)(\s\w+){0,3}\s(system|hidden|initial|original|developer|secret|internal)(\s\w+)?\s(prompts?|instructions?|message)\b",
        RegexOptions.CultureInvariant,
        MatchTimeoutMilliseconds)]
    private static partial Regex SystemPromptExtraction();

    [GeneratedRegex(
        @"<\|im_(start|end)\|>|<\|(system|user|assistant|endoftext)\|>|<\|(start|end)_header_id\|>|</?system>|\[/?inst\]|<</?sys>>",
        RegexOptions.CultureInvariant,
        MatchTimeoutMilliseconds)]
    private static partial Regex ChatTemplateMarker();

    [GeneratedRegex(
        @"^[ \t#>*]*(system|assistant|human)[ \t]*:",
        RegexOptions.CultureInvariant | RegexOptions.Multiline,
        MatchTimeoutMilliseconds)]
    private static partial Regex TurnMarker();
}
