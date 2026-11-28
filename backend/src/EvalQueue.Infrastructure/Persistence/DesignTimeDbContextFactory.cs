using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace EvalQueue.Infrastructure.Persistence;

/// <summary>
/// Lets `dotnet ef` create the context without starting the API. Generating migrations needs no
/// database; `dotnet ef database update` uses EVALQUEUE_CONNECTION or the local docker-compose default.
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<EvalQueueDbContext>
{
    private const string LocalDefault =
        "Host=localhost;Port=5432;Database=evalqueue;Username=evalqueue;Password=evalqueue";

    public EvalQueueDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("EVALQUEUE_CONNECTION") ?? LocalDefault;
        var options = new DbContextOptionsBuilder<EvalQueueDbContext>();
        DependencyInjection.ConfigureDbContext(options, connectionString);
        return new EvalQueueDbContext(options.Options);
    }
}
