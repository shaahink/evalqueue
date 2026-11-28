using System.Threading.Channels;
using EvalQueue.Core.Queue;

namespace EvalQueue.Infrastructure.Queue;

/// <summary>
/// Wake-up signal for idle workers. Capacity 1 with DropWrite: many submits while workers are busy
/// collapse into a single pending wake-up. The worker (next phase) reads <see cref="Reader"/>.
/// </summary>
public sealed class JobQueueSignal : IJobQueueSignal
{
    private readonly Channel<bool> _channel = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public ChannelReader<bool> Reader => _channel.Reader;

    public void Notify() => _channel.Writer.TryWrite(true);
}
