using System.Diagnostics;

namespace TraceDesk.Core;

public enum TimingMode { Off, Basic, Diagnostic }
public enum TimingStage { Proxy, RequestScript, RequestPause, Headers, Body, Map, ResponseScript, ResponsePause, Delay }
public sealed record TimingSpan(TimingStage Stage, long Microseconds);
public sealed record ConnectionTimes(long? DnsUs, long? TcpUs, long? TlsUs, bool AlreadyOpen);
public sealed record ExchangeTimings(TimingSpan[] Phases, bool Diagnostic, ConnectionTimes? Connection);

internal sealed class TimingRecorder(ConnectionDiagnostics? diagnostics)
{
    internal ConnectionDiagnostics? Diagnostics => diagnostics;
    internal ConnectionTimes? Connection { get; set; }
    private readonly List<TimingSpan> phases = new(6);
    private TimingStage current = TimingStage.Proxy;
    private long started = Stopwatch.GetTimestamp();

    internal void Switch(TimingStage next)
    {
        if (next == current) return;
        FinishPhase();
        current = next;
    }

    private void FinishPhase()
    {
        var now = Stopwatch.GetTimestamp();
        phases.Add(new(current, Stopwatch.GetElapsedTime(started, now).Ticks / 10));
        started = now;
    }

    internal ExchangeTimings Finish()
    {
        FinishPhase();
        return new(phases.ToArray(), diagnostics != null, Connection);
    }
}

// Connection setup has its own trace. The outbound request links to the connection
// it actually used, including when concurrent requests race for pooled connections.
internal sealed class ConnectionDiagnostics : IDisposable
{
    private const string Setup = "Experimental.System.Net.Http.Connections.ConnectionSetup";
    private const string Http = "System.Net.Http.HttpRequestOut";
    private const string Dns = "Experimental.System.Net.NameResolution.DnsLookup";
    private const string Tcp = "Experimental.System.Net.Sockets.Connect";
    private const string Tls = "Experimental.System.Net.Security.TlsHandshake";
    private sealed class Connection
    {
        internal long? DnsUs, TcpUs, TlsUs;
        internal DateTime End;
    }

    private readonly AsyncLocal<TimingRecorder?> active = new();
    private readonly object gate = new();
    private readonly Dictionary<ActivityTraceId, Connection> connections = new();
    private readonly Queue<ActivityTraceId> completed = new();
    private readonly ActivityListener listener;

    internal ConnectionDiagnostics()
    {
        listener = new()
        {
            ShouldListenTo = s => s.Name is "System.Net.Http" or "Experimental.System.Net.Http.Connections"
                or "Experimental.System.Net.NameResolution" or "Experimental.System.Net.Sockets" or "Experimental.System.Net.Security",
            Sample = (ref ActivityCreationOptions<ActivityContext> o) =>
                (o.Name is Setup or Dns or Tcp or Tls || (o.Name == Http && active.Value != null))
                    ? ActivitySamplingResult.AllData : ActivitySamplingResult.None,
            ActivityStarted = a =>
            {
                if (a.OperationName == Setup)
                    lock (gate) connections[a.TraceId] = new();
            },
            ActivityStopped = Stopped
        };
        ActivitySource.AddActivityListener(listener);
    }

    internal void SetActive(TimingRecorder? clock) => active.Value = clock;

    private void Stopped(Activity a)
    {
        if (a.OperationName == Http)
        {
            if (active.Value is not { } target) return;
            lock (gate)
                foreach (var link in a.Links)
                    if (connections.TryGetValue(link.Context.TraceId, out var c))
                    {
                        target.Connection = c.End <= a.StartTimeUtc ? new(null, null, null, true)
                            : new(c.DnsUs, c.TcpUs, c.TlsUs, false);
                        break;
                    }
            return;
        }

        lock (gate)
        {
            if (!connections.TryGetValue(a.TraceId, out var c)) return;
            long us = a.Duration.Ticks / 10;
            switch (a.OperationName)
            {
                case Dns: c.DnsUs = (c.DnsUs ?? 0) + us; break;
                case Tcp: c.TcpUs = (c.TcpUs ?? 0) + us; break;
                case Tls: c.TlsUs = (c.TlsUs ?? 0) + us; break;
                case Setup:
                    c.End = a.StartTimeUtc + a.Duration;
                    completed.Enqueue(a.TraceId);
                    if (completed.Count > 2048) connections.Remove(completed.Dequeue());
                    break;
            }
        }
    }

    public void Dispose() => listener.Dispose();
}
