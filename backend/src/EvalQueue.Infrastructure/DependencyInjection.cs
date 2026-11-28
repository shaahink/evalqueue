using EvalQueue.Core.Jobs;
using EvalQueue.Core.Llm;
using EvalQueue.Core.Queue;
using EvalQueue.Infrastructure.Llm;
using EvalQueue.Infrastructure.Persistence;
using EvalQueue.Infrastructure.Queue;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EvalQueue.Infrastructure;

public static class DependencyInjection
{
    /// <param name="services">The service collection.</param>
    /// <param name="connectionString">Resolved when the DbContext is first created, so test hosts can override it.</param>
    public static IServiceCollection AddEvalQueueInfrastructure(
        this IServiceCollection services,
        Func<IServiceProvider, string> connectionString)
    {
        ArgumentNullException.ThrowIfNull(connectionString);

        services.AddDbContext<EvalQueueDbContext>((provider, options) =>
            ConfigureDbContext(options, connectionString(provider)));
        services.AddScoped<IJobRepository, EfJobRepository>();
        services.AddScoped<IJobQueue, PostgresJobQueue>();

        services.AddSingleton<JobQueueSignal>();
        services.AddSingleton<IJobQueueSignal>(provider => provider.GetRequiredService<JobQueueSignal>());
        services.AddSingleton<ILlmClientResolver, SimulatedLlmClientResolver>();

        services.AddOptions<DatabaseOptions>().BindConfiguration(DatabaseOptions.SectionName);
        services.AddHostedService<DatabaseMigrationService>();
        services.AddHostedService<JobWorkerService>();

        return services;
    }

    internal static void ConfigureDbContext(DbContextOptionsBuilder options, string connectionString) =>
        options.UseNpgsql(connectionString).UseSnakeCaseNamingConvention();
}
