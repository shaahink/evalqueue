using System.Net.Http.Json;
using EvalQueue.IntegrationTests.Infrastructure;

namespace EvalQueue.IntegrationTests;

/// <summary>The Angular dev server (another origin) must be able to call the API and read Location.</summary>
public sealed class CorsTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly Uri JobsUri = new("/jobs", UriKind.Relative);

    private readonly EvalQueueApiFactory _factory = new(postgres.NewDatabaseConnectionString());

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    [Fact]
    public async Task Preflight_FromAllowedOrigin_IsAllowed()
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, JobsUri);
        request.Headers.Add("Origin", EvalQueueApiFactory.AngularDevOrigin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "content-type");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.Headers.GetValues("Access-Control-Allow-Origin").ShouldBe([EvalQueueApiFactory.AngularDevOrigin]);
    }

    [Fact]
    public async Task Preflight_FromUnknownOrigin_IsNotAllowed()
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, JobsUri);
        request.Headers.Add("Origin", "https://evil.example");
        request.Headers.Add("Access-Control-Request-Method", "POST");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.Headers.Contains("Access-Control-Allow-Origin").ShouldBeFalse();
    }

    [Fact]
    public async Task Post_FromAllowedOrigin_ExposesLocationHeader()
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, JobsUri)
        {
            Content = JsonContent.Create(new
            {
                prompt = "hello",
                provider = "openai",
                model = "gpt-5",
                evaluatorMetric = "relevance",
            }),
        };
        request.Headers.Add("Origin", EvalQueueApiFactory.AngularDevOrigin);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.Headers.GetValues("Access-Control-Expose-Headers").ShouldContain(h => h.Contains("Location"));
    }
}
