namespace EvalQueue.Core.Prompts;

/// <summary>The sanitised prompt plus what was stripped from it (for logging and auditing).</summary>
public sealed record PromptSanitizationResult(
    string Text,
    bool ContainsInvalidUnicode,
    int RemovedControlCharacters,
    int RemovedInvisibleCharacters,
    int RemovedBidiCharacters,
    int RemovedTagCharacters)
{
    public int TotalRemoved =>
        RemovedControlCharacters + RemovedInvisibleCharacters + RemovedBidiCharacters + RemovedTagCharacters;
}
