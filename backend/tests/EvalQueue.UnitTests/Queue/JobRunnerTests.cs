using EvalQueue.Core.Jobs;
using EvalQueue.Core.Llm;
using EvalQueue.Core.Queue;
using EvalQueue.UnitTests.TestDoubles;
using Microsoft.Extensions.Time.Testing;

namespace EvalQueue.UnitTests.Queue;

/// <summary>The worker's unit of work: claim -> process -> transition -> save (lease-guarded) -> publish.</summary>
public sealed class JobRunnerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(60);

    private readonly FakeTimeProvider _clock = new(Now);
    private readonly InMemoryJobQueue _queue = new();
    private readonly RecordingPublisher _publisher = new();

    // Jitter fixed at 0.5 with base 2s: first retry after 1s, second after 2s.
    private JobRunner Runner(FakeLlm llm) =>
        new(
            _queue,
            new JobProcessor(llm, TestCatalogs.Evaluators(), _clock, new WorkerOptions { AttemptTimeout = TimeSpan.FromSeconds(30) }),
            new RetryPolicy(new RetryOptions { BaseDelay = TimeSpan.FromSeconds(2), MaxDelay = TimeSpan.FromSeconds(60) }, new FixedRandom(0.5)),
            _publisher,
            _clock,
            new WorkerOptions { LeaseDuration = Lease, AttemptTimeout = TimeSpan.FromSeconds(30), LeaseRecoveryBatchSize = 10 });

    private Job Enqueue(int maxAttempts = 3)
    {
        var job = Job.Submit(
            new JobDefinition("Exponential backoff for retries.", LlmProvider.OpenAI, "gpt-5", "{}", "relevance", []),
            maxAttempts,
            _clock.GetUtcNow());
        _queue.Jobs.Add(job);
        return job;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeLlm FailingWith(FailureKind kind) =>
        FakeLlm.Throwing(new LlmCallException(kind, $"Simulated {kind} failure."));

    // ---------------- Idle ----------------

    [Fact]
    public async Task RunNext_EmptyQueue_IsIdleAndPublishesNothing()
    {
        (await Runner(FakeLlm.Returning()).RunNextAsync(Ct)).ShouldBe(RunOutcome.Idle);

        _publisher.Updates.ShouldBeEmpty();
    }

    [Fact]
    public async Task RunNext_OnlyJobsNotYetDue_IsIdle()
    {
        var job = Enqueue();
        await Runner(FailingWith(FailureKind.Transient)).RunNextAsync(Ct); // now due again in 1s

        (await Runner(FakeLlm.Returning()).RunNextAsync(Ct)).ShouldBe(RunOutcome.Idle);
        job.Status.ShouldBe(JobStatus.Queued);
    }

    // ---------------- Success ----------------

    [Fact]
    public async Task RunNext_Success_CompletesSavesAndPublishesProcessingThenSucceeded()
    {
        var job = Enqueue();

        var outcome = await Runner(FakeLlm.Returning()).RunNextAsync(Ct);

        outcome.ShouldBe(RunOutcome.Succeeded);
        job.Status.ShouldBe(JobStatus.Succeeded);
        job.Evaluation!.Metric.ShouldBe("relevance");
        _queue.Saved.ShouldBe([job]);
        _publisher.Updates.Select(u => u.Status).ShouldBe([JobStatus.Processing, JobStatus.Succeeded]);
        _publisher.Updates[^1].Score.ShouldBe(job.Evaluation.Score);
    }

    [Fact]
    public async Task RunNext_TransitionUsesTheTimeTheAttemptFinished()
    {
        var job = Enqueue();
        var slowLlm = new FakeLlm((_, _) =>
        {
            _clock.Advance(TimeSpan.FromSeconds(5));
            return Task.FromResult(FakeLlm.DefaultResponse);
        });

        await Runner(slowLlm).RunNextAsync(Ct);

        job.Attempts.Single().StartedAt.ShouldBe(Now);
        job.CompletedAt.ShouldBe(Now.AddSeconds(5));
    }

    // ---------------- Failure handling ----------------

    [Fact]
    public async Task RunNext_TransientFailureWithAttemptsLeft_SchedulesRetryWithBackoff()
    {
        var job = Enqueue();

        var outcome = await Runner(FailingWith(FailureKind.Transient)).RunNextAsync(Ct);

        outcome.ShouldBe(RunOutcome.RetryScheduled);
        job.Status.ShouldBe(JobStatus.Queued);
        job.AttemptCount.ShouldBe(1);
        job.NextAttemptAt.ShouldBe(Now.AddSeconds(1));
        job.LastError.ShouldBe("Simulated Transient failure.");
        _publisher.Updates.Select(u => u.Status).ShouldBe([JobStatus.Processing, JobStatus.Queued]);
        _publisher.Updates[^1].NextAttemptAt.ShouldBe(Now.AddSeconds(1));
    }

    [Fact]
    public async Task RunNext_TransientFailureOnLastAttempt_DeadLetters()
    {
        var job = Enqueue(maxAttempts: 1);

        var outcome = await Runner(FailingWith(FailureKind.Transient)).RunNextAsync(Ct);

        outcome.ShouldBe(RunOutcome.DeadLettered);
        job.Status.ShouldBe(JobStatus.Failed);
        job.Attempts.Single().Outcome.ShouldBe(AttemptOutcome.DeadLettered);
    }

    [Fact]
    public async Task RunNext_PermanentFailure_DeadLettersOnTheFirstAttempt()
    {
        var job = Enqueue(maxAttempts: 3);

        (await Runner(FailingWith(FailureKind.Permanent)).RunNextAsync(Ct)).ShouldBe(RunOutcome.DeadLettered);

        job.Status.ShouldBe(JobStatus.Failed);
        job.AttemptCount.ShouldBe(1);
    }

    [Fact]
    public async Task RunNext_FailsTwiceThenSucceeds_EndsSucceededAfterThreeAttempts()
    {
        var job = Enqueue(maxAttempts: 3);
        var calls = 0;
        var flakyLlm = new FakeLlm((_, _) => ++calls <= 2
            ? Task.FromException<LlmResponse>(new LlmCallException(FailureKind.Transient, $"429 #{calls}"))
            : Task.FromResult(FakeLlm.DefaultResponse));
        var runner = Runner(flakyLlm);

        (await runner.RunNextAsync(Ct)).ShouldBe(RunOutcome.RetryScheduled);
        _clock.Advance(TimeSpan.FromSeconds(1));
        (await runner.RunNextAsync(Ct)).ShouldBe(RunOutcome.RetryScheduled);
        (await runner.RunNextAsync(Ct)).ShouldBe(RunOutcome.Idle); // backoff not elapsed: 2s for attempt 2
        _clock.Advance(TimeSpan.FromSeconds(2));
        (await runner.RunNextAsync(Ct)).ShouldBe(RunOutcome.Succeeded);

        job.Status.ShouldBe(JobStatus.Succeeded);
        job.Attempts.Select(a => (a.AttemptNumber, a.Outcome)).ShouldBe(
        [
            (1, AttemptOutcome.RetryScheduled),
            (2, AttemptOutcome.RetryScheduled),
            (3, AttemptOutcome.Succeeded),
        ]);
    }

    [Fact]
    public async Task RunNext_AlwaysFailing_DeadLettersAfterMaxAttempts()
    {
        var job = Enqueue(maxAttempts: 3);
        var runner = Runner(FailingWith(FailureKind.Transient));

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await runner.RunNextAsync(Ct);
            _clock.Advance(TimeSpan.FromMinutes(1));
        }

        job.Status.ShouldBe(JobStatus.Failed);
        job.AttemptCount.ShouldBe(3);
        (await runner.RunNextAsync(Ct)).ShouldBe(RunOutcome.Idle); // a dead-lettered job is never claimed again
    }

    // ---------------- Graceful shutdown ----------------

    [Fact]
    public async Task RunNext_ShutdownDuringProcessing_ReleasesTheJobWithoutUsingAnAttempt()
    {
        var job = Enqueue();
        using var stopping = new CancellationTokenSource();

        var run = Runner(FakeLlm.Hanging(_clock)).RunNextAsync(stopping.Token);
        await stopping.CancelAsync();

        (await run).ShouldBe(RunOutcome.Released);
        job.Status.ShouldBe(JobStatus.Queued);
        job.AttemptCount.ShouldBe(0);
        job.Attempts.Single().Outcome.ShouldBe(AttemptOutcome.Released);
        _queue.Saved.ShouldBe([job]); // saved even though shutdown was requested
        _publisher.Updates.Select(u => u.Status).ShouldBe([JobStatus.Processing, JobStatus.Queued]);
    }

    // ---------------- Lease lost ----------------

    [Fact]
    public async Task RunNext_LeaseLostBeforeSave_ReportsItAndPublishesNoResult()
    {
        Enqueue();
        _queue.LoseLeaseOnSave = true;

        (await Runner(FakeLlm.Returning()).RunNextAsync(Ct)).ShouldBe(RunOutcome.LeaseLost);

        _publisher.Updates.Select(u => u.Status).ShouldBe([JobStatus.Processing]);
    }

    // ---------------- Crash recovery ----------------

    [Fact]
    public async Task RecoverExpiredLeases_CrashedAttemptWithAttemptsLeft_IsRequeuedAndPublished()
    {
        var job = Enqueue(maxAttempts: 3);
        job.Claim(Guid.NewGuid(), Now, Lease); // the "crashed" worker's claim
        _clock.Advance(Lease);

        var recovered = await Runner(FakeLlm.Returning()).RecoverExpiredLeasesAsync(Ct);

        recovered.ShouldBe(1);
        job.Status.ShouldBe(JobStatus.Queued);
        job.NextAttemptAt.ShouldBe(Now + Lease + TimeSpan.FromSeconds(1));
        job.Attempts.Single().Outcome.ShouldBe(AttemptOutcome.LeaseExpired);
        _publisher.Updates.ShouldHaveSingleItem().Status.ShouldBe(JobStatus.Queued);
    }

    [Fact]
    public async Task RecoverExpiredLeases_CrashedLastAttempt_DeadLetters()
    {
        var job = Enqueue(maxAttempts: 1);
        job.Claim(Guid.NewGuid(), Now, Lease);
        _clock.Advance(Lease);

        await Runner(FakeLlm.Returning()).RecoverExpiredLeasesAsync(Ct);

        job.Status.ShouldBe(JobStatus.Failed);
    }

    [Fact]
    public async Task RecoverExpiredLeases_LeaseStillValid_LeavesTheJobAlone()
    {
        var job = Enqueue();
        job.Claim(Guid.NewGuid(), Now, Lease);
        _clock.Advance(Lease - TimeSpan.FromSeconds(1));

        (await Runner(FakeLlm.Returning()).RecoverExpiredLeasesAsync(Ct)).ShouldBe(0);

        job.Status.ShouldBe(JobStatus.Processing);
        _publisher.Updates.ShouldBeEmpty();
    }

    [Fact]
    public async Task RecoverThenRun_CrashedJobIsRetriedToSuccess()
    {
        var job = Enqueue(maxAttempts: 3);
        job.Claim(Guid.NewGuid(), Now, Lease);
        _clock.Advance(Lease);
        var runner = Runner(FakeLlm.Returning());

        await runner.RecoverExpiredLeasesAsync(Ct);
        _clock.Advance(TimeSpan.FromSeconds(1));
        (await runner.RunNextAsync(Ct)).ShouldBe(RunOutcome.Succeeded);

        job.Attempts.Select(a => (a.AttemptNumber, a.Outcome)).ShouldBe(
            [(1, AttemptOutcome.LeaseExpired), (2, AttemptOutcome.Succeeded)]);
    }
}
