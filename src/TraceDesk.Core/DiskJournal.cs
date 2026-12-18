using System.Text.Json;
using System.Text.Json.Serialization;

namespace TraceDesk.Core;

public sealed record JournalLimits(int Requests = 100_000, int Megabytes = 1000, int BodyMebibytes = 1)
{
    internal const int MiB = 1024 * 1024;
    internal const int MaxBodyMebibytes = TransportWire.BodyLimit / MiB;
    internal static JournalLimits Default { get; } = new();
    internal int BodyLimitBytes => BodyMebibytes * MiB;
    internal bool SameRetention(JournalLimits other) => Requests == other.Requests && Megabytes == other.Megabytes;

    internal void Validate()
    {
        if (Requests < 1 || Megabytes < 1) throw new ArgumentException("Количество запросов и размер журнала должны быть положительными целыми числами.");
        if (BodyMebibytes is < 1 or > MaxBodyMebibytes)
            throw new ArgumentOutOfRangeException(nameof(BodyMebibytes), $"Размер тела должен быть от 1 до {MaxBodyMebibytes} МиБ.");
    }
}

internal sealed record JournalPacketData(List<Header> Headers, byte[] Body);
public sealed class JournalEntryExpiredException() : IOException("Запись уже удалена из журнала.");

public sealed class JournalInUseException(string directory, IOException cause)
    : IOException($"Журнал уже открыт в другом экземпляре TraceDesk: {directory}", cause);

