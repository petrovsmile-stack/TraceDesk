using System.Threading.Channels;

namespace TraceDesk.Core;

internal sealed class JournalWriteQueue
{
    internal const int PendingRowLimit = 128;
    internal const long PendingBodyLimit = 16L * TraceSession.BodyLimit;

    internal readonly record struct SocketEvent(long Id, SocketMessage Message);
    internal readonly record struct Write(Exchange? Row, long BodyBytes, TaskCompletionSource? Barrier = null, SocketEvent? Event = null);

    private readonly Channel<Write> ready = Channel.CreateUnbounded<Write>(new() { SingleReader = true });
    private readonly Queue<(Write Write, TaskCompletionSource Admitted)> waiting = new();
    private readonly object gate = new();
    private int pendingRows;
    private long pendingBodyBytes;
    private bool closed;

    internal ChannelReader<Write> Reader => ready.Reader;

    internal ValueTask EnqueueAsync(Exchange row)
    {
        var requestBody = row.Request.Body;
        var incomingBody = row.IncomingRequest?.Body;
        long bytes = requestBody.LongLength + row.Response.Body.LongLength;
        if (incomingBody != null && !ReferenceEquals(incomingBody, requestBody)) bytes += incomingBody.LongLength;
        return EnqueueAsync(new Write(row, bytes));
    }

    internal ValueTask EnqueueBarrierAsync(TaskCompletionSource barrier) => EnqueueAsync(new Write(null, 0, barrier));

    internal ValueTask EnqueueAsync(long id, SocketMessage message) =>
        EnqueueAsync(new Write(null, message.Cost, Event: new SocketEvent(id, message)));

    private ValueTask EnqueueAsync(Write write)
    {
        lock (gate)
        {
            if (closed) throw new ChannelClosedException();
            if (waiting.Count == 0 && Fits(write))
            {
                Admit(write);
                return ValueTask.CompletedTask;
            }
            var admitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            waiting.Enqueue((write, admitted));
            return new ValueTask(admitted.Task);
        }
    }

    private bool Fits(Write write) => write.Barrier != null || pendingRows == 0 ||
        (pendingRows < PendingRowLimit && write.BodyBytes <= PendingBodyLimit - pendingBodyBytes);

    private void Admit(Write write)
    {
        if (write.Barrier == null)
        {
            pendingRows++;
            pendingBodyBytes += write.BodyBytes;
        }
        ready.Writer.TryWrite(write);
    }

    internal void Release(int count, long bytes)
    {
        if (count == 0) return;
        lock (gate)
        {
            pendingRows -= count;
            pendingBodyBytes -= bytes;
            // Admit in arrival order so a flush cannot pass an exchange waiting for space.
            while (waiting.TryPeek(out var next) && Fits(next.Write))
            {
                waiting.Dequeue();
                Admit(next.Write);
                next.Admitted.SetResult();
            }
        }
    }

    internal void Complete()
    {
        lock (gate)
        {
            closed = true;
            ready.Writer.TryComplete();
            while (waiting.TryDequeue(out var next)) next.Admitted.SetException(new ChannelClosedException());
        }
    }
}
