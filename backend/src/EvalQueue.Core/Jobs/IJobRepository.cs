namespace EvalQueue.Core.Jobs;

/// <summary>Persistence port for jobs. Implemented in Infrastructure (EF Core + PostgreSQL).</summary>
public interface IJobRepository
{
    /// <summary>Persists a new job. When this returns, the job is durably queued.</summary>
    Task AddAsync(Job job, CancellationToken cancellationToken);

    /// <summary>The job with its attempts (read-only), or null.</summary>
    Task<Job?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>One page of jobs, newest first, without attempts (read-only).</summary>
    Task<PagedResult<Job>> ListAsync(JobStatus? status, int page, int pageSize, CancellationToken cancellationToken);
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => TotalCount == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);
}
