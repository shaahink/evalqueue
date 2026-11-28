using EvalQueue.Core.Jobs;
using EvalQueue.Core.Queue;

namespace EvalQueue.UnitTests.Jobs;

/// <summary>
/// The job state machine:
/// Queued -Claim-> Processing -Succeed-> Succeeded
///                 Processing -Fail(retry)/ExpireLease(retry)-> Queued
///                 Processing -Fail(dead-letter)/ExpireLease(dead-letter)-> Failed
///                 Processing -Release-> Queued (attempt given back)
/// </summary>
public sealed class JobTransitionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(60);
    private static readonly Guid TokenA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid TokenB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly LlmResponse Response = new("answer", 3, 5, TimeSpan.FromMilliseconds(400));
    private static readonly EvaluationOutcome Evaluation = new("conciseness", 0.9, "{}");

    private static Job Queued(int maxAttempts = 3) =>
        Job.Submit(new JobDefinition("prompt", LlmProvider.OpenAI, "gpt-5", "{}", "conciseness", []), maxAttempts, T0);

    private static Job Claimed(int maxAttempts = 3, Guid? token = null)
    {
        var job = Queued(maxAttempts);
        job.Claim(token ?? TokenA, T0, Lease);
        return job;
    }

    private static Job Succeeded()
    {
        var job = Claimed();
        job.Succeed(TokenA, Response, Evaluation, T0.AddSeconds(1));
        return job;
    }

    private static Job DeadLettered()
    {
        var job = Claimed();
        job.Fail(TokenA, FailureKind.Permanent, "boom", new RetryDecision.DeadLetter(), T0.AddSeconds(1));
        return job;
    }

    // ---------------- Claim ----------------

    [Fact]
    public void Claim_DueQueuedJob_MovesToProcessingWithLeaseAndNewAttempt()
    {
        var job = Queued();

        job.Claim(TokenA, T0.AddSeconds(5), Lease);

        job.Status.ShouldBe(JobStatus.Processing);
        job.AttemptCount.ShouldBe(1);
        job.LeaseToken.ShouldBe(TokenA);
        job.LeaseExpiresAt.ShouldBe(T0.AddSeconds(65));
        job.UpdatedAt.ShouldBe(T0.AddSeconds(5));
        var attempt = job.Attempts.ShouldHaveSingleItem();
        attempt.AttemptNumber.ShouldBe(1);
        attempt.LeaseToken.ShouldBe(TokenA);
        attempt.Outcome.ShouldBe(AttemptOutcome.InProgress);
        attempt.StartedAt.ShouldBe(T0.AddSeconds(5));
        attempt.FinishedAt.ShouldBeNull();
        attempt.JobId.ShouldBe(job.Id);
    }

    [Fact]
    public void Claim_JobNotYetDue_Throws()
    {
        var job = Claimed();
        job.Fail(TokenA, FailureKind.Transient, "429", new RetryDecision.Retry(T0.AddSeconds(30)), T0.AddSeconds(1));

        Should.Throw<InvalidJobTransitionException>(() => job.Claim(TokenB, T0.AddSeconds(29), Lease));
    }

    [Fact]
    public void Claim_ExactlyAtNextAttemptAt_IsAllowed()
    {
        var job = Claimed();
        job.Fail(TokenA, FailureKind.Transient, "429", new RetryDecision.Retry(T0.AddSeconds(30)), T0.AddSeconds(1));

        job.Claim(TokenB, T0.AddSeconds(30), Lease);

        job.Status.ShouldBe(JobStatus.Processing);
        job.AttemptCount.ShouldBe(2);
    }

    [Fact]
    public void Claim_AlreadyProcessing_Throws()
    {
        Should.Throw<InvalidJobTransitionException>(() => Claimed().Claim(TokenB, T0, Lease));
    }

    [Fact]
    public void Claim_Succeeded_Throws()
    {
        Should.Throw<InvalidJobTransitionException>(() => Succeeded().Claim(TokenB, T0.AddMinutes(1), Lease));
    }

    [Fact]
    public void Claim_Failed_Throws()
    {
        Should.Throw<InvalidJobTransitionException>(() => DeadLettered().Claim(TokenB, T0.AddMinutes(1), Lease));
    }

    [Fact]
    public void Claim_EmptyLeaseToken_Throws()
    {
        Should.Throw<ArgumentException>(() => Queued().Claim(Guid.Empty, T0, Lease));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Claim_NonPositiveLease_Throws(int seconds)
    {
        Should.Throw<ArgumentOutOfRangeException>(() => Queued().Claim(TokenA, T0, TimeSpan.FromSeconds(seconds)));
    }

    // ---------------- Succeed ----------------

    [Fact]
    public void Succeed_WithCurrentLease_CompletesJobAndAttempt()
    {
        var job = Claimed();
        var done = T0.AddSeconds(2);

        job.Succeed(TokenA, Response, Evaluation, done);

        job.Status.ShouldBe(JobStatus.Succeeded);
        job.Response.ShouldBe(Response);
        job.Evaluation.ShouldBe(Evaluation);
        job.CompletedAt.ShouldBe(done);
        job.UpdatedAt.ShouldBe(done);
        job.LeaseToken.ShouldBeNull();
        job.LeaseExpiresAt.ShouldBeNull();
        job.LastError.ShouldBeNull();
        var attempt = job.Attempts.ShouldHaveSingleItem();
        attempt.Outcome.ShouldBe(AttemptOutcome.Succeeded);
        attempt.FinishedAt.ShouldBe(done);
        attempt.Error.ShouldBeNull();
    }

    [Fact]
    public void Succeed_AfterEarlierFailure_ClearsLastError()
    {
        var job = Claimed();
        job.Fail(TokenA, FailureKind.Transient, "429", new RetryDecision.Retry(T0.AddSeconds(2)), T0.AddSeconds(1));
        job.Claim(TokenB, T0.AddSeconds(2), Lease);

        job.Succeed(TokenB, Response, Evaluation, T0.AddSeconds(3));

        job.LastError.ShouldBeNull();
        job.Attempts.Select(a => a.Outcome).ShouldBe([AttemptOutcome.RetryScheduled, AttemptOutcome.Succeeded]);
    }

    [Fact]
    public void Succeed_WithStaleLeaseToken_Throws()
    {
        Should.Throw<InvalidJobTransitionException>(() => Claimed().Succeed(TokenB, Response, Evaluation, T0));
    }

    [Fact]
    public void Succeed_WhenQueued_Throws()
    {
        Should.Throw<InvalidJobTransitionException>(() => Queued().Succeed(TokenA, Response, Evaluation, T0));
    }

    [Fact]
    public void Succeed_Twice_Throws()
    {
        Should.Throw<InvalidJobTransitionException>(() => Succeeded().Succeed(TokenA, Response, Evaluation, T0));
    }

    [Fact]
    public void Succeed_NullResponseOrEvaluation_Throws()
    {
        Should.Throw<ArgumentNullException>(() => Claimed().Succeed(TokenA, null!, Evaluation, T0));
        Should.Throw<ArgumentNullException>(() => Claimed().Succeed(TokenA, Response, null!, T0));
    }

    // ---------------- Fail: retry ----------------

    [Fact]
    public void Fail_WithRetryDecision_RequeuesWithBackoffAndKeepsAttemptCount()
    {
        var job = Claimed();
        var failedAt = T0.AddSeconds(1);
        var retryAt = T0.AddSeconds(4);

        job.Fail(TokenA, FailureKind.Transient, "Simulated rate limit (429).", new RetryDecision.Retry(retryAt), failedAt);

        job.Status.ShouldBe(JobStatus.Queued);
        job.AttemptCount.ShouldBe(1);
        job.NextAttemptAt.ShouldBe(retryAt);
        job.LastError.ShouldBe("Simulated rate limit (429).");
        job.LeaseToken.ShouldBeNull();
        job.LeaseExpiresAt.ShouldBeNull();
        job.CompletedAt.ShouldBeNull();
        job.UpdatedAt.ShouldBe(failedAt);
        var attempt = job.Attempts.ShouldHaveSingleItem();
        attempt.Outcome.ShouldBe(AttemptOutcome.RetryScheduled);
        attempt.FailureKind.ShouldBe(FailureKind.Transient);
        attempt.Error.ShouldBe("Simulated rate limit (429).");
        attempt.RetryAt.ShouldBe(retryAt);
        attempt.FinishedAt.ShouldBe(failedAt);
    }

    [Fact]
    public void Fail_RetryDecisionWithNoAttemptsLeft_Throws()
    {
        var job = Claimed(maxAttempts: 1);

        Should.Throw<InvalidJobTransitionException>(() =>
            job.Fail(TokenA, FailureKind.Transient, "429", new RetryDecision.Retry(T0.AddSeconds(2)), T0.AddSeconds(1)));
    }

    [Fact]
    public void Fail_RejectedTransition_LeavesTheJobUnchanged()
    {
        var job = Claimed(maxAttempts: 1);

        Should.Throw<InvalidJobTransitionException>(() =>
            job.Fail(TokenA, FailureKind.Transient, "429", new RetryDecision.Retry(T0.AddSeconds(2)), T0.AddSeconds(1)));

        job.Status.ShouldBe(JobStatus.Processing);
        job.LastError.ShouldBeNull();
        job.LeaseToken.ShouldBe(TokenA);
        job.Attempts.Single().Outcome.ShouldBe(AttemptOutcome.InProgress);
    }

    [Fact]
    public void Fail_RetryScheduledInThePast_Throws()
    {
        Should.Throw<ArgumentOutOfRangeException>(() =>
            Claimed().Fail(TokenA, FailureKind.Transient, "429", new RetryDecision.Retry(T0), T0.AddSeconds(1)));
    }

    [Fact]
    public void Fail_RetryWithZeroDelay_IsAllowed()
    {
        var job = Claimed();

        job.Fail(TokenA, FailureKind.Transient, "429", new RetryDecision.Retry(T0.AddSeconds(1)), T0.AddSeconds(1));

        job.NextAttemptAt.ShouldBe(T0.AddSeconds(1));
    }

    // ---------------- Fail: dead-letter ----------------

    [Fact]
    public void Fail_WithDeadLetterDecision_MarksJobFailed()
    {
        var job = Claimed();
        var failedAt = T0.AddSeconds(1);

        job.Fail(TokenA, FailureKind.Permanent, "Simulated invalid request (400).", new RetryDecision.DeadLetter(), failedAt);

        job.Status.ShouldBe(JobStatus.Failed);
        job.CompletedAt.ShouldBe(failedAt);
        job.LastError.ShouldBe("Simulated invalid request (400).");
        job.LeaseToken.ShouldBeNull();
        job.Response.ShouldBeNull();
        var attempt = job.Attempts.ShouldHaveSingleItem();
        attempt.Outcome.ShouldBe(AttemptOutcome.DeadLettered);
        attempt.FailureKind.ShouldBe(FailureKind.Permanent);
        attempt.RetryAt.ShouldBeNull();
    }

    [Fact]
    public void Fail_FullRetryCycle_ExhaustsAttemptsThenDeadLetters()
    {
        var job = Queued(maxAttempts: 3);
        var t = T0;
        Guid[] tokens = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];

        for (var i = 0; i < 2; i++)
        {
            job.Claim(tokens[i], t, Lease);
            job.Fail(tokens[i], FailureKind.Transient, $"429 #{i + 1}", new RetryDecision.Retry(t.AddSeconds(2)), t.AddSeconds(1));
            t = t.AddSeconds(2);
        }

        job.Claim(tokens[2], t, Lease);
        job.Fail(tokens[2], FailureKind.Transient, "429 #3", new RetryDecision.DeadLetter(), t.AddSeconds(1));

        job.Status.ShouldBe(JobStatus.Failed);
        job.AttemptCount.ShouldBe(3);
        job.LastError.ShouldBe("429 #3");
        job.Attempts.Select(a => (a.AttemptNumber, a.Outcome)).ShouldBe(
        [
            (1, AttemptOutcome.RetryScheduled),
            (2, AttemptOutcome.RetryScheduled),
            (3, AttemptOutcome.DeadLettered),
        ]);
    }

    [Fact]
    public void Fail_VeryLongError_IsTruncated()
    {
        var job = Claimed();

        job.Fail(TokenA, FailureKind.Permanent, new string('x', 10_000), new RetryDecision.DeadLetter(), T0.AddSeconds(1));

        job.LastError!.Length.ShouldBe(Job.MaxErrorLength);
        job.Attempts.Single().Error!.Length.ShouldBe(Job.MaxErrorLength);
    }

    [Fact]
    public void Fail_WithStaleLeaseToken_Throws()
    {
        Should.Throw<InvalidJobTransitionException>(() =>
            Claimed().Fail(TokenB, FailureKind.Permanent, "x", new RetryDecision.DeadLetter(), T0));
    }

    [Fact]
    public void Fail_WhenQueued_Throws()
    {
        Should.Throw<InvalidJobTransitionException>(() =>
            Queued().Fail(TokenA, FailureKind.Permanent, "x", new RetryDecision.DeadLetter(), T0));
    }

    [Fact]
    public void Fail_AfterDeadLetter_Throws()
    {
        Should.Throw<InvalidJobTransitionException>(() =>
            DeadLettered().Fail(TokenA, FailureKind.Permanent, "x", new RetryDecision.DeadLetter(), T0));
    }

    [Fact]
    public void Fail_BlankErrorOrNullDecision_Throws()
    {
        Should.Throw<ArgumentException>(() =>
            Claimed().Fail(TokenA, FailureKind.Permanent, " ", new RetryDecision.DeadLetter(), T0));
        Should.Throw<ArgumentNullException>(() =>
            Claimed().Fail(TokenA, FailureKind.Permanent, "x", null!, T0));
    }

    // ---------------- Release (graceful shutdown) ----------------

    [Fact]
    public void Release_WithCurrentLease_RequeuesImmediatelyAndGivesTheAttemptBack()
    {
        var job = Claimed();
        var stoppedAt = T0.AddSeconds(3);

        job.Release(TokenA, stoppedAt);

        job.Status.ShouldBe(JobStatus.Queued);
        job.AttemptCount.ShouldBe(0);
        job.NextAttemptAt.ShouldBe(stoppedAt);
        job.LeaseToken.ShouldBeNull();
        job.LeaseExpiresAt.ShouldBeNull();
        var attempt = job.Attempts.ShouldHaveSingleItem();
        attempt.Outcome.ShouldBe(AttemptOutcome.Released);
        attempt.FinishedAt.ShouldBe(stoppedAt);
    }

    [Fact]
    public void Release_ThenClaimAgain_ReusesTheAttemptNumber()
    {
        var job = Claimed();
        job.Release(TokenA, T0.AddSeconds(1));

        job.Claim(TokenB, T0.AddSeconds(2), Lease);

        job.AttemptCount.ShouldBe(1);
        job.Attempts.Select(a => (a.AttemptNumber, a.Outcome)).ShouldBe(
            [(1, AttemptOutcome.Released), (1, AttemptOutcome.InProgress)]);
    }

    [Fact]
    public void Release_WithStaleLeaseToken_Throws()
    {
        Should.Throw<InvalidJobTransitionException>(() => Claimed().Release(TokenB, T0));
    }

    [Fact]
    public void Release_WhenNotProcessing_Throws()
    {
        Should.Throw<InvalidJobTransitionException>(() => Queued().Release(TokenA, T0));
        Should.Throw<InvalidJobTransitionException>(() => Succeeded().Release(TokenA, T0));
    }

    // ---------------- ExpireLease (crash recovery) ----------------

    [Fact]
    public void IsLeaseExpired_BeforeAndAfterExpiry()
    {
        var job = Claimed();

        job.IsLeaseExpired(T0.AddSeconds(59)).ShouldBeFalse();
        job.IsLeaseExpired(T0.AddSeconds(60)).ShouldBeTrue();
        Queued().IsLeaseExpired(T0.AddDays(1)).ShouldBeFalse();
    }

    [Fact]
    public void ExpireLease_WithAttemptsLeft_RequeuesAndRecordsTheLostAttempt()
    {
        var job = Claimed();
        var recoveredAt = T0.AddSeconds(61);
        var retryAt = T0.AddSeconds(63);

        job.ExpireLease(recoveredAt, new RetryDecision.Retry(retryAt));

        job.Status.ShouldBe(JobStatus.Queued);
        job.AttemptCount.ShouldBe(1); // the crashed attempt counts
        job.NextAttemptAt.ShouldBe(retryAt);
        job.LeaseToken.ShouldBeNull();
        job.LastError.ShouldNotBeNull().ShouldContain("Lease expired");
        var attempt = job.Attempts.ShouldHaveSingleItem();
        attempt.Outcome.ShouldBe(AttemptOutcome.LeaseExpired);
        attempt.FailureKind.ShouldBe(FailureKind.Transient);
        attempt.FinishedAt.ShouldBe(recoveredAt);
        attempt.RetryAt.ShouldBe(retryAt);
    }

    [Fact]
    public void ExpireLease_OnLastAttempt_DeadLetters()
    {
        var job = Claimed(maxAttempts: 1);

        job.ExpireLease(T0.AddSeconds(61), new RetryDecision.DeadLetter());

        job.Status.ShouldBe(JobStatus.Failed);
        job.CompletedAt.ShouldBe(T0.AddSeconds(61));
        job.Attempts.Single().Outcome.ShouldBe(AttemptOutcome.LeaseExpired);
    }

    [Fact]
    public void ExpireLease_BeforeTheLeaseRunsOut_Throws()
    {
        Should.Throw<InvalidJobTransitionException>(() =>
            Claimed().ExpireLease(T0.AddSeconds(59), new RetryDecision.Retry(T0.AddSeconds(70))));
    }

    [Fact]
    public void ExpireLease_WhenNotProcessing_Throws()
    {
        Should.Throw<InvalidJobTransitionException>(() =>
            Queued().ExpireLease(T0.AddDays(1), new RetryDecision.DeadLetter()));
    }

    [Fact]
    public void ExpireLease_ThenStaleWorkerTriesToFinish_IsRejected()
    {
        var job = Claimed();
        job.ExpireLease(T0.AddSeconds(61), new RetryDecision.Retry(T0.AddSeconds(62)));
        job.Claim(TokenB, T0.AddSeconds(62), Lease);

        // The original worker (token A) wakes up and tries to report success.
        Should.Throw<InvalidJobTransitionException>(() => job.Succeed(TokenA, Response, Evaluation, T0.AddSeconds(63)));
        job.LeaseToken.ShouldBe(TokenB);
    }

    // ---------------- Timestamps ----------------

    [Fact]
    public void Transitions_NonUtcTimes_AreStoredAsUtc()
    {
        var job = Queued();
        var local = new DateTimeOffset(2026, 11, 28, 15, 30, 5, TimeSpan.FromHours(3.5));

        job.Claim(TokenA, local, Lease);

        job.UpdatedAt.Offset.ShouldBe(TimeSpan.Zero);
        job.LeaseExpiresAt!.Value.Offset.ShouldBe(TimeSpan.Zero);
        job.Attempts.Single().StartedAt.Offset.ShouldBe(TimeSpan.Zero);
    }
}
