using EvalQueue.Api.Realtime;
using EvalQueue.Core.Evaluation;
using EvalQueue.Core.Jobs;
using EvalQueue.Core.Jobs.Queries;
using EvalQueue.Core.Jobs.Submission;
using EvalQueue.Core.Llm;
using EvalQueue.Core.Llm.Simulation;
using EvalQueue.Core.Queue;
using EvalQueue.Infrastructure;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.Extensions.Options;

namespace EvalQueue.Api.Hosting;

/// <summary>Configuration section "Llm".</summary>
public sealed class LlmOptions
{
    public const string SectionName = "Llm";

    /// <summary>Model allowlist per provider, keyed by API provider name ("openai", "anthropic").</summary>
    public Dictionary<string, string[]> Models { get; init; } = [];
}

/// <summary>Composition root: wires Core services, Infrastructure and options from configuration.</summary>
internal static class ServiceRegistration
{
    public static IServiceCollection AddEvalQueue(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        AddOptions(services);

        // Evaluators: one line per metric. New evaluators plug in here.
        services.AddEvaluator<ConcisenessEvaluator>();
        services.AddEvaluator<RelevanceEvaluator>();
        services.AddSingleton<IEvaluatorRegistry>(sp => new EvaluatorRegistry(sp.GetServices<IEvaluator>()));
        services.AddSingleton<IEvaluatorCatalog>(sp => sp.GetRequiredService<IEvaluatorRegistry>());

        // Submission and reads
        services.AddSingleton<IModelCatalog>(sp => CreateModelCatalog(sp.GetRequiredService<IOptions<LlmOptions>>().Value));
        services.AddSingleton<SubmitJobValidator>();
        services.AddScoped<IJobSubmissionService, JobSubmissionService>();
        services.AddScoped<IJobQueryService, JobQueryService>();

        // Queue worker
        services.AddSingleton(sp => new RetryPolicy(sp.GetRequiredService<RetryOptions>(), Random.Shared));
        services.AddSingleton<JobProcessor>();
        services.AddScoped<JobRunner>();

        // Real-time updates
        services.AddSignalR().AddJsonProtocol(o =>
            o.PayloadSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
        services.AddSingleton<IJobUpdatePublisher, SignalRJobUpdatePublisher>();

        services.AddEvalQueueInfrastructure(sp =>
            sp.GetRequiredService<IConfiguration>().GetConnectionString("EvalQueue")
            ?? throw new InvalidOperationException("Connection string 'EvalQueue' is not configured."));

        services.AddCors();
        services.AddOptions<CorsOptions>().Configure<IConfiguration>((cors, configuration) =>
        {
            var origins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
            cors.AddDefaultPolicy(policy => policy
                .WithOrigins(origins)
                .WithMethods("GET", "POST")
                .WithHeaders("Content-Type", "Accept", "X-Requested-With", "X-SignalR-User-Agent")
                .WithExposedHeaders("Location")
                .AllowCredentials()); // required by the SignalR browser client's negotiate request
        });

        return services;
    }

    /// <summary>Registers an evaluator; its metric becomes valid in POST /jobs.</summary>
    public static IServiceCollection AddEvaluator<TEvaluator>(this IServiceCollection services)
        where TEvaluator : class, IEvaluator =>
        services.AddSingleton<IEvaluator, TEvaluator>();

    private static void AddOptions(IServiceCollection services)
    {
        services.AddOptions<SubmissionOptions>()
            .BindConfiguration(SubmissionOptions.SectionName)
            .Validate(o => o.MaxPromptLength > 0 && o.MaxParametersBytes > 0, "Submission limits must be positive.")
            .ValidateOnStart();
        services.AddOptions<RetryOptions>()
            .BindConfiguration(RetryOptions.SectionName)
            .Validate(o => o.MaxAttempts >= 1, "Retry:MaxAttempts must be at least 1.")
            .Validate(o => o.BaseDelay > TimeSpan.Zero && o.MaxDelay >= o.BaseDelay, "Retry delays are invalid.")
            .ValidateOnStart();
        services.AddOptions<WorkerOptions>()
            .BindConfiguration(WorkerOptions.SectionName)
            .Validate(o => o.IsValid, "Worker options are invalid (LeaseDuration must exceed AttemptTimeout).")
            .ValidateOnStart();
        services.AddOptions<SimulatorOptions>()
            .BindConfiguration(SimulatorOptions.SectionName)
            .Validate(o => o.IsValid, "Simulator options are invalid (rates 0-1, MinLatency <= MaxLatency).")
            .ValidateOnStart();
        services.AddOptions<ConcisenessOptions>().BindConfiguration(ConcisenessOptions.SectionName);
        services.AddOptions<LlmOptions>()
            .BindConfiguration(LlmOptions.SectionName)
            .Validate(o => o.Models.Keys.All(k => LlmProviderNames.TryParse(k, out _)), "Llm:Models has an unknown provider.")
            .ValidateOnStart();
        services.AddOptions<ApiOptions>().BindConfiguration(ApiOptions.SectionName);

        services.AddSingleton(sp => sp.GetRequiredService<IOptions<SubmissionOptions>>().Value);
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<RetryOptions>>().Value);
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<WorkerOptions>>().Value);
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<ConcisenessOptions>>().Value);
    }

    private static ModelCatalog CreateModelCatalog(LlmOptions options)
    {
        var models = new Dictionary<LlmProvider, IReadOnlyCollection<string>>();
        foreach (var (name, ids) in options.Models)
        {
            if (!LlmProviderNames.TryParse(name, out var provider))
            {
                throw new InvalidOperationException($"Llm:Models has an unknown provider '{name}'.");
            }

            models[provider] = ids;
        }

        return new ModelCatalog(models);
    }
}
