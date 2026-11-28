using EvalQueue.Core.Prompts;

namespace EvalQueue.UnitTests.Prompts;

public sealed class PromptSanitizerTests
{
    [Fact]
    public void Sanitize_CleanText_ReturnsTextUnchangedWithNothingRemoved()
    {
        const string prompt = "Summarise the following article in three bullet points.\n\nThe article: ...";

        var result = PromptSanitizer.Sanitize(prompt);

        result.Text.ShouldBe(prompt);
        result.TotalRemoved.ShouldBe(0);
        result.ContainsInvalidUnicode.ShouldBeFalse();
    }

    [Theory]
    [InlineData("  hello world  ", "hello world")]
    [InlineData("\n\thello\n", "hello")]
    [InlineData("hello   big\tworld", "hello   big\tworld")]
    public void Sanitize_Whitespace_TrimsOuterAndKeepsInner(string input, string expected)
    {
        PromptSanitizer.Sanitize(input).Text.ShouldBe(expected);
    }

    [Theory]
    [InlineData("line1\r\nline2", "line1\nline2")]
    [InlineData("line1\rline2", "line1\nline2")]
    [InlineData("line1\u2028line2\u2029line3", "line1\nline2\nline3")]
    [InlineData("a\tb\nc", "a\tb\nc")]
    public void Sanitize_LineEndings_NormalisedToLineFeedAndTabsKept(string input, string expected)
    {
        PromptSanitizer.Sanitize(input).Text.ShouldBe(expected);
    }

    [Theory]
    [InlineData("a\0b")]       // NUL
    [InlineData("a\u0007b")]   // BEL
    [InlineData("a\u001Bb")]   // ESC (terminal escape sequences)
    [InlineData("a\u007Fb")]   // DEL
    [InlineData("a\u0085b")]   // C1: NEL
    [InlineData("a\u009Bb")]   // C1: CSI
    public void Sanitize_ControlCharacters_AreRemoved(string input)
    {
        var result = PromptSanitizer.Sanitize(input);

        result.Text.ShouldBe("ab");
        result.RemovedControlCharacters.ShouldBe(1);
    }

    [Theory]
    [InlineData("a\u200Bb")]   // zero-width space
    [InlineData("a\u2060b")]   // word joiner
    [InlineData("a\uFEFFb")]   // zero-width no-break space / BOM
    [InlineData("a\u180Eb")]   // Mongolian vowel separator
    [InlineData("a\u2062b")]   // invisible times
    public void Sanitize_ZeroWidthCharacters_AreRemoved(string input)
    {
        var result = PromptSanitizer.Sanitize(input);

        result.Text.ShouldBe("ab");
        result.RemovedInvisibleCharacters.ShouldBe(1);
    }

    [Fact]
    public void Sanitize_RunOfJoiners_IsRemoved()
    {
        // Binary data smuggled as alternating ZWNJ/ZWJ never occurs in real text.
        var result = PromptSanitizer.Sanitize("a\u200C\u200D\u200C\u200Db");

        result.Text.ShouldBe("ab");
        result.RemovedInvisibleCharacters.ShouldBe(4);
    }

    [Fact]
    public void Sanitize_StackedVariationSelectors_KeepsOnlyTheFirst()
    {
        // "Emoji smuggling": bytes hidden as a long tail of variation selectors after one emoji.
        var result = PromptSanitizer.Sanitize("hi \u2764\uFE0F\U000E0100\U000E0101\U000E0102 there");

        result.Text.ShouldBe("hi \u2764\uFE0F there");
        result.RemovedInvisibleCharacters.ShouldBe(3);
    }

    [Theory]
    [InlineData("a\u202Eb")]   // right-to-left override
    [InlineData("a\u202Ab")]   // left-to-right embedding
    [InlineData("a\u2066b")]   // left-to-right isolate
    [InlineData("a\u2069b")]   // pop directional isolate
    [InlineData("a\u200Fb")]   // right-to-left mark
    public void Sanitize_BidiControls_AreRemoved(string input)
    {
        var result = PromptSanitizer.Sanitize(input);

        result.Text.ShouldBe("ab");
        result.RemovedBidiCharacters.ShouldBe(1);
    }

    [Fact]
    public void Sanitize_UnicodeTagCharacters_HiddenPayloadIsRemoved()
    {
        // "ASCII smuggling": "ignore" encoded as invisible tag characters U+E0069 ...
        const string hidden = "\U000E0069\U000E0067\U000E006E\U000E006F\U000E0072\U000E0065";

        var result = PromptSanitizer.Sanitize("Translate this." + hidden);

        result.Text.ShouldBe("Translate this.");
        result.RemovedTagCharacters.ShouldBe(6);
    }

    [Fact]
    public void Sanitize_DecomposedCharacters_AreNormalisedToNfc()
    {
        var result = PromptSanitizer.Sanitize("cafe\u0301");

        result.Text.ShouldBe("caf\u00E9");
    }

    // Built from code units: theory data is serialised, which would mangle a lone surrogate.
    [Theory]
    [InlineData(0xD800, false)]   // lone high surrogate mid-text
    [InlineData(0xDC00, false)]   // lone low surrogate mid-text
    [InlineData(0xD83D, true)]    // truncated emoji at end of text
    public void Sanitize_LoneSurrogate_IsFlaggedAsInvalidUnicode(int codeUnit, bool atEnd)
    {
        var input = atEnd ? "ends with " + (char)codeUnit : "bad " + (char)codeUnit + " text";

        PromptSanitizer.Sanitize(input).ContainsInvalidUnicode.ShouldBeTrue();
    }

    [Theory]
    [InlineData("Family: \U0001F468\u200D\U0001F469\u200D\U0001F467 and flag \U0001F1EC\U0001F1E7")]
    [InlineData("\u0645\u06CC\u200C\u062E\u0648\u0627\u0647\u0645")]   // Persian, ZWNJ is part of the word
    [InlineData("\u0645\u0631\u062D\u0628\u0627 \u0628\u0627\u0644\u0639\u0627\u0644\u0645")]   // Arabic
    [InlineData("\u4F60\u597D\uFF0C\u4E16\u754C")]   // Chinese, full-width comma
    [InlineData("\u0928\u092E\u0938\u094D\u200D\u0924\u0947")]   // Devanagari with ZWJ
    public void Sanitize_EmojiAndNonLatinScripts_SurviveUntouched(string input)
    {
        var result = PromptSanitizer.Sanitize(input);

        result.Text.ShouldBe(input);
        result.TotalRemoved.ShouldBe(0);
    }

    [Fact]
    public void Sanitize_MixedPayload_ReportsCountsPerCategory()
    {
        var result = PromptSanitizer.Sanitize("a\0b\u200Bc\u202Ed\U000E0041\U000E0042e");

        result.Text.ShouldBe("abcde");
        result.RemovedControlCharacters.ShouldBe(1);
        result.RemovedInvisibleCharacters.ShouldBe(1);
        result.RemovedBidiCharacters.ShouldBe(1);
        result.RemovedTagCharacters.ShouldBe(2);
        result.TotalRemoved.ShouldBe(5);
    }

    [Fact]
    public void Sanitize_OnlyInvisibleCharacters_ReturnsEmpty()
    {
        PromptSanitizer.Sanitize("\u200B\u2060\uFEFF \U000E0041").Text.ShouldBeEmpty();
    }
}
