namespace EvalQueue.Core.Jobs.Submission;

/// <summary>Outcome of a submission. Validation problems are results, not exceptions.</summary>
public abstract record SubmitJobResult
{
    private SubmitJobResult()
    {
    }

    /// <summary>The job is persisted and queued.</summary>
    public sealed record Accepted(Guid JobId, JobStatus Status) : SubmitJobResult;

    /// <summary>The submission was rejected; errors are keyed by request field.</summary>
    public sealed record Invalid(IReadOnlyDictionary<string, string[]> Errors) : SubmitJobResult;
}
