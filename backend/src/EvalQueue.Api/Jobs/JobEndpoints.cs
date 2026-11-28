using System.Diagnostics;
using EvalQueue.Api.Jobs.Contracts;
using EvalQueue.Core.Jobs.Queries;
using EvalQueue.Core.Jobs.Submission;
using Microsoft.AspNetCore.Http.HttpResults;

namespace EvalQueue.Api.Jobs;

/// <summary>
/// HTTP surface for jobs. Endpoints only translate: request -> command/query, service result -> HTTP result.
/// All rules live in the services in EvalQueue.Core.
/// </summary>
internal static class JobEndpoints
{
    public static IEndpointRouteBuilder MapJobEndpoints(this IEndpointRouteBuilder app)
    {
        var jobs = app.MapGroup("/jobs").WithTags("Jobs");

        jobs.MapPost(string.Empty, SubmitJobAsync)
            .WithName("SubmitJob")
            .WithSummary("Submit a prompt for simulated LLM evaluation")
            .WithDescription("Validates and sanitises the request, stores the job and queues it. "
                + "Returns 202 with the job id; follow progress via GET /jobs/{id} or the SignalR hub.")
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);

        jobs.MapGet(string.Empty, ListJobsAsync)
            .WithName("ListJobs")
            .WithSummary("List jobs, newest first, with pagination and an optional status filter");

        jobs.MapGet("/{id:guid}", GetJobAsync)
            .WithName("GetJob")
            .WithSummary("Get one job with its result and attempt history");

        return app;
    }

    internal static async Task<Results<Accepted<SubmitJobResponse>, ValidationProblem>> SubmitJobAsync(
        SubmitJobRequest request,
        IJobSubmissionService submissions,
        CancellationToken cancellationToken)
    {
        var result = await submissions.SubmitAsync(request.ToCommand(), cancellationToken);

        return result switch
        {
            SubmitJobResult.Accepted accepted => TypedResults.Accepted(
                $"/jobs/{accepted.JobId}",
                new SubmitJobResponse(accepted.JobId, accepted.Status)),
            SubmitJobResult.Invalid invalid => TypedResults.ValidationProblem(
                invalid.Errors.ToDictionary(pair => pair.Key, pair => pair.Value)),
            _ => throw new UnreachableException($"Unhandled submission result {result.GetType().Name}."),
        };
    }

    internal static async Task<Results<Ok<PagedResponse<JobSummaryResponse>>, ValidationProblem>> ListJobsAsync(
        IJobQueryService queries,
        CancellationToken cancellationToken,
        string? status = null,
        int? page = null,
        int? pageSize = null)
    {
        var result = await queries.ListAsync(new ListJobsQuery(status, page, pageSize), cancellationToken);

        return result switch
        {
            ListJobsResult.Ok ok => TypedResults.Ok(ok.Page.ToResponse()),
            ListJobsResult.Invalid invalid => TypedResults.ValidationProblem(
                invalid.Errors.ToDictionary(pair => pair.Key, pair => pair.Value)),
            _ => throw new UnreachableException($"Unhandled list result {result.GetType().Name}."),
        };
    }

    internal static async Task<Results<Ok<JobDetailsResponse>, ProblemHttpResult>> GetJobAsync(
        Guid id,
        IJobQueryService queries,
        CancellationToken cancellationToken)
    {
        var job = await queries.GetAsync(id, cancellationToken);

        return job is null
            ? TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Job not found", detail: $"No job has id {id}.")
            : TypedResults.Ok(job.ToDetails());
    }
}
