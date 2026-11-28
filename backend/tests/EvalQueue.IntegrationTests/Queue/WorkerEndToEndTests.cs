using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EvalQueue.Core.Jobs;
using EvalQueue.Core.Llm;
using EvalQueue.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EvalQueue.IntegrationTests.Queue;

/// <summary>
/// The real worker (hosted service) against real PostgreSQL: submit over HTTP, then watch the job
/// move through its states. Failures are forced with parameters.simulate (allowed in the test host).
/// </summary>
public sealed class WorkerEndToEndTests(PostgresFixture postgres)
{
    private static readonly Uri JobsUri = new("/jobs", UriKind.Relative);

    private static async Task<Guid> SubmitAsync(HttpClient client, object? simulate = null, string prompt = "Explain exponential backoff for retries.")
    {
        object parameters = simulate is null ? new { temperature = 0.2 } : new { temperature = 0.2, simulate };
        using var response = await client.PostAsJsonAsync(
            JobsUri,
            new { prompt, provider = "openai", model = "gpt-5", evaluatorMetric = "relevance", parameters },
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("jobId").GetGuid();
    }

    private static IOrderedEnumerable<JobAttempt> InOrder(Job job) => job.Attempts.OrderBy(a => a.StartedAt);

    [Fact]
    public async Task SubmittedJob_IsProcessedToSucceededWithResponseAndEvaluation()
    {
        await using var factory = new EvalQueueApiFactory(postgres.NewDatabaseConnectionString(), workerEnabled: true);
        using var client = factory.CreateClient();

        var id = await SubmitAsync(client);

        var job = await factory.WaitForJobAsync(id, j => j.IsTerminal);
        job.Status.ShouldBe(JobStatus.Succeeded);
        job.Response.ShouldNotBeNull().Text.ShouldContain("[simulated gpt-5]");
        job.Evaluation.ShouldNotBeNull().Metric.ShouldBe("relevance");
        job.Evaluation.Score.ShouldBeInRange(0, 1);
        job.AttemptCount.ShouldBe(1);
        job.LeaseToken.ShouldBeNull();
        job.Attempts.ShouldHaveSingleItem().Outcome.ShouldBe(AttemptOutcome.Succeeded);
    }

    [Fact]
    public async Task TransientFailures_AreRetriedWithBackoffUntilSuccess()
    {
        await using var factory = new EvalQueueApiFactory(postgres.NewDatabaseConnectionString(), workerEnabled: true);
        using var client = factory.CreateClient();

        var id = await SubmitAsync(client, simulate: new { failTimes = 2, failureKind = "transient" });

        var job = await factory.WaitForJobAsync(id, j => j.IsTerminal);
        job.Status.ShouldBe(JobStatus.Succeeded);
        job.AttemptCount.ShouldBe(3);
        var attempts = InOrder(job).ToList();
        attempts.Select(a => a.Outcome).ShouldBe(
            [AttemptOutcome.RetryScheduled, AttemptOutcome.RetryScheduled, AttemptOutcome.Succeeded]);
        attempts[0].FailureKind.ShouldBe(FailureKind.Transient);
        attempts[1].StartedAt.ShouldBeGreaterThanOrEqualTo(attempts[0].RetryAt!.Value); // backoff respected
        attempts[2].StartedAt.ShouldBeGreaterThanOrEqualTo(attempts[1].RetryAt!.Value);
    }

    [Fact]
    public async Task TransientFailuresBeyondMaxAttempts_AreDeadLettered()
    {
        await using var factory = new EvalQueueApiFactory(postgres.NewDatabaseConnectionString(), workerEnabled: true);
        using var client = factory.CreateClient();

        var id = await SubmitAsync(client, simulate: new { failTimes = 5, failureKind = "transient" });

        var job = await factory.WaitForJobAsync(id, j => j.IsTerminal);
        job.Status.ShouldBe(JobStatus.Failed);
        job.AttemptCount.ShouldBe(3);
        job.CompletedAt.ShouldNotBeNull();
        job.LastError.ShouldNotBeNull().ShouldContain("parameters.simulate");
        InOrder(job).Select(a => a.Outcome).ShouldBe(
            [AttemptOutcome.RetryScheduled, AttemptOutcome.RetryScheduled, AttemptOutcome.DeadLettered]);
    }

    [Fact]
    public async Task PermanentFailure_IsDeadLetteredWithoutRetry()
    {
        await using var factory = new EvalQueueApiFactory(postgres.NewDatabaseConnectionString(), workerEnabled: true);
        using var client = factory.CreateClient();

        var id = await SubmitAsync(client, simulate: new { failTimes = 1, failureKind = "permanent" });

        var job = await factory.WaitForJobAsync(id, j => j.IsTerminal);
        job.Status.ShouldBe(JobStatus.Failed);
        job.AttemptCount.ShouldBe(1);
        var attempt = job.Attempts.ShouldHaveSingleItem();
        attempt.Outcome.ShouldBe(AttemptOutcome.DeadLettered);
        attempt.FailureKind.ShouldBe(FailureKind.Permanent);
    }

    [Fact]
    public async Task AttemptTimeout_IsATransientFailureThatIsRetried()
    {
        await using var factory = new EvalQueueApiFactory(postgres.NewDatabaseConnectionString(), workerEnabled: true);
        using var client = factory.CreateClient();

        var id = await SubmitAsync(client, simulate: new { failTimes = 1, failureKind = "timeout" });

        var job = await factory.WaitForJobAsync(id, j => j.IsTerminal);
        job.Status.ShouldBe(JobStatus.Succeeded);
        var first = InOrder(job).First();
        first.Outcome.ShouldBe(AttemptOutcome.RetryScheduled);
        first.Error.ShouldNotBeNull().ShouldContain("timed out");
    }

    [Fact]
    public async Task ManyJobs_WithConcurrentWorkers_AreEachProcessedExactlyOnce()
    {
        await using var factory = new EvalQueueApiFactory(postgres.NewDatabaseConnectionString(), workerEnabled: true);
        using var client = factory.CreateClient();

        var ids = new List<Guid>();
        for (var i = 0; i < 20; i++)
        {
            ids.Add(await SubmitAsync(client, prompt: $"Explain queue item {i}."));
        }

        foreach (var id in ids)
        {
            var job = await factory.WaitForJobAsync(id, j => j.IsTerminal);
            job.Status.ShouldBe(JobStatus.Succeeded);
            job.Attempts.ShouldHaveSingleItem();
        }
    }

    [Fact]
    public async Task CrashedWorker_JobIsRecoveredAfterRestartAndCompleted()
    {
        var connectionString = postgres.NewDatabaseConnectionString();
        Guid id;

        // Host A: a worker claims the job and then "crashes" (never reports back) before its lease ends.
        await using (var crashed = new EvalQueueApiFactory(connectionString))
        {
            var job = await crashed.AddJobAsync(DateTimeOffset.UtcNow.AddSeconds(-5));
            id = job.Id;
            await crashed.InScopeAsync(sp => EvalQueueApiFactory.Queue(sp)
                .ClaimNextAsync(Guid.NewGuid(), DateTimeOffset.UtcNow, TimeSpan.FromMilliseconds(200), CancellationToken.None));
        }

        (await new EvalQueueApiFactory(connectionString).FindJobAsync(id))!.Status.ShouldBe(JobStatus.Processing);

        // Host B starts: recovery finds the expired lease, re-queues the job, and a worker finishes it.
        await using var restarted = new EvalQueueApiFactory(connectionString, workerEnabled: true);
        var recovered = await restarted.WaitForJobAsync(id, j => j.IsTerminal);

        recovered.Status.ShouldBe(JobStatus.Succeeded);
        InOrder(recovered).Select(a => (a.AttemptNumber, a.Outcome)).ShouldBe(
            [(1, AttemptOutcome.LeaseExpired), (2, AttemptOutcome.Succeeded)]);
    }

    [Fact]
    public async Task GracefulShutdown_InFlightJobIsReleasedWithoutUsingAnAttempt()
    {
        var connectionString = postgres.NewDatabaseConnectionString();
        Guid id;

        await using (var stopping = new EvalQueueApiFactory(
            connectionString,
            workerEnabled: true,
            configureServices: services => services.Replace(ServiceDescriptor.Singleton<ILlmClientResolver, HangingLlm>())))
        {
            using var client = stopping.CreateClient();
            id = await SubmitAsync(client);
            await stopping.WaitForJobAsync(id, j => j.Status == JobStatus.Processing);
        } // disposing stops the host: the worker is cancelled mid-call

        await using var inspector = new EvalQueueApiFactory(connectionString);
        var job = (await inspector.FindJobAsync(id)).ShouldNotBeNull();
        job.Status.ShouldBe(JobStatus.Queued);
        job.AttemptCount.ShouldBe(0);
        job.LeaseToken.ShouldBeNull();
        job.Attempts.ShouldHaveSingleItem().Outcome.ShouldBe(AttemptOutcome.Released);
    }

    /// <summary>An LLM call that never returns until it is cancelled.</summary>
    private sealed class HangingLlm : ILlmClientResolver, ILlmClient
    {
        public ILlmClient ForProvider(LlmProvider provider) => this;

        public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }
}
