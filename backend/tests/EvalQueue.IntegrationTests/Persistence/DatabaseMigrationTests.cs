using EvalQueue.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EvalQueue.IntegrationTests.Persistence;

public sealed class DatabaseMigrationTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly EvalQueueApiFactory _factory = new(postgres.NewDatabaseConnectionString());

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    [Fact]
    public async Task Startup_EmptyDatabase_AppliesAllMigrations()
    {
        using var client = _factory.CreateClient(); // starts the host, which migrates

        var (pending, applied, all) = await _factory.QueryAsync(async db => (
            (await db.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken)).ToList(),
            (await db.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken)).ToList(),
            db.Database.GetMigrations().ToList()));

        all.ShouldNotBeEmpty();
        pending.ShouldBeEmpty();
        applied.ShouldBe(all);
    }

    [Theory]
    [InlineData("jobs")]
    [InlineData("job_attempts")]
    public async Task Startup_EmptyDatabase_CreatesTable(string table)
    {
        using var client = _factory.CreateClient();

        var exists = await _factory.QueryAsync(db => db.Database
            .SqlQuery<bool>($"SELECT to_regclass({table}) IS NOT NULL AS \"Value\"")
            .SingleAsync(TestContext.Current.CancellationToken));

        exists.ShouldBeTrue();
    }
}
