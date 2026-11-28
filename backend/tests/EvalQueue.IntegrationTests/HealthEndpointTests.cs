using System.Net;
using EvalQueue.IntegrationTests.Infrastructure;

namespace EvalQueue.IntegrationTests;

public sealed class HealthEndpointTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly EvalQueueApiFactory _factory = new(postgres.NewDatabaseConnectionString());

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    [Fact]
    public async Task GetHealth_WhenAppIsRunning_ReturnsOk()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
