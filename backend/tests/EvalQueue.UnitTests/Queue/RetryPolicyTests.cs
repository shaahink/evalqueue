using EvalQueue.Core.Jobs;
using EvalQueue.Core.Queue;
using EvalQueue.UnitTests.TestDoubles;

namespace EvalQueue.UnitTests.Queue;

public sealed class RetryPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static RetryPolicy Policy(double random = 0.5, int maxAttempts = 3, double baseSeconds = 2, double maxSeconds = 60) =>
        new(
            new RetryOptions
            {
                MaxAttempts = maxAttempts,
                BaseDelay = TimeSpan.FromSeconds(baseSeconds),
                MaxDelay = TimeSpan.FromSeconds(maxSeconds),
            },
            new FixedRandom(random));

    // --- Backoff: min(base * 2^(attempt-1), max) * jitter, jitter in [0, 1) ---

    [Theory]
    [InlineData(1, 1.0)]  // 2s cap * 0.5
    [InlineData(2, 2.0)]  // 4s cap * 0.5
    [InlineData(3, 4.0)]  // 8s cap * 0.5
    [InlineData(5, 16.0)] // 32s cap * 0.5
    public void Backoff_DoublesWithEachAttempt(int attempt, double expectedSeconds)
    {
        Policy(random: 0.5).Backoff(attempt).ShouldBe(TimeSpan.FromSeconds(expectedSeconds));
    }

    [Theory]
    [InlineData(6)]   // 64s uncapped
    [InlineData(10)]
    [InlineData(1_000)]
    [InlineData(int.MaxValue)] // no overflow
    public void Backoff_IsCappedAtMaxDelay(int attempt)
    {
        Policy(random: 0.5).Backoff(attempt).ShouldBe(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void Backoff_JitterAtZero_GivesNoDelay()
    {
        Policy(random: 0).Backoff(3).ShouldBe(TimeSpan.Zero);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.25)]
    [InlineData(0.999999)]
    public void Backoff_IsAlwaysWithinZeroAndTheCap(double random)
    {
        var delay = Policy(random).Backoff(2);

        delay.ShouldBeGreaterThanOrEqualTo(TimeSpan.Zero);
        delay.ShouldBeLessThan(TimeSpan.FromSeconds(4));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Backoff_AttemptBelowOne_Throws(int attempt)
    {
        Should.Throw<ArgumentOutOfRangeException>(() => Policy().Backoff(attempt));
    }

    [Fact]
    public void Backoff_WithRealRandom_StaysWithinBoundsOverManySamples()
    {
        var policy = new RetryPolicy(new RetryOptions(), new Random(42));

        for (var i = 0; i < 1_000; i++)
        {
            policy.Backoff(3).ShouldBeInRange(TimeSpan.Zero, TimeSpan.FromSeconds(8));
        }
    }

    // --- Decide: retry with backoff, or dead-letter ---

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Decide_TransientFailureWithAttemptsLeft_RetriesAfterBackoff(int attemptCount)
    {
        var policy = Policy(random: 0.5);

        var decision = policy.Decide(attemptCount, maxAttempts: 3, FailureKind.Transient, Now);

        decision.ShouldBe(new RetryDecision.Retry(Now + policy.Backoff(attemptCount)));
    }

    [Fact]
    public void Decide_TransientFailureOnLastAttempt_DeadLetters()
    {
        Policy().Decide(attemptCount: 3, maxAttempts: 3, FailureKind.Transient, Now)
            .ShouldBeOfType<RetryDecision.DeadLetter>();
    }

    [Fact]
    public void Decide_AttemptCountBeyondMax_DeadLetters()
    {
        Policy().Decide(attemptCount: 7, maxAttempts: 3, FailureKind.Transient, Now)
            .ShouldBeOfType<RetryDecision.DeadLetter>();
    }

    [Fact]
    public void Decide_PermanentFailure_DeadLettersOnFirstAttempt()
    {
        Policy().Decide(attemptCount: 1, maxAttempts: 3, FailureKind.Permanent, Now)
            .ShouldBeOfType<RetryDecision.DeadLetter>();
    }

    [Fact]
    public void Decide_MaxAttemptsOfOne_NeverRetries()
    {
        Policy().Decide(attemptCount: 1, maxAttempts: 1, FailureKind.Transient, Now)
            .ShouldBeOfType<RetryDecision.DeadLetter>();
    }

    [Fact]
    public void Decide_UsesTheJobsMaxAttemptsNotTheConfiguredOne()
    {
        // The job copied MaxAttempts=5 at submit; config has since changed to 3.
        Policy(maxAttempts: 3).Decide(attemptCount: 3, maxAttempts: 5, FailureKind.Transient, Now)
            .ShouldBeOfType<RetryDecision.Retry>();
    }

    [Fact]
    public void Decide_NonUtcNow_RetryTimeIsUtc()
    {
        var local = new DateTimeOffset(2026, 11, 28, 15, 30, 0, TimeSpan.FromHours(3.5));

        var retry = Policy(random: 0.5).Decide(1, 3, FailureKind.Transient, local).ShouldBeOfType<RetryDecision.Retry>();

        retry.At.Offset.ShouldBe(TimeSpan.Zero);
        retry.At.ShouldBe(local + TimeSpan.FromSeconds(1));
    }
}
