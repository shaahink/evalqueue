namespace EvalQueue.Core.Queue;

/// <summary>
/// In-process wake-up for idle workers so a new job is picked up without waiting for the next poll.
/// Only an optimisation: the database is the queue, so a lost signal just means a later pickup.
/// </summary>
public interface IJobQueueSignal
{
    void Notify();
}
