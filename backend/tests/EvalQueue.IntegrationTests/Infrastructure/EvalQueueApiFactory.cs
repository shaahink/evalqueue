using EvalQueue.Core.Jobs;
using EvalQueue.Core.Queue;
using EvalQueue.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EvalQueue.IntegrationTests.Infrastructure;

/// <summary>
/// Runs the real API in memory against a real PostgreSQL database. The queue worker is off unless
/// <paramref name="workerEnabled"/> is set; then it runs with fast timings so retries finish in milliseconds.
/// </summary>
public sealed class EvalQueueApiFactory(
    string connectionString,
    bool workerEnabled = false,
    Action<IServiceCollection>? configureServices = null,
    IReadOnlyDictionary<string, string?>? settings = null) : WebApplicationFactory<Program>
{
    public const string AngularDevOrigin = "http://localhost:4200";

    public string ConnectionString => connectionString;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:EvalQueue", connectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Cors:AllowedOrigins:0", AngularDevOrigin);

        builder.UseSetting("Worker:Enabled", workerEnabled ? "true" : "false");
        builder.UseSetting("Worker:Concurrency", "2");
        builder.UseSetting("Worker:PollInterval", "00:00:00.050");
        builder.UseSetting("Worker:AttemptTimeout", "00:00:00.500");
        builder.UseSetting("Worker:LeaseDuration", "00:00:02");
        builder.UseSetting("Worker:LeaseRecoveryInterval", "00:00:00.100");
        builder.UseSetting("Worker:ErrorDelay", "00:00:00.100");
        builder.UseSetting("Retry:BaseDelay", "00:00:00.020");
        builder.UseSetting("Retry:MaxDelay", "00:00:00.100");
        builder.UseSetting("Simulator:AllowRequestOverrides", "true");
        builder.UseSetting("Simulator:MinLatency", "00:00:00");
        builder.UseSetting("Simulator:MaxLatency", "00:00:00.010");
        builder.UseSetting("Simulator:TransientFailureRate", "0");
        builder.UseSetting("Simulator:PermanentFailureRate", "0");

        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }

        if (configureServices is not null)
        {
            builder.ConfigureTestServices(configureServices);
        }
    }

    /// <summary>Runs work in its own DI scope (its own DbContext), like one worker or one request.</summary>
    public async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    public Task<T> QueryAsync<T>(Func<EvalQueueDbContext, Task<T>> query) =>
        InScopeAsync(sp => query(sp.GetRequiredService<EvalQueueDbContext>()));

    public Task<Job?> FindJobAsync(Guid id) =>
        QueryAsync(db => db.Jobs.AsNoTracking().Include(j => j.Attempts).SingleOrDefaultAsync(j => j.Id == id));

    public Task<int> CountJobsAsync() => QueryAsync(db => db.Jobs.CountAsync());

    /// <summary>Inserts a job directly (bypassing HTTP) with a chosen submit time.</summary>
    public async Task<Job> AddJobAsync(DateTimeOffset submittedAt, int maxAttempts = 3, string prompt = "Explain leases.")
    {
        var job = Job.Submit(
            new JobDefinition(prompt, LlmProvider.OpenAI, "gpt-5", "{}", "relevance", []), maxAttempts, submittedAt);
        await InScopeAsync(async sp =>
        {
            await sp.GetRequiredService<IJobRepository>().AddAsync(job, CancellationToken.None);
            return true;
        });
        return job;
    }

    /// <summary>Polls the database until the job satisfies the condition (the worker runs in the background).</summary>
    public async Task<Job> WaitForJobAsync(Guid id, Func<Job, bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(20));
        Job? job = null;
        while (DateTime.UtcNow < deadline)
        {
            job = await FindJobAsync(id);
            if (job is not null && condition(job))
            {
                return job;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException(
            $"Job {id} did not reach the expected state. Last seen: {job?.Status} after {job?.AttemptCount} attempts ({job?.LastError}).");
    }

    public static IJobQueue Queue(IServiceProvider services) => services.GetRequiredService<IJobQueue>();
}
