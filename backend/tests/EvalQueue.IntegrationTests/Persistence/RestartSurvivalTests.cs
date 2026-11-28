using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EvalQueue.Core.Jobs;
using EvalQueue.IntegrationTests.Infrastructure;

namespace EvalQueue.IntegrationTests.Persistence;

public sealed class RestartSurvivalTests(PostgresFixture postgres)
{
    [Fact]
    public async Task SubmittedJob_AfterHostRestart_IsStillQueued()
    {
        var ct = TestContext.Current.CancellationToken;
        var connectionString = postgres.ConnectionStringFor($"evalqueue_restart_{Guid.NewGuid():N}");
        Guid jobId;

        await using (var first = new EvalQueueApiFactory(connectionString))
        {
            using var client = first.CreateClient();
            using var response = await client.PostAsJsonAsync(
                new Uri("/jobs", UriKind.Relative),
                new { prompt = "Survive a restart", provider = "openai", model = "gpt-5", evaluatorMetric = "relevance" },
                ct);
            response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            jobId = (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("jobId").GetGuid();
        }

        await using var second = new EvalQueueApiFactory(connectionString);
        using var secondClient = second.CreateClient();

        var job = (await second.FindJobAsync(jobId)).ShouldNotBeNull();
        job.Status.ShouldBe(JobStatus.Queued);
        job.Prompt.ShouldBe("Survive a restart");
        job.ParametersJson.ShouldBe("{}");
    }
}
