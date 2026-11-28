namespace EvalQueue.Core.Jobs.Submission;

public interface IJobSubmissionService
{
    Task<SubmitJobResult> SubmitAsync(SubmitJobCommand command, CancellationToken cancellationToken);
}
