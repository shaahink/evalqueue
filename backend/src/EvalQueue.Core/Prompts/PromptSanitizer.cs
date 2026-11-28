using System.Buffers;
using System.Text;

namespace EvalQueue.Core.Prompts;

/// <summary>
/// Removes characters that are invisible to a human reviewer but readable by a model: the usual
/// carriers of hidden prompt-injection payloads. This does not (and cannot) stop injection written
/// as ordinary text; see <see cref="PromptRiskDetector"/> and the evaluator isolation rules.
/// </summary>
/// <remarks>
/// Order: decode runes (flag lone surrogates) -> normalise line endings -> drop control, bidi, tag and
/// zero-width characters -> collapse joiner runs and stacked variation selectors -> NFC -> trim.
/// ZWJ/ZWNJ are kept when they stand alone: they are required by Persian, Arabic, Indic scripts and
/// emoji sequences. Two or more in a row never occur in real text, so such runs are removed.
/// </remarks>
public static class PromptSanitizer
{
    private const int Tab = 0x09;
    private const int LineFeed = 0x0A;
    private const int CarriageReturn = 0x0D;
    private const int ZeroWidthNonJoiner = 0x200C;
    private const int ZeroWidthJoiner = 0x200D;

    public static PromptSanitizationResult Sanitize(string input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var counts = new Counts();
        var runes = Decode(input, counts);
        var kept = CollapseHiddenSequences(runes, counts);
        var text = Encode(kept).Normalize(NormalizationForm.FormC).Trim();

        return new PromptSanitizationResult(
            text,
            counts.InvalidUnicode,
            counts.Control,
            counts.Invisible,
            counts.Bidi,
            counts.Tag);
    }

    private static List<Rune> Decode(string input, Counts counts)
    {
        var runes = new List<Rune>(input.Length);
        var remaining = input.AsSpan();

        while (!remaining.IsEmpty)
        {
            var status = Rune.DecodeFromUtf16(remaining, out var rune, out var consumed);
            remaining = remaining[consumed..];

            if (status != OperationStatus.Done)
            {
                counts.InvalidUnicode = true;
                continue;
            }

            if (rune.Value == CarriageReturn)
            {
                runes.Add(new Rune(LineFeed));
                if (!remaining.IsEmpty && remaining[0] == LineFeed)
                {
                    remaining = remaining[1..];
                }

                continue;
            }

            if (rune.Value is 0x2028 or 0x2029) // line / paragraph separator
            {
                runes.Add(new Rune(LineFeed));
                continue;
            }

            switch (Classify(rune))
            {
                case Category.Control:
                    counts.Control++;
                    break;
                case Category.Bidi:
                    counts.Bidi++;
                    break;
                case Category.Tag:
                    counts.Tag++;
                    break;
                case Category.Invisible:
                    counts.Invisible++;
                    break;
                default:
                    runes.Add(rune);
                    break;
            }
        }

        return runes;
    }

    private static List<Rune> CollapseHiddenSequences(List<Rune> runes, Counts counts)
    {
        var kept = new List<Rune>(runes.Count);

        for (var i = 0; i < runes.Count;)
        {
            if (IsJoiner(runes[i]))
            {
                var end = RunEnd(runes, i, IsJoiner);
                var length = end - i;
                if (length == 1)
                {
                    kept.Add(runes[i]);
                }
                else
                {
                    counts.Invisible += length;
                }

                i = end;
            }
            else if (IsVariationSelector(runes[i]))
            {
                var end = RunEnd(runes, i, IsVariationSelector);
                kept.Add(runes[i]);
                counts.Invisible += end - i - 1;
                i = end;
            }
            else
            {
                kept.Add(runes[i]);
                i++;
            }
        }

        return kept;
    }

    private static int RunEnd(List<Rune> runes, int start, Func<Rune, bool> predicate)
    {
        var end = start;
        while (end < runes.Count && predicate(runes[end]))
        {
            end++;
        }

        return end;
    }

    private static string Encode(List<Rune> runes)
    {
        var builder = new StringBuilder(runes.Count);
        Span<char> buffer = stackalloc char[2];
        foreach (var rune in runes)
        {
            var written = rune.EncodeToUtf16(buffer);
            builder.Append(buffer[..written]);
        }

        return builder.ToString();
    }

    private static Category Classify(Rune rune) => rune.Value switch
    {
        Tab or LineFeed => Category.Keep,
        >= 0xE0000 and <= 0xE007F => Category.Tag,
        (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069) or 0x200E or 0x200F or 0x061C => Category.Bidi,
        0x200B or 0x2060 or 0xFEFF or 0x180E or (>= 0x2061 and <= 0x2064) or 0x3164 or 0xFFA0 => Category.Invisible,
        _ when Rune.IsControl(rune) => Category.Control,
        _ => Category.Keep,
    };

    private static bool IsJoiner(Rune rune) => rune.Value is ZeroWidthNonJoiner or ZeroWidthJoiner;

    private static bool IsVariationSelector(Rune rune) =>
        rune.Value is (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF);

    private enum Category
    {
        Keep,
        Control,
        Invisible,
        Bidi,
        Tag,
    }

    private sealed class Counts
    {
        public bool InvalidUnicode { get; set; }
        public int Control { get; set; }
        public int Invisible { get; set; }
        public int Bidi { get; set; }
        public int Tag { get; set; }
    }
}
