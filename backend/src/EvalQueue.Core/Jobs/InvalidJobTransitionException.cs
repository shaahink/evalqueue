namespace EvalQueue.Core.Jobs;

/// <summary>A state change that the job lifecycle does not allow (wrong status, stale lease, not due).</summary>
public sealed class InvalidJobTransitionException : InvalidOperationException
{
    public InvalidJobTransitionException()
    {
    }

    public InvalidJobTransitionException(string message)
        : base(message)
    {
    }

    public InvalidJobTransitionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
