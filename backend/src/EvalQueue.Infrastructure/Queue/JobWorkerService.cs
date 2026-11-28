using EvalQueue.Core.Queue;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EvalQueue.Infrastructure.Queue;

/// <summary>
/// Hosts the queue workers: <see cref="WorkerOptions.Concurrency"/> loops that each run
/// <see cref="JobRunner.RunNextAsync"/> (one DI scope, so one DbContext, per job), plus one lease
/// recovery loop that runs at startup and then on an interval. An idle loop waits for the submit
/// signal or the poll interval, whichever comes first. A loop never dies on an error: it logs,
/// waits <see cref="WorkerOptions.ErrorDelay"/> and carries on; the job itself is protected by its lease.
/// </summary>
internal sealed partial class JobWorkerService(
    IServiceScopeFactory scopeFactory,
    JobQueueSignal signal,
    IOptions<WorkerOptions> options,
    TimeProvider clock,
    ILogger<JobWorkerService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            LogDisabled(logger);
            return;
        }

        LogStarting(logger, settings.Concurrency);
        var loops = Enumerable.Range(1, settings.Concurrency)
            .Select(id => Task.Run(() => WorkLoopAsync(id, settings, stoppingToken), CancellationToken.None))
            .Append(Task.Run(() => RecoveryLoopAsync(settings, stoppingToken), CancellationToken.None));
        await Task.WhenAll(loops).ConfigureAwait(false);
    }

    private async Task WorkLoopAsync(int loopId, WorkerOptions settings, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                RunOutcome outcome;
                await using (var scope = scopeFactory.CreateAsyncScope())
                {
                    outcome = await scope.ServiceProvider.GetRequiredService<JobRunner>()
                        .RunNextAsync(stoppingToken).ConfigureAwait(false);
                }

                if (outcome == RunOutcome.LeaseLost)
                {
                    LogLeaseLost(logger, loopId);
                }

                if (outcome == RunOutcome.Idle)
                {
                    await WaitForWorkAsync(settings.PollInterval, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // The loop must survive any error (e.g. database down); the lease protects the job.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogLoopError(logger, ex, loopId);
                await DelayAsync(settings.ErrorDelay, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task RecoveryLoopAsync(WorkerOptions settings, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var recovered = await scope.ServiceProvider.GetRequiredService<JobRunner>()
                    .RecoverExpiredLeasesAsync(stoppingToken).ConfigureAwait(false);
                if (recovered > 0)
                {
                    LogRecovered(logger, recovered);
                    signal.Notify();
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogRecoveryError(logger, ex);
            }

            await DelayAsync(settings.LeaseRecoveryInterval, stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task WaitForWorkAsync(TimeSpan pollInterval, CancellationToken stoppingToken)
    {
        using var timeout = new CancellationTokenSource(pollInterval, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeout.Token);
        try
        {
            if (await signal.Reader.WaitToReadAsync(linked.Token).ConfigureAwait(false))
            {
                signal.Reader.TryRead(out _);
            }
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            // Poll interval elapsed: look for due work (e.g. retries whose backoff has passed).
        }
    }

    private async Task DelayAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(delay, clock, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Queue worker disabled (Worker:Enabled = false).")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Queue worker starting with {Concurrency} loop(s).")]
    private static partial void LogStarting(ILogger logger, int concurrency);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Worker loop {LoopId}: lease lost before the result was saved; the result was discarded.")]
    private static partial void LogLeaseLost(ILogger logger, int loopId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Worker loop {LoopId} failed; retrying after the error delay.")]
    private static partial void LogLoopError(ILogger logger, Exception exception, int loopId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recovered {Count} job(s) whose worker lease expired.")]
    private static partial void LogRecovered(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Lease recovery failed; will try again.")]
    private static partial void LogRecoveryError(ILogger logger, Exception exception);
}
