namespace EvalQueue.Core.Prompts;

/// <summary>Stable codes for heuristic prompt-injection signals (stored on the job, shown in the API).</summary>
public static class PromptRiskSignal
{
    /// <summary>"Ignore/disregard previous instructions" and similar attempts to cancel instructions.</summary>
    public const string InstructionOverride = "instruction_override";

    /// <summary>Chat-template or turn markers (&lt;|im_start|&gt;, [INST], "System:") that fake a new message.</summary>
    public const string RoleMarkerSpoofing = "role_marker_spoofing";

    /// <summary>Attempts to make the model disclose its system or hidden prompt.</summary>
    public const string SystemPromptExtraction = "system_prompt_extraction";
}
