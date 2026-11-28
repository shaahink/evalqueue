using System.Globalization;
using EvalQueue.Core.Evaluation;
using EvalQueue.Core.Jobs;
using EvalQueue.Core.Llm;

namespace EvalQueue.Core.Queue;

/// <summary>
/// Runs one claimed attempt: the simulated LLM call, then the evaluation, all under the
/// per-attempt timeout. Classifies every way it can end:
/// <list type="bullet">
/// <item>shutdown requested -> <see cref="ProcessingResult.Cancelled"/> (job is released)</item>
/// <item>LLM error -> its own <see cref="FailureKind"/></item>
/// <item>attempt timeout, or any unexpected exception -> Transient (retry)</item>
/// <item>unknown metric, or the evaluator throws -> Permanent (it would fail the same way again)</item>
/// </list>
/// </summary>
public sealed class JobProcessor(
    ILlmClientResolver llmClients,
    IEvaluatorRegistry evaluators,
    TimeProvider clock,
    WorkerOptions options)
{
    public async Task<ProcessingResult> ProcessAsync(Job job, CancellationToken stoppingToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Status != JobStatus.Processing)
        {
            throw new ArgumentException($"Job {job.Id} must be claimed (Processing) to be processed, but is {job.Status}.", nameof(job));
        }

        if (stoppingToken.IsCancellationRequested)
        {
            return new ProcessingResult.Cancelled();
        }

        if (!evaluators.TryGet(job.EvaluatorMetric, out var evaluator))
        {
            return new ProcessingResult.Failed(FailureKind.Permanent, $"No evaluator is registered for metric '{job.EvaluatorMetric}'.");
        }

        using var timeout = new CancellationTokenSource(options.AttemptTimeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeout.Token);

        LlmResponse response;
        try
        {
            var request = new LlmRequest(job.Provider, job.Model, job.Prompt, job.ParametersJson, job.AttemptCount);
            response = await llmClients.ForProvider(job.Provider).CompleteAsync(request, linked.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (Classify(ex, timeout, stoppingToken) is { } result)
        {
            return result;
        }

        try
        {
            var context = new EvaluationContext(job.Prompt, response.Text, job.ParametersJson);
            var evaluation = await evaluator.EvaluateAsync(context, linked.Token).ConfigureAwait(false);
            return new ProcessingResult.Succeeded(response, evaluation);
        }
        catch (OperationCanceledException ex)
            when (stoppingToken.IsCancellationRequested || timeout.IsCancellationRequested)
        {
            return Classify(ex, timeout, stoppingToken);
        }
#pragma warning disable CA1031 // An evaluator bug must fail the job, never the worker.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return new ProcessingResult.Failed(
                FailureKind.Permanent, $"Evaluator '{job.EvaluatorMetric}' failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private ProcessingResult Classify(Exception exception, CancellationTokenSource timeout, CancellationToken stoppingToken)
    {
        if (stoppingToken.IsCancellationRequested)
        {
            return new ProcessingResult.Cancelled();
        }

        if (timeout.IsCancellationRequested)
        {
            var seconds = options.AttemptTimeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
            return new ProcessingResult.Failed(FailureKind.Transient, $"Attempt timed out after {seconds}s.");
        }

        return exception switch
        {
            LlmCallException llm => new ProcessingResult.Failed(llm.Kind, llm.Message),
            _ => new ProcessingResult.Failed(
                FailureKind.Transient, $"Unexpected error calling the LLM: {exception.GetType().Name}: {exception.Message}"),
        };
    }
}
