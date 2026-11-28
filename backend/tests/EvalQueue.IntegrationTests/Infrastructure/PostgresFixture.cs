using EvalQueue.IntegrationTests.Infrastructure;
using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(PostgresFixture))]

namespace EvalQueue.IntegrationTests.Infrastructure;

/// <summary>
/// One PostgreSQL container for the whole test run. Each test class gets its own database
/// (created by the migrations on startup), so classes can run in parallel without interfering.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:18-alpine").Build();

    /// <summary>A connection string for a database that does not exist yet.</summary>
    public string NewDatabaseConnectionString() => ConnectionStringFor($"evalqueue_test_{Guid.NewGuid():N}");

    public string ConnectionStringFor(string databaseName) =>
        new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = databaseName }.ConnectionString;

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}
