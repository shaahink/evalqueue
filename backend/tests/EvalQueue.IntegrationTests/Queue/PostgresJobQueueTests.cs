using System.Collections.Concurrent;
using EvalQueue.Core.Jobs;
using EvalQueue.Core.Queue;
using EvalQueue.IntegrationTests.Infrastructure;

namespace EvalQueue.IntegrationTests.Queue;

/// <summary>
/// The PostgreSQL queue against a real database: claiming with SKIP LOCKED, the lease guard on save,
/// and crash recovery. Each test gets its own database; time is passed explicitly, so no sleeping.
/// </summary>
public sealed class PostgresJobQueueTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(60);
    private static readonly LlmResponse Response = new("simulated answer", 4, 3, TimeSpan.FromMilliseconds(321));
    private static readonly EvaluationOutcome Evaluation = new("relevance", 0.75, """{"matchedTerms":3}""");

    private readonly EvalQueueApiFactory _factory = new(postgres.NewDatabaseConnectionString());

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    private Task<Job?> ClaimAsync(DateTimeOffset now, Guid? token = null, TimeSpan? lease = null) =>
        _factory.InScopeAsync(sp => EvalQueueApiFactory.Queue(sp).ClaimNextAsync(token ?? Guid.NewGuid(), now, lease ?? Lease, CancellationToken.None));

    private Task<IReadOnlyList<Job>> RecoverAsync(DateTimeOffset now, RetryDecision decision) =>
        _factory.InScopeAsync(sp => EvalQueueApiFactory.Queue(sp).RecoverExpiredLeasesAsync(now, _ => decision, 50, CancellationToken.None));

    // ---------------- Claim ----------------

    [Fact]
    public async Task Claim_EmptyQueue_ReturnsNull()
    {
        (await ClaimAsync(T0)).ShouldBeNull();
    }

    [Fact]
    public async Task Claim_DueJob_CommitsProcessingStateAndAnAttemptRow()
    {
        var submitted = await _factory.AddJobAsync(T0);
        var token = Guid.NewGuid();

        var claimed = (await ClaimAsync(T0.AddSeconds(1), token)).ShouldNotBeNull();

        claimed.Id.ShouldBe(submitted.Id);
        var stored = (await _factory.FindJobAsync(submitted.Id)).ShouldNotBeNull();
        stored.Status.ShouldBe(JobStatus.Processing);
        stored.AttemptCount.ShouldBe(1);
        stored.LeaseToken.ShouldBe(token);
        stored.LeaseExpiresAt.ShouldBe(T0.AddSeconds(61));
        var attempt = stored.Attempts.ShouldHaveSingleItem();
        attempt.Outcome.ShouldBe(AttemptOutcome.InProgress);
        attempt.LeaseToken.ShouldBe(token);
    }

    [Fact]
    public async Task Claim_JobNotYetDue_ReturnsNull()
    {
        await _factory.AddJobAsync(T0);

        (await ClaimAsync(T0.AddMilliseconds(-1))).ShouldBeNull();
    }

    [Fact]
    public async Task Claim_TakesTheOldestDueJobFirst()
    {
        var newer = await _factory.AddJobAsync(T0.AddSeconds(5));
        var older = await _factory.AddJobAsync(T0);

        (await ClaimAsync(T0.AddMinutes(1)))!.Id.ShouldBe(older.Id);
        (await ClaimAsync(T0.AddMinutes(1)))!.Id.ShouldBe(newer.Id);
        (await ClaimAsync(T0.AddMinutes(1))).ShouldBeNull(); // both now Processing
    }

    [Fact]
    public async Task Claim_ConcurrentWorkers_EveryJobIsClaimedExactlyOnce()
    {
        const int jobCount = 40;
        for (var i = 0; i < jobCount; i++)
        {
            await _factory.AddJobAsync(T0.AddMilliseconds(i));
        }

        var claims = new ConcurrentBag<Guid>();
        var workers = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            while (await ClaimAsync(T0.AddMinutes(1)) is { } job)
            {
                claims.Add(job.Id);
            }
        }));
        await Task.WhenAll(workers);

        claims.Count.ShouldBe(jobCount);
        claims.Distinct().Count().ShouldBe(jobCount);
        var stored = await _factory.QueryAsync(db => Task.FromResult(db.Jobs.Select(j => new { j.Status, j.AttemptCount }).ToList()));
        stored.ShouldAllBe(j => j.Status == JobStatus.Processing && j.AttemptCount == 1);
    }

    // ---------------- Save (lease guard) ----------------

    [Fact]
    public async Task Save_WhileHoldingTheLease_PersistsTheTransition()
    {
        var submitted = await _factory.AddJobAsync(T0);
        var token = Guid.NewGuid();

        var saved = await _factory.InScopeAsync(async sp =>
        {
            var queue = EvalQueueApiFactory.Queue(sp);
            var job = (await queue.ClaimNextAsync(token, T0, Lease, CancellationToken.None))!;
            job.Succeed(token, Response, Evaluation, T0.AddSeconds(2));
            return await queue.SaveAsync(job, CancellationToken.None);
        });

        saved.ShouldBeTrue();
        var stored = (await _factory.FindJobAsync(submitted.Id)).ShouldNotBeNull();
        stored.Status.ShouldBe(JobStatus.Succeeded);
        stored.Response.ShouldBe(Response);
        stored.Evaluation.ShouldNotBeNull().Metric.ShouldBe(Evaluation.Metric);
        stored.Evaluation.Score.ShouldBe(Evaluation.Score);
        // jsonb normalises whitespace, so compare the JSON by meaning.
        System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse(stored.Evaluation.DetailsJson),
            System.Text.Json.Nodes.JsonNode.Parse(Evaluation.DetailsJson)).ShouldBeTrue();
        stored.CompletedAt.ShouldBe(T0.AddSeconds(2));
        stored.LeaseToken.ShouldBeNull();
        stored.Attempts.Single().Outcome.ShouldBe(AttemptOutcome.Succeeded);
    }

    [Fact]
    public async Task Save_AfterTheLeaseWasRecoveredAndReclaimed_IsRejectedAndWritesNothing()
    {
        var submitted = await _factory.AddJobAsync(T0);
        var staleToken = Guid.NewGuid();
        var newToken = Guid.NewGuid();

        var staleWrite = await _factory.InScopeAsync(async sp =>
        {
            var queue = EvalQueueApiFactory.Queue(sp);
            var job = (await queue.ClaimNextAsync(staleToken, T0, Lease, CancellationToken.None))!;

            // While this worker is "stalled", its lease expires, recovery re-queues the job and another worker claims it.
            await RecoverAsync(T0 + Lease, new RetryDecision.Retry(T0 + Lease));
            (await ClaimAsync(T0 + Lease, newToken)).ShouldNotBeNull();

            // The stalled worker wakes up and reports success.
            job.Succeed(staleToken, Response, Evaluation, T0 + Lease + TimeSpan.FromSeconds(1));
            return await queue.SaveAsync(job, CancellationToken.None);
        });

        staleWrite.ShouldBeFalse();
        var stored = (await _factory.FindJobAsync(submitted.Id)).ShouldNotBeNull();
        stored.Status.ShouldBe(JobStatus.Processing);
        stored.LeaseToken.ShouldBe(newToken);
        stored.Response.ShouldBeNull();
        stored.Attempts.Select(a => a.Outcome).ShouldBe([AttemptOutcome.LeaseExpired, AttemptOutcome.InProgress], ignoreOrder: true);
    }

    [Fact]
    public async Task Save_RetryScheduled_JobIsClaimableOnlyFromItsRetryTime()
    {
        var submitted = await _factory.AddJobAsync(T0);
        var token = Guid.NewGuid();
        var retryAt = T0.AddSeconds(10);

        await _factory.InScopeAsync(async sp =>
        {
            var queue = EvalQueueApiFactory.Queue(sp);
            var job = (await queue.ClaimNextAsync(token, T0, Lease, CancellationToken.None))!;
            job.Fail(token, FailureKind.Transient, "Simulated rate limit (HTTP 429).", new RetryDecision.Retry(retryAt), T0.AddSeconds(1));
            return await queue.SaveAsync(job, CancellationToken.None);
        });

        var stored = (await _factory.FindJobAsync(submitted.Id))!;
        stored.Status.ShouldBe(JobStatus.Queued);
        stored.NextAttemptAt.ShouldBe(retryAt);
        stored.Attempts.Single().RetryAt.ShouldBe(retryAt);
        (await ClaimAsync(retryAt.AddMilliseconds(-1))).ShouldBeNull();
        (await ClaimAsync(retryAt))!.AttemptCount.ShouldBe(2);
    }

    [Fact]
    public async Task Save_Released_JobIsClaimableAgainWithTheSameAttemptNumber()
    {
        var submitted = await _factory.AddJobAsync(T0);
        var token = Guid.NewGuid();

        await _factory.InScopeAsync(async sp =>
        {
            var queue = EvalQueueApiFactory.Queue(sp);
            var job = (await queue.ClaimNextAsync(token, T0, Lease, CancellationToken.None))!;
            job.Release(token, T0.AddSeconds(1));
            return await queue.SaveAsync(job, CancellationToken.None);
        });
        (await ClaimAsync(T0.AddSeconds(1))).ShouldNotBeNull();

        var stored = (await _factory.FindJobAsync(submitted.Id))!;
        stored.AttemptCount.ShouldBe(1);
        stored.Attempts.Select(a => (a.AttemptNumber, a.Outcome)).ShouldBe(
            [(1, AttemptOutcome.Released), (1, AttemptOutcome.InProgress)], ignoreOrder: true);
    }

    // ---------------- Crash recovery ----------------

    [Fact]
    public async Task Recover_ExpiredLease_RequeuesTheJobAndRecordsTheLostAttempt()
    {
        var submitted = await _factory.AddJobAsync(T0);
        await ClaimAsync(T0); // the worker that will "crash"
        var retryAt = T0 + Lease + TimeSpan.FromSeconds(2);

        var recovered = await RecoverAsync(T0 + Lease, new RetryDecision.Retry(retryAt));

        recovered.ShouldHaveSingleItem().Id.ShouldBe(submitted.Id);
        var stored = (await _factory.FindJobAsync(submitted.Id))!;
        stored.Status.ShouldBe(JobStatus.Queued);
        stored.NextAttemptAt.ShouldBe(retryAt);
        stored.LeaseToken.ShouldBeNull();
        var attempt = stored.Attempts.Single();
        attempt.Outcome.ShouldBe(AttemptOutcome.LeaseExpired);
        attempt.FailureKind.ShouldBe(FailureKind.Transient);
    }

    [Fact]
    public async Task Recover_LeaseStillValid_LeavesTheJobAlone()
    {
        var submitted = await _factory.AddJobAsync(T0);
        await ClaimAsync(T0);

        (await RecoverAsync(T0 + Lease - TimeSpan.FromMilliseconds(1), new RetryDecision.DeadLetter())).ShouldBeEmpty();

        (await _factory.FindJobAsync(submitted.Id))!.Status.ShouldBe(JobStatus.Processing);
    }

    [Fact]
    public async Task Recover_ExpiredLeaseOnTheLastAttempt_DeadLetters()
    {
        var submitted = await _factory.AddJobAsync(T0, maxAttempts: 1);
        await ClaimAsync(T0);

        await RecoverAsync(T0 + Lease, new RetryDecision.DeadLetter());

        var stored = (await _factory.FindJobAsync(submitted.Id))!;
        stored.Status.ShouldBe(JobStatus.Failed);
        stored.CompletedAt.ShouldBe(T0 + Lease);
        stored.LastError.ShouldNotBeNull().ShouldContain("Lease expired");
    }

    [Fact]
    public async Task Recover_IgnoresQueuedAndFinishedJobs()
    {
        await _factory.AddJobAsync(T0);

        (await RecoverAsync(T0.AddDays(1), new RetryDecision.DeadLetter())).ShouldBeEmpty();
    }
}
