using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EvalQueue.IntegrationTests.Infrastructure;

namespace EvalQueue.IntegrationTests.Jobs;

/// <summary>GET /jobs (pagination, status filter) and GET /jobs/{id} contracts.</summary>
public sealed class JobQueryEndpointTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string url, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await client.GetAsync(new Uri(url, UriKind.Relative), Ct);
        response.StatusCode.ShouldBe(expected);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    [Fact]
    public async Task List_PagesNewestFirstWithTotals()
    {
        await using var factory = new EvalQueueApiFactory(postgres.NewDatabaseConnectionString());
        using var client = factory.CreateClient();
        var ids = new List<Guid>();
        for (var i = 0; i < 25; i++)
        {
            ids.Add((await factory.AddJobAsync(T0.AddSeconds(i))).Id);
        }

        var first = await GetJsonAsync(client, "/jobs?page=1&pageSize=10");
        var last = await GetJsonAsync(client, "/jobs?page=3&pageSize=10");
        var beyond = await GetJsonAsync(client, "/jobs?page=4&pageSize=10");

        first.GetProperty("totalCount").GetInt32().ShouldBe(25);
        first.GetProperty("totalPages").GetInt32().ShouldBe(3);
        first.GetProperty("page").GetInt32().ShouldBe(1);
        first.GetProperty("pageSize").GetInt32().ShouldBe(10);
        var firstIds = first.GetProperty("items").EnumerateArray().Select(j => j.GetProperty("id").GetGuid()).ToList();
        firstIds.ShouldBe(Enumerable.Reverse(ids).Take(10).ToList()); // newest first
        last.GetProperty("items").GetArrayLength().ShouldBe(5);
        beyond.GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task List_WithoutParameters_UsesPageOneAndSizeTwenty()
    {
        await using var factory = new EvalQueueApiFactory(postgres.NewDatabaseConnectionString());
        using var client = factory.CreateClient();
        for (var i = 0; i < 21; i++)
        {
            await factory.AddJobAsync(T0.AddSeconds(i));
        }

        var page = await GetJsonAsync(client, "/jobs");

        page.GetProperty("page").GetInt32().ShouldBe(1);
        page.GetProperty("pageSize").GetInt32().ShouldBe(20);
        page.GetProperty("items").GetArrayLength().ShouldBe(20);
    }

    [Fact]
    public async Task List_StatusFilter_ReturnsOnlyMatchingJobs()
    {
        await using var factory = new EvalQueueApiFactory(postgres.NewDatabaseConnectionString());
        using var client = factory.CreateClient();
        await factory.AddJobAsync(T0);
        await factory.AddJobAsync(T0.AddSeconds(1));
        await factory.InScopeAsync(sp => EvalQueueApiFactory.Queue(sp)
            .ClaimNextAsync(Guid.NewGuid(), T0.AddMinutes(1), TimeSpan.FromMinutes(5), CancellationToken.None));

        var processing = await GetJsonAsync(client, "/jobs?status=processing");
        var queued = await GetJsonAsync(client, "/jobs?status=Queued");

        processing.GetProperty("totalCount").GetInt32().ShouldBe(1);
        processing.GetProperty("items")[0].GetProperty("status").GetString().ShouldBe("Processing");
        queued.GetProperty("totalCount").GetInt32().ShouldBe(1);
    }

    [Theory]
    [InlineData("/jobs?page=0", "page")]
    [InlineData("/jobs?pageSize=0", "pageSize")]
    [InlineData("/jobs?pageSize=101", "pageSize")]
    [InlineData("/jobs?status=done", "status")]
    [InlineData("/jobs?status=1", "status")]
    public async Task List_InvalidQuery_Returns400WithFieldError(string url, string field)
    {
        await using var factory = new EvalQueueApiFactory(postgres.NewDatabaseConnectionString());
        using var client = factory.CreateClient();

        var problem = await GetJsonAsync(client, url, HttpStatusCode.BadRequest);

        problem.GetProperty("errors").EnumerateObject().Select(p => p.Name).ShouldBe([field]);
    }

    [Fact]
    public async Task Get_UnknownId_Returns404Problem()
    {
        await using var factory = new EvalQueueApiFactory(postgres.NewDatabaseConnectionString());
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri($"/jobs/{Guid.NewGuid()}", UriKind.Relative), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task Get_FinishedJob_ReturnsResultAndAttemptHistory()
    {
        await using var factory = new EvalQueueApiFactory(postgres.NewDatabaseConnectionString(), workerEnabled: true);
        using var client = factory.CreateClient();
        using var submit = await client.PostAsJsonAsync(
            new Uri("/jobs", UriKind.Relative),
            new
            {
                prompt = "Explain exponential backoff.",
                provider = "openai",
                model = "gpt-5",
                evaluatorMetric = "conciseness",
                parameters = new { temperature = 0.5, simulate = new { failTimes = 1 } },
            },
            Ct);
        var id = (await submit.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("jobId").GetGuid();
        await factory.WaitForJobAsync(id, j => j.IsTerminal);

        var job = await GetJsonAsync(client, $"/jobs/{id}");

        job.GetProperty("status").GetString().ShouldBe("Succeeded");
        job.GetProperty("provider").GetString().ShouldBe("openai");
        job.GetProperty("prompt").GetString().ShouldBe("Explain exponential backoff.");
        job.GetProperty("parameters").GetProperty("temperature").GetDouble().ShouldBe(0.5);
        job.GetProperty("attemptCount").GetInt32().ShouldBe(2);
        job.GetProperty("response").GetProperty("text").GetString().ShouldNotBeNullOrWhiteSpace();
        job.GetProperty("response").GetProperty("latencyMs").ValueKind.ShouldBe(JsonValueKind.Number);
        var evaluation = job.GetProperty("evaluation");
        evaluation.GetProperty("metric").GetString().ShouldBe("conciseness");
        job.GetProperty("score").GetDouble().ShouldBe(evaluation.GetProperty("score").GetDouble());
        evaluation.GetProperty("details").GetProperty("wordCount").GetInt32().ShouldBeGreaterThan(0);
        var attempts = job.GetProperty("attempts").EnumerateArray().ToList();
        attempts.Select(a => a.GetProperty("outcome").GetString()).ShouldBe(["RetryScheduled", "Succeeded"]);
        attempts[0].GetProperty("failureKind").GetString().ShouldBe("Transient");
        attempts[0].GetProperty("retryAt").ValueKind.ShouldBe(JsonValueKind.String);
    }
}
