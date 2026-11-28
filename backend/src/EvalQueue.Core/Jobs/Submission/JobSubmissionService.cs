using EvalQueue.Core.Prompts;
using EvalQueue.Core.Queue;

namespace EvalQueue.Core.Jobs.Submission;

/// <summary>
/// Use case: submit a job. Sanitise and validate, detect injection signals, create the job, persist
/// it (which is what queues it), then wake a worker. Knows nothing about HTTP.
/// </summary>
public sealed class JobSubmissionService(
    SubmitJobValidator validator,
    IJobRepository repository,
    IJobQueueSignal queueSignal,
    IJobUpdatePublisher updates,
    TimeProvider clock,
    RetryOptions retryOptions,
    SubmissionOptions submissionOptions) : IJobSubmissionService
{
    public async Task<SubmitJobResult> SubmitAsync(SubmitJobCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validation = validator.Validate(command);
        if (!validation.IsValid)
        {
            return new SubmitJobResult.Invalid(validation.Errors);
        }

        var signals = PromptRiskDetector.Detect(validation.Definition.Prompt);
        if (signals.Count > 0 && submissionOptions.RejectSuspectedInjection)
        {
            return new SubmitJobResult.Invalid(new Dictionary<string, string[]>
            {
                ["prompt"] = [$"Prompt was rejected as a suspected prompt injection ({string.Join(", ", signals)})."],
            });
        }

        var definition = validation.Definition with { PromptRiskSignals = signals };
        var job = Job.Submit(definition, retryOptions.MaxAttempts, clock.GetUtcNow());

        await repository.AddAsync(job, cancellationToken).ConfigureAwait(false);
        queueSignal.Notify();
        await updates.PublishAsync(JobUpdate.From(job), CancellationToken.None).ConfigureAwait(false);

        return new SubmitJobResult.Accepted(job.Id, job.Status);
    }
}
