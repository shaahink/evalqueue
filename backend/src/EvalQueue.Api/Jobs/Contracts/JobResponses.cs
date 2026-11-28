using System.Text.Json;
using System.Text.Json.Nodes;
using EvalQueue.Core.Jobs;
using EvalQueue.Core.Llm;

namespace EvalQueue.Api.Jobs.Contracts;

/// <summary>A job in the GET /jobs list.</summary>
public sealed record JobSummaryResponse(
    Guid Id,
    JobStatus Status,
    string Provider,
    string Model,
    string EvaluatorMetric,
    int AttemptCount,
    int MaxAttempts,
    double? Score,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt);

/// <summary>GET /jobs/{id}: the job, its result and every attempt.</summary>
public sealed record JobDetailsResponse(
    Guid Id,
    JobStatus Status,
    string Provider,
    string Model,
    string EvaluatorMetric,
    int AttemptCount,
    int MaxAttempts,
    double? Score,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    string Prompt,
    JsonObject Parameters,
    IReadOnlyList<string> PromptRiskSignals,
    DateTimeOffset NextAttemptAt,
    string? LastError,
    LlmResponseDto? Response,
    EvaluationDto? Evaluation,
    IReadOnlyList<JobAttemptResponse> Attempts);

public sealed record LlmResponseDto(string Text, int PromptTokens, int CompletionTokens, long LatencyMs);

public sealed record EvaluationDto(string Metric, double Score, JsonObject Details);

public sealed record JobAttemptResponse(
    int AttemptNumber,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    AttemptOutcome Outcome,
    FailureKind? FailureKind,
    string? Error,
    DateTimeOffset? RetryAt);

public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount, int TotalPages);

/// <summary>Entity to contract mapping (manual, no AutoMapper).</summary>
internal static class JobMappings
{
    public static JobSummaryResponse ToSummary(this Job job) => new(
        job.Id, job.Status, LlmProviderNames.ToName(job.Provider), job.Model, job.EvaluatorMetric,
        job.AttemptCount, job.MaxAttempts, job.Evaluation?.Score, job.CreatedAt, job.UpdatedAt, job.CompletedAt);

    public static JobDetailsResponse ToDetails(this Job job) => new(
        job.Id, job.Status, LlmProviderNames.ToName(job.Provider), job.Model, job.EvaluatorMetric,
        job.AttemptCount, job.MaxAttempts, job.Evaluation?.Score, job.CreatedAt, job.UpdatedAt, job.CompletedAt,
        job.Prompt,
        ParseObject(job.ParametersJson),
        job.PromptRiskSignals,
        job.NextAttemptAt,
        job.LastError,
        job.Response is { } r ? new LlmResponseDto(r.Text, r.PromptTokens, r.CompletionTokens, (long)r.Latency.TotalMilliseconds) : null,
        job.Evaluation is { } e ? new EvaluationDto(e.Metric, e.Score, ParseObject(e.DetailsJson)) : null,
        [.. job.Attempts
            .OrderBy(a => a.StartedAt)
            .Select(a => new JobAttemptResponse(a.AttemptNumber, a.StartedAt, a.FinishedAt, a.Outcome, a.FailureKind, a.Error, a.RetryAt))]);

    public static PagedResponse<JobSummaryResponse> ToResponse(this PagedResult<Job> page) =>
        new([.. page.Items.Select(ToSummary)], page.Page, page.PageSize, page.TotalCount, page.TotalPages);

    private static JsonObject ParseObject(string json)
    {
        try
        {
            return JsonNode.Parse(json) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
