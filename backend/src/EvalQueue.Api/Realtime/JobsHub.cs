using EvalQueue.Core.Jobs;
using EvalQueue.Core.Queue;
using Microsoft.AspNetCore.SignalR;

namespace EvalQueue.Api.Realtime;

/// <summary>Payload of the "JobUpdated" event.</summary>
public sealed record JobUpdatedMessage(
    Guid JobId,
    JobStatus Status,
    int AttemptCount,
    int MaxAttempts,
    DateTimeOffset NextAttemptAt,
    string? LastError,
    double? Score,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt);

/// <summary>Methods the server calls on connected clients.</summary>
public interface IJobsClient
{
    Task JobUpdated(JobUpdatedMessage message);
}

/// <summary>
/// Real-time job updates at /hubs/jobs. Every client receives every committed transition
/// (submitted, claimed, retry scheduled, succeeded, dead-lettered, recovered). Clients filter by
/// jobId. Delivery is best-effort: after a reconnect, refresh with GET /jobs.
/// </summary>
public sealed class JobsHub : Hub<IJobsClient>
{
    public const string Path = "/hubs/jobs";
}

/// <summary>Pushes committed job changes to SignalR clients. Never throws (a lost notification must not fail a job).</summary>
internal sealed partial class SignalRJobUpdatePublisher(
    IHubContext<JobsHub, IJobsClient> hub,
    ILogger<SignalRJobUpdatePublisher> logger) : IJobUpdatePublisher
{
    public async Task PublishAsync(JobUpdate update, CancellationToken cancellationToken)
    {
        try
        {
            await hub.Clients.All.JobUpdated(new JobUpdatedMessage(
                update.JobId, update.Status, update.AttemptCount, update.MaxAttempts, update.NextAttemptAt,
                update.LastError, update.Score, update.UpdatedAt, update.CompletedAt));
        }
#pragma warning disable CA1031 // Notifications are best-effort by contract.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogPublishFailed(logger, ex, update.JobId);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not publish the update for job {JobId}.")]
    private static partial void LogPublishFailed(ILogger logger, Exception exception, Guid jobId);
}
