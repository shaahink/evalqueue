using System.Net.Http.Json;
using System.Text.Json;
using EvalQueue.IntegrationTests.Infrastructure;

namespace EvalQueue.IntegrationTests;

/// <summary>
/// The frontend generates its client types from /openapi/v1.json, so the document is part of the
/// contract: required fields and enum values must match docs/api-contracts.md.
/// </summary>
public sealed class OpenApiDocumentTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly EvalQueueApiFactory _factory = new(postgres.NewDatabaseConnectionString());
    private JsonElement _schemas;

    public async ValueTask InitializeAsync()
    {
        using var client = _factory.CreateClient();
        var document = await client.GetFromJsonAsync<JsonElement>(
            new Uri("/openapi/v1.json", UriKind.Relative), TestContext.Current.CancellationToken);
        _schemas = document.GetProperty("components").GetProperty("schemas");
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    private string[] Required(string schema) =>
        [.. _schemas.GetProperty(schema).GetProperty("required").EnumerateArray().Select(e => e.GetString()!)];

    [Fact]
    public void SubmitJobRequest_RequiredFields_ExcludeParameters()
    {
        Required("SubmitJobRequest").ShouldBe(["prompt", "provider", "model", "evaluatorMetric"], ignoreOrder: true);
    }

    [Fact]
    public void SubmitJobResponse_RequiredFields_AreJobIdAndStatus()
    {
        Required("SubmitJobResponse").ShouldBe(["jobId", "status"], ignoreOrder: true);
    }

    [Fact]
    public void JobStatus_IsAStringEnumOfTheFourStatuses()
    {
        var values = _schemas.GetProperty("JobStatus").GetProperty("enum").EnumerateArray().Select(e => e.GetString());

        values.ShouldBe(["Queued", "Processing", "Succeeded", "Failed"]);
    }
}
