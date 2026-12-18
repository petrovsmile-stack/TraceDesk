using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace TraceDesk.Core;

internal sealed class RequestProbe(long origin)
{
    internal long HttpStart;
    internal bool Reused;
    internal long Offset(long timestamp) => Stopwatch.GetElapsedTime(origin, timestamp).Ticks / 10;
    internal long Start = -1, Sent = -1, FirstByte = -1;
    internal long ElapsedUs() => Stopwatch.GetElapsedTime(origin).Ticks / 10;

    internal RequestTimes? Snapshot() =>
        Start >= 0 && Sent >= Start && FirstByte >= Sent ? new(Start, Sent, FirstByte) : null;
}

// Upstream is strictly HTTP/1.1, with one outstanding request per connection.
// Measure plaintext writes (including the body) and the first non-empty read.
// A pooled connection may start its read before the next request is assigned,
// so associate the probe on write and consume it on read completion.
internal sealed class HttpTimingStream(Stream inner) : Stream
{
    private RequestProbe? pending;
    private RequestProbe? previous;

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
    {
        var probe = ConnectionDiagnostics.CurrentProbe;
        if (probe == null || buffer.IsEmpty) return inner.WriteAsync(buffer, token);
        if (pending != probe)
        {
            probe.Reused = previous != null && previous != probe;
            previous = probe;
            probe.Start = probe.ElapsedUs();
            probe.Sent = probe.FirstByte = -1;
            Volatile.Write(ref pending, probe);
        }
        return SendAsync(probe, buffer, token);
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private async ValueTask SendAsync(RequestProbe probe, ReadOnlyMemory<byte> buffer, CancellationToken token)
    {
        await inner.WriteAsync(buffer, token).ConfigureAwait(false);
        probe.Sent = probe.ElapsedUs();
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        var read = inner.ReadAsync(buffer, token);
        if (buffer.IsEmpty || read.IsCompletedSuccessfully && Volatile.Read(ref pending) == null)
            return read;
        return ObserveReadAsync(read);
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> ObserveReadAsync(ValueTask<int> operation)
    {
        int read = await operation.ConfigureAwait(false);
        if (read > 0 && Volatile.Read(ref pending) != null &&
            Interlocked.Exchange(ref pending, null) is { } probe)
            probe.FirstByte = probe.ElapsedUs();
        return read;
    }

    public override bool CanRead => inner.CanRead;
    public override bool CanWrite => inner.CanWrite;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
    public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken token) => inner.FlushAsync(token);
    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }
}