internal sealed partial class DiskJournal : IDisposable
{
    [JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Serialization)]
    [JsonSerializable(typeof(Metadata))]
    [JsonSerializable(typeof(Payload))]
    private partial class WriteContext : JsonSerializerContext { }

    private const int WalSizeLimit = 8 * 1024 * 1024;
    private sealed record Metadata(long Id, long? Parent, DateTimeOffset Started, long Duration, long RequestBytes,
        long ResponseBytes, string? App, string Note, bool Tunnel, bool WebSocket, string Method, string Url,
        string RequestVersion, string ResponseVersion, int Status, string StatusText, string? BodyPreview = null, bool SplitBodies = false, int? RequestLength = null, int? ResponseLength = null, bool? Image = null, bool StreamedWithoutLength = false, bool? ClientKeepAlive = null, bool? ResponseHeadersSent = null, string? TransferError = null, ExchangeTimings? Timings = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ImportedFileName = null,
        JournalResourceType? ResourceType = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CapturedSocket = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TlsError = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ClientTlsStage TlsStage = default,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DeviceId = null);
    private sealed record Payload(JournalPacketData Request, JournalPacketData Response, string? Head,
        long RawLength, string? RawType, byte[]? SeparateRawBody, bool RawKeepAlive = false)
    {
        public IncomingHttpRequest? Incoming() => Head == null ? null :
            new(Head, SeparateRawBody ?? Request.Body, RawLength, RawType ?? "", RawKeepAlive);
    }
    private sealed record Annotations(string Comment, string Color);
    private readonly FileStream writerLease;
    private readonly JournalDatabase db;
    private readonly long pageSize;
    private volatile JournalLimits currentLimits;
    internal JournalLimits Limits => currentLimits;
    internal long LastId { get; }
    internal string Path { get; }

    internal (long UsedBytes, long DiskBytes, int LimitMegabytes) ReadStorage()
    {
        lock (db)
        {
            long usedBytes = OccupiedPages(db.Number("PRAGMA page_count")) * pageSize;
            long diskBytes = FileLength(Path) + FileLength(Path + "-wal");
            return (usedBytes, diskBytes, Limits.Megabytes);
        }
    }

    private static long FileLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (FileNotFoundException) { return 0; }
    }

    internal DiskJournal(string directory)
    {
        Path = System.IO.Path.Combine(directory, "journal.sqlite");
        try { writerLease = new FileStream(Path + ".writer.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 11 or 32 or 33 or 35)
        {
            throw new JournalInUseException(directory, ex);
        }
        try { db = new JournalDatabase(Path); }
        catch { writerLease.Dispose(); throw; }
        try
        {
            db.Execute("PRAGMA auto_vacuum=INCREMENTAL");
            db.Execute("PRAGMA foreign_keys=ON");
            db.Execute("PRAGMA journal_mode=WAL");
            db.Execute("PRAGMA synchronous=FULL");
            db.Execute("PRAGMA cache_size=-32768");
            db.Execute($"PRAGMA journal_size_limit={WalSizeLimit}");
            db.Write(() =>
            {
                db.Execute("CREATE TABLE IF NOT EXISTS settings (key INTEGER PRIMARY KEY, requests INTEGER, mb INTEGER, last_id INTEGER, rows INTEGER)");
                var limits = JournalLimits.Default;
                db.Execute("INSERT OR IGNORE INTO settings VALUES (1, ?, ?, 0, 0)", limits.Requests, limits.Megabytes);
                // Older versions insert into settings without naming columns. Keep that layout intact.
                db.Execute("CREATE TABLE IF NOT EXISTS capture_limits (key INTEGER PRIMARY KEY, body_mib INTEGER NOT NULL)");
                db.Execute("INSERT OR IGNORE INTO capture_limits VALUES (1, ?)", limits.BodyMebibytes);
                db.Execute("CREATE TABLE IF NOT EXISTS entries (ordinal INTEGER PRIMARY KEY, id INTEGER UNIQUE NOT NULL, meta BLOB NOT NULL, pinned INTEGER NOT NULL DEFAULT 0, annotation BLOB, total INTEGER DEFAULT 0, socket_bytes INTEGER DEFAULT 0)");
                db.Execute("CREATE INDEX IF NOT EXISTS eviction ON entries(pinned,ordinal)");
                db.Execute("CREATE TABLE IF NOT EXISTS payloads (id INTEGER PRIMARY KEY REFERENCES entries(id) ON DELETE CASCADE, data BLOB NOT NULL)");
                db.Execute("CREATE TABLE IF NOT EXISTS bodies (id INTEGER REFERENCES entries(id) ON DELETE CASCADE, part INTEGER, data BLOB NOT NULL, PRIMARY KEY(id,part)) WITHOUT ROWID");
                db.Execute("CREATE TABLE IF NOT EXISTS events (id INTEGER REFERENCES entries(id) ON DELETE CASCADE, n INTEGER, cost INTEGER, data BLOB, preview BLOB, PRIMARY KEY(id,n)) WITHOUT ROWID");
                if (db.Number("SELECT count(*) FROM pragma_table_info('events') WHERE name='preview'") == 0)
                    db.Execute("ALTER TABLE events ADD COLUMN preview BLOB");
                db.Execute("CREATE TRIGGER IF NOT EXISTS removed AFTER DELETE ON entries BEGIN UPDATE settings SET rows=rows-1 WHERE key=1; END");
                return true;
            });
            using var settings = db.Query("SELECT requests,mb,last_id,body_mib FROM settings JOIN capture_limits USING(key) WHERE key=1");
            settings.Next();
            currentLimits = new((int)settings.Number(0), (int)settings.Number(1), (int)settings.Number(3));
            currentLimits.Validate();
            LastId = settings.Number(2);
            pageSize = db.Number("PRAGMA page_size");
        }
        catch { Dispose(); throw; }
    }

    internal long[] IdPage(long before, int count)
    {
        lock (db)
        {
            var ids = new List<long>();
            using var q = db.Query("SELECT id FROM entries WHERE id < ? ORDER BY id DESC LIMIT ?", before, count);
            while (q.Next()) ids.Add(q.Number(0));
            return ids.ToArray();
        }
    }

    internal List<Exchange> ReadIndex()
    {
        lock (db)
        {
            return ReadRows(db, null).ToList();
        }
    }

    internal int WriteHar(Stream output, IReadOnlyList<long>? selected)
    {
        using var snapshot = new JournalDatabase(Path, readOnly: true);
        snapshot.Execute("BEGIN");
        int skipped = 0;
        CaptureTools.WriteHar(output, ReadRows(snapshot, selected), () => skipped++);
        return skipped;
    }

    private static IEnumerable<Exchange> ReadRows(JournalDatabase connection, IReadOnlyList<long>? selected)
    {
        const string fields = "SELECT meta,pinned,annotation,total FROM entries";
        if (selected == null)
        {
            using var all = connection.Query(fields + " ORDER BY ordinal");
            while (all.Next()) yield return ReadRow(all);
        }
        else foreach (long id in selected)
        {
            using var one = connection.Query(fields + " WHERE id=?", id);
            if (!one.Next()) throw new JournalEntryExpiredException();
            yield return ReadRow(one);
        }

        Exchange ReadRow(JournalDatabase.Statement q)
        {
            var meta = JsonSerializer.Deserialize<Metadata>(q.Bytes(0))!;
            var state = meta.CapturedSocket || meta.Note == "WebSocket" ? SocketConnectionState.Closed : SocketConnectionState.Unknown;
            var row = MakeRow(connection, meta, q.Number(3), null, state);
            row.Pinned = q.Number(1) != 0;
            var bytes = q.Bytes(2);
            if (bytes.Length != 0)
            {
                var annotation = JsonSerializer.Deserialize<Annotations>(bytes)!;
                row.Comment = annotation.Comment;
                row.Color = annotation.Color;
            }
            return row;
        }
    }

    private static Exchange MakeRow(JournalDatabase db, Metadata m, long messages, Payload? initial, SocketConnectionState socketState)
    {
        // An inspector can reuse a decoded payload; the index never keeps all loaded bodies alive.
        var cache = new WeakReference<Payload>(initial!);
        var metadataCache = new WeakReference<Payload>(null!);
        Payload MetadataOnly()
        {
            if (metadataCache.TryGetTarget(out var metadata)) return metadata;
            using var q = db.Query("SELECT data FROM payloads WHERE id=?", m.Id);
            if (!q.Next()) throw new JournalEntryExpiredException();
            metadata = JsonSerializer.Deserialize<Payload>(q.Bytes(0))!;
            metadataCache.SetTarget(metadata);
            return metadata;
        }
        byte[] BodyPart(int part)
        {
            using var q = db.Query("SELECT b.data FROM entries e LEFT JOIN bodies b ON b.id=e.id AND b.part=? WHERE e.id=?", part, m.Id);
            return q.Next() ? q.Bytes(0) : throw new JournalEntryExpiredException();
        }
        Payload Load()
        {
            lock (db)
            {
                if (cache.TryGetTarget(out var payload)) return payload;
                payload = MetadataOnly();
                if (m.SplitBodies) payload = payload with
                {
                    Request = payload.Request with { Body = m.RequestLength == 0 ? [] : BodyPart(0) },
                    Response = payload.Response with { Body = m.ResponseLength == 0 ? [] : BodyPart(1) },
                    SeparateRawBody = payload.SeparateRawBody == null ? null : BodyPart(2)
                };
                cache.SetTarget(payload);
                return payload;
            }
        }
        List<Header> Headers(bool response)
        {
            lock (db)
            {
                var payload = cache.TryGetTarget(out var full) ? full : MetadataOnly();
                return (response ? payload.Response : payload.Request).Headers;
            }
        }
        byte[] Body(bool response)
        {
            lock (db)
            {
                if (!cache.TryGetTarget(out var full))
                {
                    if (m.SplitBodies) return (response ? m.ResponseLength : m.RequestLength) == 0 ? [] : BodyPart(response ? 1 : 0);
                    full = Load();
                }
                return (response ? full.Response : full.Request).Body;
            }
        }
        IncomingHttpRequest? Incoming()
        {
            lock (db)
            {
                if (cache.TryGetTarget(out var full)) return full.Incoming();
                var metadata = MetadataOnly();
                if (metadata.Head == null || !m.SplitBodies) return metadata.Incoming();
                return new(metadata.Head, metadata.SeparateRawBody == null ? Body(false) : BodyPart(2),
                    metadata.RawLength, metadata.RawType ?? "", metadata.RawKeepAlive);
            }
        }
        return new Exchange
        {
            Id=m.Id, ParentId=m.Parent, Started=m.Started, DurationMs=m.Duration, Timings=m.Timings, RequestBytes=m.RequestBytes, StoredBodyPreview=m.BodyPreview,
            ResponseBytes=m.ResponseBytes, ClientApplication=m.App, DeviceId=m.DeviceId, ImportedFileName=m.ImportedFileName, Note=m.Note, TlsError=m.TlsError, TlsStage=m.TlsStage, IsTunnel=m.Tunnel,
            Request=new Packet { Method=m.Method, Url=m.Url, HttpVersion=m.RequestVersion, CapturedBodyLength=m.RequestLength, LoadHeaders=()=>Headers(false), LoadBody=()=>Body(false) },
            Response=new Packet { ResponseHeadersSent=m.ResponseHeadersSent, TransferError=m.TransferError, StreamedWithoutLength=m.StreamedWithoutLength, Status=m.Status, StatusText=m.StatusText, Url=m.Url, HttpVersion=m.ResponseVersion, CapturedBodyLength=m.ResponseLength, LoadHeaders=()=>Headers(true), LoadBody=()=>Body(true) },
            ClientKeepAlive=m.ClientKeepAlive, StoredImageResponse=m.Image, StoredResourceType=m.ResourceType, LoadIncoming=Incoming, LoadDetails=Load,
            Socket=m.WebSocket ? new SocketHistory(messages, previous=>ReadSocket(db, m.Id, previous), socketState) : null
        };
    }

    internal (Exchange Row, List<long> Removed) Add(Exchange row)
    {
        lock (db) return db.Write(() => (Insert(row), Trim(Limits)));
    }

    internal (List<Exchange> Rows,List<long> Removed) Import(IEnumerable<Exchange> rows)
    {
        lock (db) return db.Write(() =>
        {
            var added = new List<Exchange>();
            var removed = new List<long>();
            foreach (var row in rows)
            {
                added.Add(Insert(row));
                if (added.Count % 256 == 0) removed.AddRange(Trim(Limits));
            }
            removed.AddRange(Trim(Limits));
            return (added,removed);
        });
    }

    private Exchange Insert(Exchange row, bool deferCounters = false)
    {
        var raw = row.IncomingRequest;
        var socketState = row.Socket?.ConnectionState ?? SocketConnectionState.Unknown;
        var meta = new Metadata(row.Id, row.ParentId, row.Started, row.DurationMs, row.RequestBytes, row.ResponseBytes,
            row.ClientApplication, row.Note, row.IsTunnel, row.Socket != null, row.Request.Method, row.Request.Url,
            row.Request.HttpVersion, row.Response.HttpVersion, row.Response.Status, row.Response.StatusText,
            row.RequestBytes > 0 && row.Query.Length == 0 ? Exchange.PreviewBody(row.Request.Body) : null, SplitBodies: true, RequestLength: row.Request.Body.Length,
            ResponseLength: row.Response.Body.Length, Image: HttpInspectorData.IsImageResponse(row),
            StreamedWithoutLength: row.Response.StreamedWithoutLength, ClientKeepAlive: raw?.KeepAlive,
            ResponseHeadersSent: row.Response.ResponseHeadersSent, TransferError: row.Response.TransferError, Timings: row.Timings,
            ImportedFileName: row.ImportedFileName, ResourceType: row.ResourceType,
            CapturedSocket: socketState != SocketConnectionState.Unknown, TlsError: row.TlsError, TlsStage: row.TlsStage, DeviceId: row.DeviceId);
        var payload = new Payload(new(row.Request.Headers,row.Request.Body), new(row.Response.Headers,row.Response.Body),
            raw?.Head, raw?.Length ?? 0, raw?.ContentType,
            raw != null && !ReferenceEquals(raw.Body, row.Request.Body) ? raw.Body : null, raw?.KeepAlive ?? false);
        var snapshot = row.Socket?.ReadSince(-1);
        byte[] annotation = row.Comment.Length > 0 ? JsonSerializer.SerializeToUtf8Bytes(new Annotations(row.Comment, row.Color)) : [];
        db.Execute("INSERT INTO entries(id,meta,total,socket_bytes,annotation) VALUES (?,?,?,?,?)", row.Id,
            JsonSerializer.SerializeToUtf8Bytes(meta, WriteContext.Default.Metadata), snapshot?.Total ?? 0, row.Socket?.Bytes ?? 0, annotation);
        db.Execute("INSERT INTO payloads VALUES (?,?)", row.Id, JsonSerializer.SerializeToUtf8Bytes(payload with
        {
            Request = payload.Request with { Body = [] }, Response = payload.Response with { Body = [] },
            SeparateRawBody = payload.SeparateRawBody == null ? null : []
        }, WriteContext.Default.Payload));
        void WriteBody(int part, byte[]? body)
        {
            if (body is { Length: > 0 }) db.Execute("INSERT INTO bodies VALUES (?,?,?)", row.Id, part, body);
        }
        WriteBody(0, payload.Request.Body);
        WriteBody(1, payload.Response.Body);
        WriteBody(2, payload.SeparateRawBody);
        if (snapshot is { } history)
        {
            long n = history.Total - history.Messages.Length;
            foreach (var message in history.Messages) WriteEvent(row.Id, ++n, message);
        }
        if (!deferCounters) db.Execute("UPDATE settings SET last_id=max(last_id,?),rows=rows+1 WHERE key=1",row.Id);
        var stored = MakeRow(db, meta, snapshot?.Total ?? 0, payload, socketState);
        stored.Comment = row.Comment;
        return stored;
    }

    private void WriteEvent(long id, long n, SocketMessage msg) =>
        db.Execute("INSERT INTO events(id,n,cost,data,preview) VALUES (?,?,?,?,?)", id, n, msg.Cost,
            JsonSerializer.SerializeToUtf8Bytes(new EventData(msg.Time,msg.Direction,msg.Kind,msg.Size,[],msg.Detail)), msg.Preview);
    private sealed record EventData(DateTimeOffset Time, string Direction, string Kind, ulong Size, byte[] Preview, string Detail);

    private static (long Total, long Dropped, SocketMessage[] Messages) ReadSocket(JournalDatabase db, long id, long previous)
    {
        lock (db)
        {
            long total = db.Number("SELECT total FROM entries WHERE id=?",id);
            var messages = new List<SocketMessage>();
            long first = db.Number("SELECT min(n) FROM events WHERE id=?",id);
            using var q = db.Query("SELECT data,preview FROM events WHERE id=? AND n>? ORDER BY n",id,previous);
            while (q.Next())
            {
                var e=JsonSerializer.Deserialize<EventData>(q.Bytes(0))!;
                byte[] preview = q.Bytes(1);
                messages.Add(new(e.Time,e.Direction,e.Kind,e.Size,preview.Length > 0 ? preview : e.Preview,e.Detail));
            }
            return (total,first == 0 ? total : first - 1,messages.ToArray());
        }
    }

    internal (List<Exchange> Rows, Dictionary<long, long> Totals, List<long> Removed) WriteBatch(List<JournalWriteQueue.Write> batch)
    {
        lock (db) return db.Write(() =>
        {
            var added = new List<Exchange>();
            var states = new Dictionary<long, (long Total, long Bytes)>();
            long highest = 0;
            foreach (var work in batch)
            {
                if (work.Row is { } row)
                {
                    highest = Math.Max(highest, row.Id);
                    added.Add(Insert(row, deferCounters: true));
                    continue;
                }
                var (id, message) = work.Event!.Value;
                if (!states.TryGetValue(id, out var state))
                {
                    using var query = db.Query("SELECT total,socket_bytes FROM entries WHERE id=?", id);
                    state = query.Next() ? (query.Number(0), query.Number(1)) : (-1L, 0L);
                }
                if (state.Total < 0)
                {
                    states[id] = state;
                    continue;
                }
                long total = state.Total + 1;
                WriteEvent(id, total, message);
                states[id] = (total, state.Bytes + message.Cost);
            }
            var totals = new Dictionary<long, long>();
            foreach (var (id, (total, initialBytes)) in states)
            {
                if (total < 0) continue;
                long bytes = initialBytes;
                long deleteThrough = 0;
                using (var oldest = db.Query("SELECT n,cost FROM events WHERE id=? ORDER BY n", id))
                {
                    while (oldest.Next() && (total - oldest.Number(0) >= 10000 || bytes > 4 * 1024 * 1024))
                    {
                        deleteThrough = oldest.Number(0);
                        bytes -= oldest.Number(1);
                    }
                }
                if (deleteThrough > 0) db.Execute("DELETE FROM events WHERE id=? AND n<=?", id, deleteThrough);
                db.Execute("UPDATE entries SET total=?,socket_bytes=? WHERE id=?", total, bytes, id);
                totals[id] = total;
            }
            // Update before Trim, in the same transaction. Completion order may differ from ID order.
            if (added.Count > 0)
                db.Execute("UPDATE settings SET last_id=max(last_id,?),rows=rows+? WHERE key=1", highest, added.Count);
            return (added, totals, Trim(Limits));
        });
    }

    internal List<long> Configure(JournalLimits limits)
    {
        limits.Validate();
        lock (db)
        {
            var removed=db.Write(() =>
            {
                db.Execute("UPDATE settings SET requests=?,mb=? WHERE key=1",limits.Requests,limits.Megabytes);
                db.Execute("UPDATE capture_limits SET body_mib=? WHERE key=1", limits.BodyMebibytes);
                return Limits.SameRetention(limits) ? [] : Trim(limits);
            });
            currentLimits = limits;
            return removed;
        }
    }

    internal void ReclaimDiskSpace()
    {
        lock (db)
        {
            db.Execute("PRAGMA incremental_vacuum");
            db.Execute("PRAGMA wal_checkpoint(TRUNCATE)");
        }
    }

    private List<long> Trim(JournalLimits limits)
    {
        var removed=new List<long>();
        long count=db.Number("SELECT rows FROM settings WHERE key=1");
        long maxPages=limits.Megabytes*1_000_000L/pageSize;
        if (count>limits.Requests)
        {
            const string oldest = "SELECT id FROM entries ORDER BY pinned,ordinal LIMIT ?";
            long excess = count-limits.Requests;
            using (var ids=db.Query(oldest,excess))
                while(ids.Next()) removed.Add(ids.Number(0));
            db.Execute("DELETE FROM entries WHERE id IN ("+oldest+")",excess);
            count=limits.Requests;
        }
        long allocated = db.Number("PRAGMA page_count");
        if (allocated <= maxPages) return removed;

        while (count>0 && OccupiedPages(allocated)>maxPages)
        {
            long id=db.Number("SELECT id FROM entries ORDER BY pinned,ordinal LIMIT 1");
            db.Execute("DELETE FROM entries WHERE id=?",id);
            removed.Add(id);
            count--;
        }
        // Reuse free pages while the file fits instead of moving pages on every commit.
        db.Execute($"PRAGMA incremental_vacuum({allocated-maxPages})");
        return removed;
    }

    private long OccupiedPages(long allocated) => allocated - db.Number("PRAGMA freelist_count");

    internal List<long> Annotate(Exchange row,bool pinned,string comment,string color)
    {
        lock(db) return db.Write(() =>
        {
            db.Execute("UPDATE entries SET pinned=?,annotation=? WHERE id=?",pinned?1:0,
                JsonSerializer.SerializeToUtf8Bytes(new Annotations(comment,color)),row.Id);
            return Trim(Limits);
        });
    }
    internal int Remove(List<long> ids)
    {
        if (ids.Count == 0) return 0;
        lock (db) return db.Write(() =>
        {
            int deleted = 0;
            foreach (var batch in ids.Chunk(256))
            {
                string parameters = string.Join(",", Enumerable.Repeat("?", batch.Length));
                db.Execute($"DELETE FROM entries WHERE id IN ({parameters})", batch.Cast<object>().ToArray());
                deleted += (int)db.Number("SELECT changes()");
            }
            return deleted;
        });
    }
    internal ReproductionStep[] ReadReproductionSteps()
    {
        lock (db)
        {
            if (!HasReproductionStepsTable()) return [];
            using var query = db.Query("SELECT data FROM reproduction_steps ORDER BY id DESC");
            var steps = new List<ReproductionStep>();
            while (query.Next()) steps.Add(JsonSerializer.Deserialize<ReproductionStep>(query.Bytes(0))!);
            return steps.ToArray();
        }
    }

    internal void AddReproductionStep(ReproductionStep step)
    {
        lock (db) db.Write(() =>
        {
            db.Execute("CREATE TABLE IF NOT EXISTS reproduction_steps (id INTEGER PRIMARY KEY, data BLOB NOT NULL)");
            db.Execute("INSERT INTO reproduction_steps(data) VALUES (?)", JsonSerializer.SerializeToUtf8Bytes(step));
            return true;
        });
    }

    private bool HasReproductionStepsTable() =>
        db.Number("SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='reproduction_steps')") != 0;

    internal int Clear(bool includeReproductionSteps)
    {
        lock (db) return db.Write(() =>
        {
            db.Execute("DELETE FROM entries");
            int deleted = (int)db.Number("SELECT changes()");
            if (includeReproductionSteps && HasReproductionStepsTable())
                db.Execute("DELETE FROM reproduction_steps");
            return deleted;
        });
    }
    public void Dispose()
    {
        lock (db)
        {
            try { db.Dispose(); }
            finally { writerLease.Dispose(); }
        }
    }
}
