using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace TraceDesk.Core;

public sealed class TraceSession : IAsyncDisposable
{
    private readonly object gate = new();
    private readonly LinkedList<Exchange> rows = new();
    private readonly Dictionary<long,LinkedListNode<Exchange>> byId = [];
    private readonly Dictionary<long,Exchange?> pendingChanges = [];
    private bool refreshIndex = true;
    private readonly DiskJournal journal;
    private readonly object mutation = new();
    private static readonly System.Diagnostics.Metrics.Meter Metrics = new("TraceDesk.Journal");
    private static readonly System.Diagnostics.Metrics.Histogram<double> QueueWait =
        Metrics.CreateHistogram<double>("tracedesk.journal.enqueue.duration", "ms");
    private static readonly System.Diagnostics.Metrics.Histogram<double> CommitTime =
        Metrics.CreateHistogram<double>("tracedesk.journal.batch.duration", "ms");
    private readonly JournalWriteQueue writes = new();
    [ThreadStatic] private static TraceSession? dispatching;
    private readonly Task writer;
    public Task IndexReady { get; }

    public JournalLimits JournalLimits => journal.Limits;
    public string JournalPath => journal.Path;
    public (long UsedBytes, long DiskBytes, int LimitMegabytes) ReadJournalStorage() => journal.ReadStorage();
    public event Action<string>? JournalWriteFailed;
    private long sequence;
    private readonly string hostsFile;
    private readonly HashSet<string> hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ProxyTransport transport;
    private CancellationTokenSource? lifetime;
    public bool Running => lifetime is { IsCancellationRequested: false };
    public int Port => transport.Port;
    public IPAddress? NetworkAddress => transport.NetworkAddress;
    private sealed record TimingSettings(TimingMode Mode, ConnectionDiagnostics? Diagnostics);
    private volatile TimingSettings timingSettings = new(TimingMode.Basic, null);
    public TimingMode Timings
    {
        get => timingSettings.Mode;
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            lock (gate)
            {
                var old = timingSettings;
                if (old.Mode == value) return;
                timingSettings = new(value, value == TimingMode.Diagnostic ? new ConnectionDiagnostics() : null);
                old.Diagnostics?.Dispose();
            }
        }
    }
    public HashSet<string> InspectHosts { get { lock (gate) return new(hosts, hosts.Comparer); } }
    public RuleEngine Rules { get; }
    public Certificates Certificates { get; }
    public WindowsProxy SystemProxy { get; }
    public event Action<Exchange>? Recorded;
    internal readonly record struct PhoneProbe(long Id, string ClientAddress, int Status, bool QueuedForJournal);
    internal event Action<PhoneProbe>? PhoneProbeCompleted;
    internal long LastExchangeId => Interlocked.Read(ref sequence);

    public TraceSession(string dataDir, IUserProxySettings? systemSettings = null, string? systemDirectory = null, bool backgroundIndex = false)
    {
        Directory.CreateDirectory(dataDir);
        hostsFile = Path.Combine(dataDir, "https-hosts.json");
        if (File.Exists(hostsFile))
        {
            var stored = JsonSerializer.Deserialize<string[]>(File.ReadAllText(hostsFile)) ?? [];
            hosts.UnionWith(stored.Select(NormalizeInspectHost));
        }
        journal = new DiskJournal(systemDirectory ?? dataDir);
        try
        {
            Rules = new(dataDir);
            Certificates = new(systemDirectory ?? dataDir);
            SystemProxy = new(systemDirectory ?? dataDir, systemSettings);
            transport = new(Certificates, host => { lock (gate) return hosts.Contains(host) && Certificates.IsReady && IncludeInJournal?.Invoke(host)!=false; },
                async (request, ct) => (await Process(request, null, ct).ConfigureAwait(false)).Wire,
                (host, port, origin) =>
                {
                    var stamp = BeginExchange();
                    return elapsed => Store(new Packet { Method = "CONNECT", Url = new UriBuilder("https",host,port).Uri.AbsoluteUri, ClientApplication = origin.Application, DeviceId = origin.DeviceId },
                        new Packet { Status = 200 }, null, stamp, elapsed, "TLS-туннель", true);
                });
            transport.ClientTlsFailed += RecordClientTlsFailure;
            transport.SocketOpened += RecordSocket;
            transport.RecordsHost = host => IncludeInJournal?.Invoke(host) != false;
            sequence = journal.LastId;
            void ReadIndex()
            {
                try
                {
                    var stored = journal.ReadIndex();
                    lock (gate)
                        foreach (var entry in stored) byId.Add(entry.Id, rows.AddLast(entry));
                }
                catch (Exception ex) when (backgroundIndex)
                {
                    AppDiagnostics.Error("Не удалось загрузить индекс журнала трафика", ex);
                    throw;
                }
            }
            if (backgroundIndex) IndexReady = Task.Run(ReadIndex);
            else { ReadIndex(); IndexReady = Task.CompletedTask; }
            writer = Task.Run(WriteJournalAsync);
        }
        catch { journal.Dispose(); throw; }
    }

    internal Func<SocketMessage, ValueTask> RecordSocket(Packet request, Packet response, long elapsed)
    {
        var row = Store(request, response, null, BeginExchange(), elapsed, "WebSocket", socket: new(SocketConnectionState.Open));
        long id = row.Id;
        var socket = row.Socket!;
        return message =>
        {
            if (message.Kind == "disconnect") socket.Close();
            return writes.EnqueueAsync(id, message);
        };
    }

    private void RecordClientTlsFailure(Uri peer, ClientOrigin origin, DateTimeOffset started, long duration, ClientTlsStage stage, string error)
    {
        if (IncludeInJournal?.Invoke(peer.Host) == false) return;
        StoreNow(new Exchange
        {
            Id = BeginExchange().Id, Started = started, DurationMs = duration, ClientApplication = origin.Application, DeviceId = origin.DeviceId,
            Request = new Packet { Url = peer.AbsoluteUri, Method = "", HttpVersion = "" },
            Response = new Packet { Method = "", HttpVersion = "" }, TlsStage = stage, TlsError = error,
            Note = stage == ClientTlsStage.Handshake ? "Ошибка TLS · Клиент → TraceDesk" : "TLS закрыт до HTTP · Клиент → TraceDesk"
        });
    }

    public void SetInspectHost(string host, bool enabled)
    {
        host = NormalizeInspectHost(host);
        lock (gate)
        {
            var updated = new HashSet<string>(hosts, hosts.Comparer);
            bool changed = enabled ? updated.Add(host) : updated.Remove(host);
            if (!changed) return;
            SaveInspectHosts(updated);
        }
        transport.RefreshHostPolicy();
    }

    public void SetInspectHosts(IEnumerable<string> names)
    {
        var updated = new HashSet<string>(names.Select(NormalizeInspectHost), StringComparer.OrdinalIgnoreCase);
        lock (gate)
        {
            if (hosts.SetEquals(updated)) return;
            SaveInspectHosts(updated);
        }
        transport.RefreshHostPolicy();
    }

    internal static string NormalizeInspectHost(string value)
    {
        string host = value.Trim().Trim('[', ']');
        return Uri.CheckHostName(host) switch
        {
            UriHostNameType.Dns => new IdnMapping().GetAscii(host).ToLowerInvariant(),
            UriHostNameType.IPv4 or UriHostNameType.IPv6 => IPAddress.Parse(host).ToString(),
            _ => throw new ArgumentException("Укажите точное имя хоста или IP-адрес без порта и пути.")
        };
    }

    private void SaveInspectHosts(HashSet<string> updated)
    {
        var temp = hostsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(updated.Order(StringComparer.OrdinalIgnoreCase)));
            File.Move(temp, hostsFile, true);
        }
        finally { File.Delete(temp); }
        hosts.Clear();
        hosts.UnionWith(updated);
    }

    public void UnlockCertificates(ReadOnlySpan<char> password)
    {
        Certificates.Unlock(password);
        transport.RefreshHostPolicy();
    }

    public void Start(int port = 8888) => Start(port, null);

    public void Start(int port, IPAddress? networkAddress)
    {
        if (lifetime != null) throw new InvalidOperationException("Захват уже запущен.");
        transport.Start(port, networkAddress);
        lifetime = new();
    }

    public async Task StopAsync()
    {
        var current = lifetime;
        if (current == null) return;
        current.Cancel();
        try { await transport.StopAsync().ConfigureAwait(false); await FlushJournalAsync().ConfigureAwait(false); }
        finally
        {
            lifetime = null;
            current.Dispose();
            if (SystemProxy.EnabledThisRun) SystemProxy.Restore();
        }
    }

    public async Task<Exchange> SendAsync(Packet request, long? parentId = null, CancellationToken token = default,
        bool followRedirects = true)
    {
        var current = lifetime ?? throw new InvalidOperationException("Сначала включите захват.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(current.Token, token);
        var next = request.Clone();
        for (int hop = 0; ; hop++)
        {
            next.ValidateDestination = request.ValidateDestination;
            next.ClientApplication = "TraceDesk";
            next.DeviceId = ClientOrigin.Local;
            var (response, row) = await Process(next, parentId, stop.Token).ConfigureAwait(false);
            if (!followRedirects) return row;
            var location = response.Headers.FirstOrDefault(h => h.Name.Equals("Location", StringComparison.OrdinalIgnoreCase))?.Value;
            if (response.Status is not (301 or 302 or 303 or 307 or 308) || location == null) return row;
            if (hop >= 10) throw new HttpRequestException("Превышен лимит перенаправлений.");
            var dest = new Uri(new Uri(next.Url), location);
            if (dest.Scheme is not ("http" or "https") || dest.UserInfo.Length != 0)
                throw new HttpRequestException("Недопустимый адрес перенаправления.");
            var redirect = next.Clone();
            if (!CaptureTools.SameOrigin(next.Url, dest.AbsoluteUri))
                redirect.Headers.RemoveAll(h => CaptureTools.IsCredential(h.Name));
            redirect.Headers.RemoveAll(h => h.Name.Equals("Host", StringComparison.OrdinalIgnoreCase));
            redirect.Url = dest.AbsoluteUri;
            if ((response.Status == 303 && redirect.Method != "HEAD") ||
                (response.Status is 301 or 302 && redirect.Method == "POST"))
            {
                redirect.Method = "GET";
                redirect.Body = [];
                redirect.Headers.RemoveAll(h => h.Name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase));
            }
            parentId ??= row.Id;
            next = redirect;
        }
    }

    private async Task<(Packet Wire, Exchange Row)> Process(Packet request, long? parent, CancellationToken token)
    {
        var start = BeginExchange();
        var elapsed = Stopwatch.StartNew();
        var notes = new List<string>();
        var phoneProbe = PhoneProbeCompleted;
        string? probeAddress = null;
        Packet response;
        try
        {
            var url = new Uri(request.Url);
            if (phoneProbe != null && request.Method == "GET" && IsSampleOrigin(url) && url.AbsolutePath == SamplePath &&
                IPAddress.TryParse(request.DeviceId, out var peer) && !IPAddress.IsLoopback(peer))
                probeAddress = request.DeviceId;
            bool capture = IncludeInJournal?.Invoke(url.Host) != false;
            // Snapshot once for both sides. Excluded proxy traffic bypasses journal admission,
            // so it must not allocate larger previews when the user raises the capture limit.
            request.JournalBodyLimit = !capture && request.DeliverStream != null
                ? JournalLimits.Default.BodyLimitBytes : JournalLimits.BodyLimitBytes;
            var timing = timingSettings;
            if (capture && timing.Mode != TimingMode.Off) request.Clock = new(timing.Diagnostics);
            request.StreamAllowed = !capture;
            response = PhoneCertificatePage.TryServe(url, request.Method, Certificates)
                ?? (capture ? await Rules.ProcessAsync(request, ForwardAsync, notes.Add, token).ConfigureAwait(false)
                    : await ForwardAsync(request, token).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var cancelled = ex is OperationCanceledException;
            notes.Add(ex.Message);
            int status = ex switch
            {
                OperationCanceledException => 499,
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.GatewayTimeout } => 504,
                _ => 502
            };
            response = new Packet { Status = status, Text = ex.Message,
                Headers = [new("Content-Type", "text/plain; charset=utf-8")] };
            if (cancelled)
            {
                Store(request, response, parent, start, elapsed.ElapsedMilliseconds, string.Join(" · ", notes));
                throw;
            }
        }
        if (response.TransferError is { } error) notes.Add($"Передача прервана: {error}");
        response.Url = request.Url;
        if (request.AdmitCapture != null) await request.AdmitCapture(token).ConfigureAwait(false);
        var row = Capture(request, response, parent, start, elapsed.ElapsedMilliseconds, string.Join(" · ", notes), false, null);
        bool queuedForJournal = IncludeInJournal?.Invoke(row.Host) != false;
        if (queuedForJournal)
        {
            if (request.DeliverStream != null)
            {
                long time = Stopwatch.GetTimestamp();
                await writes.EnqueueAsync(row).ConfigureAwait(false);
                QueueWait.Record(Stopwatch.GetElapsedTime(time).TotalMilliseconds);
            }
            else row = StoreNow(row);
        }
        if (probeAddress != null)
            phoneProbe?.Invoke(new(row.Id, probeAddress, response.Status, queuedForJournal));
        return (response,row);
    }

    private const string SamplePath = "/items";
    public const string SampleUrl = "http://tracedesk.test" + SamplePath;
    public const string PhoneCertificateUrl = "http://tracedesk.test" + PhoneCertificatePage.Path;

    internal static bool IsSampleOrigin(Uri url) =>
        url.Scheme == Uri.UriSchemeHttp && url.IsDefaultPort && url.Host == "tracedesk.test";

    private Task<Packet> ForwardAsync(Packet request, CancellationToken token)
    {
        var url = new Uri(request.Url);
        request.ValidateDestination?.Invoke(url);
        if (!IsSampleOrigin(url))
            return transport.ForwardAsync(request, token);

        // A reserved local origin keeps the connectivity check and subsequent replays independent of a fixture or DNS.
        bool found = request.Method == "GET" && url.AbsolutePath == SamplePath;
        return Task.FromResult(new Packet
        {
            Status = found ? 200 : 404,
            Headers = [new("Content-Type", "application/json; charset=utf-8"), new("Cache-Control", "no-store")],
            Text = found ? """{"items":[{"id":1,"status":"ok"},{"id":2,"status":"error"}]}""" : """{"error":"not found"}"""
        });
    }

    private (long Id, DateTimeOffset Started) BeginExchange()
    {
        return (Interlocked.Increment(ref sequence), DateTimeOffset.Now);
    }

    private Exchange Capture(Packet request, Packet response, long? parent, (long Id, DateTimeOffset Started) start, long ms, string note, bool tunnel, SocketHistory? socket,
        long? requestBytes = null, long? responseBytes = null, string? importedFileName = null,
        JournalResourceType? resourceType = null)
    {
        var timings = request.Clock?.Finish();
        int bodyLimit = request.JournalBodyLimit ?? JournalLimits.BodyLimitBytes;
        var saved = request.Copy(bodyLimit);
        var incoming = request.Incoming;
        if (incoming != null)
            incoming = incoming with { Body = ReferenceEquals(incoming.Body, request.Body) ||
                incoming.Body.AsSpan(0, Math.Min(bodyLimit, incoming.Body.Length)).SequenceEqual(saved.Body) ? saved.Body :
                incoming.Body.AsSpan(0, Math.Min(bodyLimit, incoming.Body.Length)).ToArray() };
        // Streamed responses already contain only the journal copy, owned by this exchange.
        var savedResponse = request.DeliverStream != null && response.DeliveredBytes.HasValue ? response : response.Copy(bodyLimit);
        return new Exchange { Id = start.Id, ParentId = parent, Started = start.Started,
            Timings = timings,
            ImportedFileName = importedFileName,
            StoredResourceType = resourceType,
            DeviceId = request.DeviceId, ClientApplication = request.ClientApplication, DurationMs = ms, RequestBytes = requestBytes ?? request.Body.LongLength, ResponseBytes = responseBytes ?? response.DeliveredBytes ?? response.Body.LongLength,
            Request = saved, IncomingRequest = incoming, Response = savedResponse, IsTunnel = tunnel, Note = note, Socket = socket };
    }
    private Exchange Store(Packet request, Packet response, long? parent, (long Id, DateTimeOffset Started) start, long ms, string note, bool tunnel=false, SocketHistory? socket=null)
    {
        var row = Capture(request,response,parent,start,ms,note,tunnel,socket);
        return IncludeInJournal?.Invoke(row.Host) == false ? row : StoreNow(row);
    }

    private Exchange StoreNow(Exchange row)
    {
        IndexReady.GetAwaiter().GetResult();
        try
        {
            lock (mutation)
            {
                var stored = journal.Add(row);
                lock (gate)
                {
                    byId.Add(row.Id, rows.AddLast(stored.Row));
                    TrackChange(row.Id, stored.Row);
                    Forget(stored.Removed);
                    if (byId.ContainsKey(row.Id)) row = stored.Row;
                }
            }
        }
        catch (IOException ex)
        {
            AppDiagnostics.Error("Не удалось записать обмен в журнал трафика", ex);
            JournalWriteFailed?.Invoke(ex.Message);
            return row;
        }
        Recorded?.Invoke(row);
        return row;
    }

    private async Task WriteJournalAsync()
    {
        const int batchSize = 64;
        const long batchBodyLimit = 512L * 1024;
        var batch = new List<JournalWriteQueue.Write>(batchSize);
        while (await writes.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            if (!writes.Reader.TryRead(out var first)) continue;
            var barrier = first.Barrier;
            long bodyBytes = first.BodyBytes;
            if (barrier == null)
            {
                batch.Add(first);
                // Give a live stream a short window to fill a transaction when the queue is idle.
                if (first.Event.HasValue && !writes.Reader.TryPeek(out _)) await Task.Delay(5).ConfigureAwait(false);
                while (batch.Count < batchSize && writes.Reader.TryPeek(out var next) &&
                    (next.Barrier != null || next.BodyBytes <= batchBodyLimit - bodyBytes) && writes.Reader.TryRead(out var work))
                {
                    if (work.Barrier != null) { barrier = work.Barrier; break; }
                    batch.Add(work);
                    bodyBytes += work.BodyBytes;
                }
            }
            try
            {
                await IndexReady.ConfigureAwait(false);
                if (batch.Count > 0) WriteBatch(batch);
                barrier?.TrySetResult();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (IndexReady.IsCompletedSuccessfully)
                    AppDiagnostics.Error("Не удалось записать изменения в журнал трафика", ex);
                barrier?.TrySetException(ex);
                dispatching = this;
                try { JournalWriteFailed?.Invoke(ex.Message); }
                finally { dispatching = null; }
            }
            finally
            {
                int count = batch.Count;
                batch.Clear();
                writes.Release(count, bodyBytes);
            }
        }
    }

    internal async Task FlushJournalAsync()
    {
        if (dispatching == this) return;
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await writes.EnqueueBarrierAsync(barrier).ConfigureAwait(false);
        await barrier.Task.ConfigureAwait(false);
    }

    private void WriteBatch(List<JournalWriteQueue.Write> batch)
    {
        Exchange? changed = null;
        lock (mutation)
        {
            long time = Stopwatch.GetTimestamp();
            var result = journal.WriteBatch(batch);
            CommitTime.Record(Stopwatch.GetElapsedTime(time).TotalMilliseconds);
            lock (gate)
            {
                foreach (var row in result.Rows)
                {
                    byId.Add(row.Id, rows.AddLast(row));
                    TrackChange(row.Id, row);
                }
                foreach (var (id, total) in result.Totals)
                    if (byId.TryGetValue(id, out var node) && node.Value.Socket is { } socket)
                    {
                        socket.SetDiskTotal(total);
                        if (result.Removed.Count > 0) changed ??= node.Value;
                    }
                Forget(result.Removed);
            }
        }
        dispatching = this;
        try
        {
            foreach (var work in batch)
                if (work.Row is { } row) Recorded?.Invoke(row);
            if (changed != null) Recorded?.Invoke(changed);
        }
        finally { dispatching = null; }
    }
    private void Forget(List<long> removed)
    {
        foreach (long id in removed)
            if (byId.Remove(id,out var node)) { rows.Remove(node); TrackChange(id,null); }
    }
    private void TrackChange(long id, Exchange? row)
    {
        if (refreshIndex) return;
        pendingChanges[id]=row;
        if (pendingChanges.Count > 4096) { pendingChanges.Clear(); refreshIndex=true; }
    }

    // The journal view consumes changes in batches. Snapshot remains independent for export and MCP.
    public (bool Reset,Exchange[] Added,long[] Removed) TakeViewChanges()
    {
        lock (gate)
        {
            if (!IndexReady.IsCompleted) return (false, [], []);
            IndexReady.GetAwaiter().GetResult();
            bool reset=refreshIndex;
            var added=reset ? rows.ToArray() : pendingChanges.Values.OfType<Exchange>().ToArray();
            long[] removed=reset ? [] : pendingChanges.Where(p=>p.Value==null).Select(p=>p.Key).ToArray();
            pendingChanges.Clear(); refreshIndex=false;
            return (reset,added,removed);
        }
    }
    public void ConfigureJournal(JournalLimits limits) => TryConfigureJournal(limits, allowTrim: true);

    internal bool TryConfigureJournal(JournalLimits limits, bool allowTrim)
    {
        IndexReady.GetAwaiter().GetResult();
        lock (mutation)
        {
            // New traffic may have arrived since the settings window estimated the impact.
            bool retentionChanged = !JournalLimits.SameRetention(limits);
            if (retentionChanged && !allowTrim && rows.Count > 0 &&
                (rows.Count > limits.Requests || journal.ReadStorage().UsedBytes > limits.Megabytes * 1_000_000L))
                return false;
            var removed = journal.Configure(limits);
            lock (gate) Forget(removed);
            if (retentionChanged) journal.ReclaimDiskSpace();
            return true;
        }
    }
    public void Annotate(Exchange row,bool pinned,string comment,string color)
    {
        lock (mutation)
        {
            lock (gate) if (!byId.ContainsKey(row.Id)) return;
            var removed = journal.Annotate(row,pinned,comment,color);
            lock (gate) Forget(removed);
            row.Pinned=pinned; row.Comment=comment; row.Color=color;
        }
    }
    public void Import(IEnumerable<JournalImport.Entry> items, string? fileName = null)
    {
        IndexReady.GetAwaiter().GetResult();
        if (string.IsNullOrEmpty(fileName)) fileName = null;
        Exchange? last;
        lock (mutation)
        {
            var batch=journal.Import(items.Select(item =>
            {
                var row = Capture(item.Request,item.Response,null,(Interlocked.Increment(ref sequence),item.Started),
                    item.Milliseconds,item.Response.TransferError is { } error ? $"HAR · Передача прервана: {error}" : "HAR",
                    item.Request.Method=="CONNECT",item.Socket,item.RequestBytes,item.ResponseBytes,fileName,item.ResourceType);
                row.Comment = item.Comment;
                return row;
            }));
            lock (gate)
            {
                foreach(var row in batch.Rows) { byId.Add(row.Id,rows.AddLast(row)); TrackChange(row.Id,row); }
                Forget(batch.Removed);
            }
            last=batch.Rows.LastOrDefault();
        }
        if (last != null) Recorded?.Invoke(last);
    }
    private Func<string, bool>? includeInJournal;
    public Func<string, bool>? IncludeInJournal
    {
        get => Volatile.Read(ref includeInJournal);
        set
        {
            Volatile.Write(ref includeInJournal, value);
            transport.RefreshHostPolicy();
        }
    }
    internal Exchange? FindEntry(long id) { IndexReady.GetAwaiter().GetResult(); lock (gate) return byId.GetValueOrDefault(id)?.Value; }

    internal Exchange[] IdPage(long before, int count)
    {
        IndexReady.GetAwaiter().GetResult();
        lock (mutation)
        {
            var ids = journal.IdPage(before, count);
            lock (gate) return ids.Select(id => byId.GetValueOrDefault(id)?.Value).OfType<Exchange>().ToArray();
        }
    }

    internal (int Count, Exchange[] Recent) Recent(int limit)
    {
        IndexReady.GetAwaiter().GetResult();
        lock (gate)
        {
            var recent = new Stack<Exchange>(limit);
            for (var node = rows.Last; node != null && recent.Count < limit; node = node.Previous)
                recent.Push(node.Value);
            return (rows.Count, recent.ToArray());
        }
    }

    internal List<long> RepeatCandidates(long since)
    {
        IndexReady.GetAwaiter().GetResult();
        // Imports and late completions can be out of order. Filter the in-memory timestamps
        // before opening any stored request metadata or bodies.
        var ids = new List<long>();
        lock (gate)
            foreach (var row in rows)
                if (row.Started.UtcTicks >= since) ids.Add(row.Id);
        return ids;
    }

    public Exchange[] Snapshot() { FlushJournalAsync().GetAwaiter().GetResult(); lock (gate) return rows.ToArray(); }
    internal int WriteHar(Stream output, IReadOnlyList<long>? selected = null)
    {
        FlushJournalAsync().GetAwaiter().GetResult();
        return journal.WriteHar(output, selected);
    }

    public ReproductionStep[] ReadReproductionSteps() => journal.ReadReproductionSteps();

    public void AddReproductionStep(ReproductionStep step)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(step.Name);
        if (step.End < step.Start) throw new ArgumentException("Конец шага предшествует началу.", nameof(step));
        lock (mutation) journal.AddReproductionStep(step);
    }

    public void Clear() => ClearJournal(includeReproductionSteps: true);

    public int ClearJournalEntries() => ClearJournal(includeReproductionSteps: false);

    private int ClearJournal(bool includeReproductionSteps)
    {
        FlushJournalAsync().GetAwaiter().GetResult();
        lock (mutation)
        {
            int deleted = journal.Clear(includeReproductionSteps);
            lock (gate) { rows.Clear(); byId.Clear(); pendingChanges.Clear(); refreshIndex=true; }
            journal.ReclaimDiskSpace();
            return deleted;
        }
    }
    public void Remove(long id) => Remove([id]);
    public void Remove(IEnumerable<long> ids) => RemoveJournalEntries(ids);

    public int RemoveJournalEntries(IEnumerable<long> ids)
    {
        var selected = ids.ToList();
        if (selected.Count == 0) return 0;
        FlushJournalAsync().GetAwaiter().GetResult();
        lock (mutation)
        {
            int deleted = journal.Remove(selected);
            lock (gate) Forget(selected);
            return deleted;
        }
    }
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        await transport.DisposeAsync().ConfigureAwait(false);
        Timings = TimingMode.Off;
        Certificates.Dispose();
        writes.Complete();
        await writer.ConfigureAwait(false);
        try { await IndexReady.ConfigureAwait(false); }
        finally { journal.Dispose(); }
    }
}
