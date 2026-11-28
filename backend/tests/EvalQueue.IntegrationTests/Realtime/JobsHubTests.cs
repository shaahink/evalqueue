using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using EvalQueue.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace EvalQueue.IntegrationTests.Realtime;

/// <summary>A SignalR client sees every committed transition of a job, in order.</summary>
public sealed class JobsHubTests(PostgresFixture postgres)
{
    private sealed record Update(Guid JobId, string Status, int AttemptCount, double? Score);

    [Fact]
    public async Task Subscriber_ReceivesQueuedProcessingRetryAndSucceededUpdates()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new EvalQueueApiFactory(postgres.NewDatabaseConnectionString(), workerEnabled: true);
        using var client = factory.CreateClient();

        var updates = new ConcurrentQueue<Update>();
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "hubs/jobs"), options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
            })
            .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
            .Build();
        hub.On<JsonElement>("JobUpdated", message => updates.Enqueue(new Update(
            message.GetProperty("jobId").GetGuid(),
            message.GetProperty("status").GetString()!,
            message.GetProperty("attemptCount").GetInt32(),
            message.GetProperty("score").ValueKind == JsonValueKind.Number ? message.GetProperty("score").GetDouble() : null)));
        await hub.StartAsync(ct);

        using var submit = await client.PostAsJsonAsync(
            new Uri("/jobs", UriKind.Relative),
            new
            {
                prompt = "Explain leases.",
                provider = "anthropic",
                model = "claude-sonnet-5-5",
                evaluatorMetric = "relevance",
                parameters = new { simulate = new { failTimes = 1 } },
            },
            ct);
        var id = (await submit.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("jobId").GetGuid();

        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!updates.Any(u => u.JobId == id && u.Status == "Succeeded") && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50, ct);
        }

        var forJob = updates.Where(u => u.JobId == id).ToList();
        forJob.Select(u => (u.Status, u.AttemptCount)).ShouldBe(
        [
            ("Queued", 0),      // submitted
            ("Processing", 1),  // first claim
            ("Queued", 1),      // transient failure: retry scheduled
            ("Processing", 2),  // second claim
            ("Succeeded", 2),
        ]);
        forJob[^1].Score.ShouldNotBeNull();
    }
}
