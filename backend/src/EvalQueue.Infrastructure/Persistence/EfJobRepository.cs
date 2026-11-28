using EvalQueue.Core.Jobs;
using Microsoft.EntityFrameworkCore;

namespace EvalQueue.Infrastructure.Persistence;

internal sealed class EfJobRepository(EvalQueueDbContext db) : IJobRepository
{
    public async Task AddAsync(Job job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);

        db.Jobs.Add(job);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<Job?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        db.Jobs.AsNoTracking().Include(j => j.Attempts).SingleOrDefaultAsync(j => j.Id == id, cancellationToken);

    public async Task<PagedResult<Job>> ListAsync(JobStatus? status, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = db.Jobs.AsNoTracking();
        if (status is { } filter)
        {
            query = query.Where(j => j.Status == filter);
        }

        var total = await query.CountAsync(cancellationToken).ConfigureAwait(false);
        var items = await query
            .OrderByDescending(j => j.CreatedAt)
            .ThenByDescending(j => j.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new PagedResult<Job>(items, page, pageSize, total);
    }
}
