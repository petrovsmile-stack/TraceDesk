using System.Diagnostics;
using System.Text.Json.Serialization;

namespace TraceDesk.Core;

public enum TimingMode { Off, Basic, Diagnostic }
public enum TimingStage { Proxy, RequestScript, RequestPause, Headers, Body, Map, ResponseScript, ResponsePause, Delay }
public sealed record TimingSpan(TimingStage Stage, long Microseconds);
public sealed record ConnectionTimes(long? DnsUs, long? TcpUs, long? TlsUs, bool AlreadyOpen)
{
    internal static readonly ConnectionTimes Reused = new(null, null, null, true);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ConnectionOffsets? Offsets { get; init; }
}

// Offsets are relative to the beginning of Headers. These intervals are nested
// in that phase and must not be added to the exchange duration.
public sealed record ConnectionOffsets(long? DnsUs, long? TcpUs, long? TlsUs);
public sealed record RequestTimes(long StartUs, long SentUs, long FirstByteUs);
public sealed record ExchangeTimings(TimingSpan[] Phases, bool Diagnostic, ConnectionTimes? Connection)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RequestTimes? Request { get; init; }
}

internal sealed class TimingRecorder(ConnectionDiagnostics? diagnostics)
{
    internal ConnectionDiagnostics? Diagnostics => diagnostics;
    internal ConnectionTimes? Connection { get; set; }
    internal RequestProbe? Probe { get; private set; }
    // Proxy / Headers / Proxy / Body / Proxy is the common path. Hand this
    // array directly to the journal and grow it only for additional stages.
    private TimingSpan[] phases = new TimingSpan[5];
    private int count;
    private TimingStage current = TimingStage.Proxy;
    private long started = Stopwatch.GetTimestamp();

    internal void Switch(TimingStage next)
    {
        if (next == current) return;
        FinishPhase();
        current = next;
        if (next == TimingStage.Headers && diagnostics != null) Probe = new(started);
    }

    private void FinishPhase()
    {
        var now = Stopwatch.GetTimestamp();
        if (count == phases.Length) Array.Resize(ref phases, count * 2);
        phases[count++] = new(current, Stopwatch.GetElapsedTime(started, now).Ticks / 10);
        started = now;
    }

    internal ExchangeTimings Finish()
    {
        FinishPhase();
        var saved = count == phases.Length ? phases : phases[..count];
        return new(saved, diagnostics != null, Connection) { Request = Probe?.Snapshot() };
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
        internal long? DnsStart, TcpStart, TlsStart;
        internal long End;
    }

    private static readonly AsyncLocal<TimingRecorder?> Active = new();
    internal static RequestProbe? CurrentProbe => Active.Value?.Probe;
    private TimingRecorder? Current => Active.Value is { } clock && clock.Diagnostics == this ? clock : null;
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
                o.Name switch
                {
                    Setup or Dns or Tcp => ActivitySamplingResult.PropagationData,
                    Tls => ActivitySamplingResult.AllData,
                    Http when Current != null => ActivitySamplingResult.AllData,
                    _ => ActivitySamplingResult.None
                },
            ActivityStarted = a =>
            {
                if (a.OperationName == Setup)
                    lock (gate) connections[a.TraceId] = new();
                if (a.OperationName == Http && Current?.Probe is { } probe)
                    probe.HttpStart = Stopwatch.GetTimestamp();
                if (a.OperationName is Dns or Tcp or Tls)
                    a.SetCustomProperty("TraceDesk.Start", Stopwatch.GetTimestamp());
            },
            ActivityStopped = Stopped
        };
        ActivitySource.AddActivityListener(listener);
    }

    internal void SetActive(TimingRecorder? clock) => Active.Value = clock;

    private void Stopped(Activity a)
    {
        if (a.OperationName == Http)
        {
            if (Current is not { Probe: { } probe } target) return;
            // The diagnostic pool survives a mode change, but its old activity
            // listener does not. A second request on this stream proves reuse.
            if (probe.Reused)
            {
                target.Connection = ConnectionTimes.Reused;
                return;
            }
            lock (gate)
                foreach (var link in a.Links)
                    if (connections.TryGetValue(link.Context.TraceId, out var c))
                    {
                        long? Offset(long? time) => time is { } t ? probe.Offset(t) : null;
                        target.Connection = c.End <= probe.HttpStart ? ConnectionTimes.Reused
                            : new(c.DnsUs, c.TcpUs, c.TlsUs, false)
                            {
                                Offsets = new(Offset(c.DnsStart), Offset(c.TcpStart), Offset(c.TlsStart))
                            };
                        break;
                    }
            return;
        }

        long end = Stopwatch.GetTimestamp();
        lock (gate)
        {
            if (!connections.TryGetValue(a.TraceId, out var c)) return;
            long start = a.GetCustomProperty("TraceDesk.Start") is long t ? t : end;
            long us = Stopwatch.GetElapsedTime(start, end).Ticks / 10;
            switch (a.OperationName)
            {
                case Dns: c.DnsStart ??= start; c.DnsUs = (c.DnsUs ?? 0) + us; break;
                case Tcp: c.TcpStart ??= start; c.TcpUs = (c.TcpUs ?? 0) + us; break;
                case Tls:
                    c.TlsStart ??= start;
                    // Some .NET 10 builds stop the activity inside StartActivity,
                    // before authentication. Only trust completed handshakes here.
                    if (a.GetTagItem("tls.protocol.version") != null) c.TlsUs = us;
                    break;
                case Setup:
                    c.End = end;
                    if (c.TlsStart is long tls) c.TlsUs ??= Stopwatch.GetElapsedTime(tls, end).Ticks / 10;
                    completed.Enqueue(a.TraceId);
                    if (completed.Count > 2048) connections.Remove(completed.Dequeue());
                    break;
            }
        }
    }

    public void Dispose() => listener.Dispose();
}
