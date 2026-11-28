namespace EvalQueue.Core.Jobs.Queries;

public sealed record ListJobsQuery(string? Status, int? Page, int? PageSize);

public abstract record ListJobsResult
{
    private ListJobsResult()
    {
    }

    public sealed record Ok(PagedResult<Job> Page) : ListJobsResult;

    public sealed record Invalid(IReadOnlyDictionary<string, string[]> Errors) : ListJobsResult;
}

public interface IJobQueryService
{
    Task<Job?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<ListJobsResult> ListAsync(ListJobsQuery query, CancellationToken cancellationToken);
}

/// <summary>Read use cases. Validates paging and the status filter; the repository does the rest.</summary>
public sealed class JobQueryService(IJobRepository repository) : IJobQueryService
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    public Task<Job?> GetAsync(Guid id, CancellationToken cancellationToken) => repository.GetAsync(id, cancellationToken);

    public async Task<ListJobsResult> ListAsync(ListJobsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var errors = Validate(query, out var status);
        if (errors.Count > 0)
        {
            return new ListJobsResult.Invalid(errors);
        }

        var page = await repository
            .ListAsync(status, query.Page ?? 1, query.PageSize ?? DefaultPageSize, cancellationToken)
            .ConfigureAwait(false);
        return new ListJobsResult.Ok(page);
    }

    public static Dictionary<string, string[]> Validate(ListJobsQuery query, out JobStatus? status)
    {
        ArgumentNullException.ThrowIfNull(query);
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        status = null;

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            // Names only: Enum.TryParse would also accept "1" or "Queued,Failed".
            var match = Enum.GetNames<JobStatus>()
                .FirstOrDefault(n => string.Equals(n, query.Status.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                errors["status"] = [$"Unknown status '{query.Status}'. Supported: {string.Join(", ", Enum.GetNames<JobStatus>())}."];
            }
            else
            {
                status = Enum.Parse<JobStatus>(match);
            }
        }

        if (query.Page is < 1)
        {
            errors["page"] = ["Page must be 1 or greater."];
        }

        if (query.PageSize is < 1 or > MaxPageSize)
        {
            errors["pageSize"] = [$"Page size must be between 1 and {MaxPageSize}."];
        }

        return errors;
    }
}
