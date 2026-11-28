namespace EvalQueue.Core.Jobs.Submission;

/// <summary>Configuration section "Submission".</summary>
public sealed class SubmissionOptions
{
    public const string SectionName = "Submission";

    /// <summary>Maximum prompt length in Unicode code points, measured after sanitisation.</summary>
    public int MaxPromptLength { get; set; } = 32_000;

    /// <summary>Maximum size of the parameters object as UTF-8 JSON.</summary>
    public int MaxParametersBytes { get; set; } = 16_384;

    /// <summary>When true, prompts with prompt-injection signals are rejected instead of only flagged.</summary>
    public bool RejectSuspectedInjection { get; set; }
}
