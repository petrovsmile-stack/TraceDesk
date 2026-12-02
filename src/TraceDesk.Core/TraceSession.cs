using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace TraceDesk.Core;

public sealed class TraceSession : IAsyncDisposable
{
    private const int BodyLimit = 1024 * 1024;
    private readonly object gate = new();
    private readonly LinkedList<Exchange> rows = new();
    private readonly Dictionary<long,LinkedListNode<Exchange>> byId = [];
    private readonly Dictionary<long,Exchange?> pendingChanges = [];
    private bool refreshIndex = true;
    private readonly DiskJournal journal;
    public JournalLimits JournalLimits => journal.Limits;
    public string JournalPath => journal.Path;
    public event Action<string>? JournalWriteFailed;
    private long sequence;
    private readonly string hostsFile;
    private readonly HashSet<string> hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ProxyTransport transport;
    private CancellationTokenSource? lifetime;
    public bool Running => lifetime is { IsCancellationRequested: false };
    public int Port => transport.Port;
    public HashSet<string> InspectHosts { get { lock (gate) return new(hosts, hosts.Comparer); } }
    public RuleEngine Rules { get; }
    public Certificates Certificates { get; }
    public WindowsProxy SystemProxy { get; }
    public event Action<Exchange>? Recorded;

    public TraceSession(string dataDir, IUserProxySettings? systemSettings = null, string? systemDirectory = null)
    {
        Directory.CreateDirectory(dataDir);
        hostsFile = Path.Combine(dataDir, "https-hosts.json");
        if (File.Exists(hostsFile))
        {
            var stored = JsonSerializer.Deserialize<string[]>(File.ReadAllText(hostsFile)) ?? [];
            hosts.UnionWith(stored.Select(NormalizeInspectHost));
        }
        Rules = new(dataDir);
        Certificates = new(systemDirectory ?? dataDir);
        SystemProxy = new(systemDirectory ?? dataDir, systemSettings);
        transport = new(Certificates, host => { lock (gate) return hosts.Contains(host) && Certificates.IsReady && IncludeInJournal?.Invoke(host)!=false; },
            async (request, ct) => (await Process(request, null, ct).ConfigureAwait(false)).Wire,
            (host, port, application) =>
            {
                var stamp = BeginExchange();
                return elapsed => Store(new Packet { Method = "CONNECT", Url = new UriBuilder("https",host,port).Uri.AbsoluteUri, ClientApplication = application },
                    new Packet { Status = 200 }, null, stamp, elapsed, "TLS-туннель", true);
            });
        transport.SocketOpened += (request, response, elapsed) => RecordSocket(request, response, elapsed, "WebSocket");
        journal = new DiskJournal(systemDirectory ?? dataDir);
        sequence = journal.LastId;
        try { foreach (var entry in journal.ReadIndex()) byId.Add(entry.Id,rows.AddLast(entry)); }
        catch { journal.Dispose(); throw; }
    }

