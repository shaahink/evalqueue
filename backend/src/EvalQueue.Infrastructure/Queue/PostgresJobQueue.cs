using EvalQueue.Core.Jobs;
using EvalQueue.Core.Queue;
using EvalQueue.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EvalQueue.Infrastructure.Queue;

/// <summary>
/// The jobs table used as a queue.
/// <list type="bullet">
/// <item><b>Claim</b>: <c>FOR UPDATE SKIP LOCKED</c> locks the oldest due row that no other transaction
/// holds, so concurrent workers (threads or processes) never get the same job. The domain's
/// <see cref="Job.Claim"/> is applied and committed in the same short transaction.</item>
/// <item><b>Save</b>: <c>lease_token</c> is an optimistic-concurrency token, so the UPDATE carries
/// <c>WHERE lease_token = @claimToken</c>. If recovery or another worker changed it, nothing is
/// written and the caller learns the lease was lost.</item>
/// <item><b>Recover</b>: expired leases are locked the same way and expired via the domain.</item>
/// </list>
/// Raw SQL only selects and locks ids; the entities are then loaded with LINQ inside the same
/// transaction (EF Core's FromSql cannot materialise complex properties with custom column names).
/// </summary>
internal sealed class PostgresJobQueue(EvalQueueDbContext db) : IJobQueue
{
    private const string Queued = nameof(JobStatus.Queued);
    private const string Processing = nameof(JobStatus.Processing);

    public async Task<Job?> ClaimNextAsync(
        Guid leaseToken, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        var utcNow = now.ToUniversalTime();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var ids = await LockIdsAsync(
            $"""
            SELECT id AS "Value" FROM jobs
            WHERE status = {Queued} AND next_attempt_at <= {utcNow}
            ORDER BY next_attempt_at, id
            LIMIT 1
            FOR UPDATE SKIP LOCKED
            """,
            cancellationToken).ConfigureAwait(false);
        if (ids is not [var id])
        {
            return null;
        }

        var job = await db.Jobs.Include(j => j.Attempts).SingleAsync(j => j.Id == id, cancellationToken).ConfigureAwait(false);
        job.Claim(leaseToken, utcNow, leaseDuration);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return job;
    }

    public async Task<bool> SaveAsync(Job job, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task<IReadOnlyList<Job>> RecoverExpiredLeasesAsync(
        DateTimeOffset now, Func<Job, RetryDecision> decide, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decide);
        var utcNow = now.ToUniversalTime();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var ids = await LockIdsAsync(
            $"""
            SELECT id AS "Value" FROM jobs
            WHERE status = {Processing} AND lease_expires_at <= {utcNow}
            ORDER BY lease_expires_at
            LIMIT {batchSize}
            FOR UPDATE SKIP LOCKED
            """,
            cancellationToken).ConfigureAwait(false);
        if (ids.Count == 0)
        {
            return [];
        }

        var expired = await db.Jobs.Include(j => j.Attempts).Where(j => ids.Contains(j.Id))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var job in expired)
        {
            job.ExpireLease(utcNow, decide(job));
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return expired;
    }

    private Task<List<Guid>> LockIdsAsync(FormattableString sql, CancellationToken cancellationToken) =>
        db.Database.SqlQuery<Guid>(sql).ToListAsync(cancellationToken);
}
