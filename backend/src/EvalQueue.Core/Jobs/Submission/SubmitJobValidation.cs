using System.Diagnostics.CodeAnalysis;
using EvalQueue.Core.Prompts;

namespace EvalQueue.Core.Jobs.Submission;

/// <summary>Either a normalised <see cref="JobDefinition"/> or the errors, keyed by request field.</summary>
public sealed record SubmitJobValidation(
    JobDefinition? Definition,
    PromptSanitizationResult? Sanitization,
    IReadOnlyDictionary<string, string[]> Errors)
{
    [MemberNotNullWhen(true, nameof(Definition))]
    public bool IsValid => Definition is not null;
}