    private Action<SocketMessage> RecordSocket(Packet request, Packet response, long elapsed, string source)
    {
        long id = Store(request, response, null, BeginExchange(), elapsed, source, socket: new()).Id;
        return message => AppendSocket(id, message);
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

    private static string NormalizeInspectHost(string value)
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

    public void Start(int port = 8888)
    {
        if (lifetime != null) throw new InvalidOperationException("Захват уже запущен.");
        transport.Start(port);
        lifetime = new();
    }

    public async Task StopAsync()
    {
        var current = lifetime;
        if (current == null) return;
        current.Cancel();
        try { await transport.StopAsync().ConfigureAwait(false); }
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
            next.ClientApplication = "TraceDesk";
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
        Packet response;
        try
        {
            bool capture=IncludeInJournal?.Invoke(new Uri(request.Url).Host)!=false;
            response=capture ? await Rules.ProcessAsync(request,ForwardAsync,notes.Add,token).ConfigureAwait(false)
                : await ForwardAsync(request,token).ConfigureAwait(false);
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
        response.Url = request.Url;
        var row = Store(request,response,parent,start,elapsed.ElapsedMilliseconds,string.Join(" · ",notes));
        return (response,row);
    }

    public const string SampleUrl = "http://tracedesk.test/items";

    internal static bool IsSampleOrigin(Uri url) =>
        url.Scheme == Uri.UriSchemeHttp && url.IsDefaultPort && url.Host == "tracedesk.test";

    private Task<Packet> ForwardAsync(Packet request, CancellationToken token)
    {
        var url = new Uri(request.Url);
        if (!IsSampleOrigin(url))
            return transport.ForwardAsync(request, token);

        // A reserved local origin keeps the connectivity check and subsequent replays independent of a fixture or DNS.
        bool found = request.Method == "GET" && url.AbsolutePath == "/items";
        return Task.FromResult(new Packet
        {
            Status = found ? 200 : 404,
            Headers = [new("Content-Type", "application/json; charset=utf-8"), new("Cache-Control", "no-store")],
            Text = found ? """{"items":[{"id":1,"status":"ok"},{"id":2,"status":"error"}]}""" : """{"error":"not found"}"""
        });
    }

    private (long Id, DateTimeOffset Started) BeginExchange()
    {
        lock (gate) return (++sequence, DateTimeOffset.Now);
    }

    private static Exchange Capture(Packet request, Packet response, long? parent, (long Id, DateTimeOffset Started) start, long ms, string note, bool tunnel, SocketHistory? socket)
    {
        var saved = request.Copy(BodyLimit);
        var incoming = request.Incoming;
        if (incoming != null)
            incoming = incoming with { Body = ReferenceEquals(incoming.Body, request.Body) ||
                incoming.Body.AsSpan(0, Math.Min(BodyLimit, incoming.Body.Length)).SequenceEqual(saved.Body) ? saved.Body :
                incoming.Body.AsSpan(0, Math.Min(BodyLimit, incoming.Body.Length)).ToArray() };
        return new Exchange { Id = start.Id, ParentId = parent, Started = start.Started,
            ClientApplication = request.ClientApplication, DurationMs = ms, RequestBytes = request.Body.LongLength, ResponseBytes = response.Body.LongLength,
            Request = saved, IncomingRequest = incoming, Response = response.Copy(BodyLimit), IsTunnel = tunnel, Note = note, Socket = socket };
    }
    private Exchange Store(Packet request, Packet response, long? parent, (long Id, DateTimeOffset Started) start, long ms, string note, bool tunnel=false, SocketHistory? socket=null)
    {
        var row = Capture(request,response,parent,start,ms,note,tunnel,socket);
        lock (gate)
        {
            if(note != "HAR" && IncludeInJournal?.Invoke(row.Host)==false)return row;
            try
            {
                var stored = journal.Add(row);
                byId.Add(row.Id,rows.AddLast(stored.Row));
                TrackChange(row.Id,stored.Row);
                Forget(stored.Removed);
                if (byId.ContainsKey(row.Id)) row = stored.Row;
            }
            catch (IOException ex) { JournalWriteFailed?.Invoke(ex.Message); return row; }
        }
        Recorded?.Invoke(row);
        return row;
    }
    private void AppendSocket(long id, SocketMessage message)
    {
        Exchange? evicted = null;
        lock (gate)
        {
            if (!byId.TryGetValue(id,out var node) || node.Value.Socket is not {} socket) return;
            try
            {
                var result = journal.Append(id,message);
                socket.SetDiskTotal(result.Total);
                Forget(result.Removed);
                if (result.Removed.Count > 0) evicted = node.Value;
            }
            catch (IOException ex) { JournalWriteFailed?.Invoke(ex.Message); }
        }
        if (evicted != null) Recorded?.Invoke(evicted);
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
            bool reset=refreshIndex;
            var added=reset ? rows.ToArray() : pendingChanges.Values.OfType<Exchange>().ToArray();
            long[] removed=reset ? [] : pendingChanges.Where(p=>p.Value==null).Select(p=>p.Key).ToArray();
            pendingChanges.Clear(); refreshIndex=false;
            return (reset,added,removed);
        }
    }
    public void ConfigureJournal(JournalLimits limits)
    {
        lock (gate) Forget(journal.Configure(limits));
    }
    public void Annotate(Exchange row,bool pinned,string comment,string color)
    {
        lock (gate)
        {
            if (!byId.ContainsKey(row.Id)) return;
            Forget(journal.Annotate(row,pinned,comment,color));
            row.Pinned=pinned; row.Comment=comment; row.Color=color;
        }
    }
    public void Import(IEnumerable<JournalImport.Entry> items)
    {
        Exchange? last;
        lock (gate)
        {
            var batch=journal.Import(items.Select(item=>Capture(item.Request,item.Response,null,(++sequence,item.Started),
                item.Milliseconds,"HAR",item.Request.Method=="CONNECT",item.Socket)));
            foreach(var row in batch.Rows) { byId.Add(row.Id,rows.AddLast(row)); TrackChange(row.Id,row); }
            Forget(batch.Removed);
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
    public Exchange[] Snapshot() { lock (gate) return rows.ToArray(); }
    public void Clear() { lock (gate) { journal.Clear(); rows.Clear(); byId.Clear(); pendingChanges.Clear(); refreshIndex=true; } }
    public void Remove(long id) => Remove([id]);
    public void Remove(IEnumerable<long> ids)
    {
        var selected = ids.ToList();
        lock (gate)
        {
            journal.Remove(selected);
            Forget(selected);
        }
    }
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        await transport.DisposeAsync().ConfigureAwait(false);
        Certificates.Dispose();
        lock (gate) journal.Dispose();
    }
}
