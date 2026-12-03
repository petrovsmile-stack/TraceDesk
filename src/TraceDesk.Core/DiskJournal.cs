using System.Text.Json;

namespace TraceDesk.Core;

public sealed record JournalLimits(int Requests = 100_000, int Megabytes = 1000)
{
    internal void Validate()
    {
        if (Requests < 1 || Megabytes < 1) throw new ArgumentException("Оба лимита журнала должны быть положительными целыми числами.");
    }
}

internal sealed record JournalPacketData(List<Header> Headers, byte[] Body);
public sealed class JournalEntryExpiredException() : IOException("Запись уже удалена из журнала.");

internal sealed class DiskJournal : IDisposable
{
    private sealed record Metadata(long Id, long? Parent, DateTimeOffset Started, long Duration, long RequestBytes,
        long ResponseBytes, string? App, string Note, bool Tunnel, bool WebSocket, string Method, string Url,
        string RequestVersion, string ResponseVersion, int Status, string StatusText, string? BodyPreview = null);
    private sealed record Payload(JournalPacketData Request, JournalPacketData Response, string? Head,
        long RawLength, string? RawType, byte[]? SeparateRawBody, bool RawKeepAlive = false)
    {
        public IncomingHttpRequest? Incoming() => Head == null ? null :
            new(Head, SeparateRawBody ?? Request.Body, RawLength, RawType ?? "", RawKeepAlive);
    }
    private sealed record Annotations(string Comment, string Color);
    private readonly JournalDatabase db;
    private readonly long pageSize;
    internal JournalLimits Limits { get; private set; }
    internal long LastId { get; }
    internal string Path { get; }

    internal DiskJournal(string directory)
    {
        Path = System.IO.Path.Combine(directory, "journal.sqlite");
        db = new JournalDatabase(Path);
        try
        {
            db.Execute("PRAGMA auto_vacuum=FULL");
            db.Execute("PRAGMA foreign_keys=ON");
            db.Write(() =>
            {
                db.Execute("CREATE TABLE IF NOT EXISTS settings (key INTEGER PRIMARY KEY, requests INTEGER, mb INTEGER, last_id INTEGER, rows INTEGER)");
                var limits = new JournalLimits();
                db.Execute("INSERT OR IGNORE INTO settings VALUES (1, ?, ?, 0, 0)", limits.Requests, limits.Megabytes);
                db.Execute("CREATE TABLE IF NOT EXISTS entries (ordinal INTEGER PRIMARY KEY, id INTEGER UNIQUE NOT NULL, meta BLOB NOT NULL, pinned INTEGER NOT NULL DEFAULT 0, annotation BLOB, total INTEGER DEFAULT 0, socket_bytes INTEGER DEFAULT 0)");
                db.Execute("CREATE INDEX IF NOT EXISTS eviction ON entries(pinned,ordinal)");
                db.Execute("CREATE TABLE IF NOT EXISTS payloads (id INTEGER PRIMARY KEY REFERENCES entries(id) ON DELETE CASCADE, data BLOB NOT NULL)");
                db.Execute("CREATE TABLE IF NOT EXISTS events (id INTEGER REFERENCES entries(id) ON DELETE CASCADE, n INTEGER, cost INTEGER, data BLOB, PRIMARY KEY(id,n)) WITHOUT ROWID");
                db.Execute("CREATE TRIGGER IF NOT EXISTS removed AFTER DELETE ON entries BEGIN UPDATE settings SET rows=rows-1 WHERE key=1; END");
                return true;
            });
            using var settings = db.Query("SELECT requests,mb,last_id FROM settings WHERE key=1");
            settings.Next();
            Limits = new((int)settings.Number(0), (int)settings.Number(1));
            LastId = settings.Number(2);
            pageSize = db.Number("PRAGMA page_size");
        }
        catch { db.Dispose(); throw; }
    }

    internal List<Exchange> ReadIndex()
    {
        lock (db)
        {
            var rows = new List<Exchange>();
            using var q = db.Query("SELECT meta,pinned,annotation,total FROM entries ORDER BY ordinal");
            while (q.Next())
            {
                var a = q.Bytes(2);
                var row = MakeRow(JsonSerializer.Deserialize<Metadata>(q.Bytes(0))!, q.Number(3), null);
                row.Pinned = q.Number(1) != 0;
                if (a.Length > 0)
                {
                    var annotations = JsonSerializer.Deserialize<Annotations>(a)!;
                    row.Comment = annotations.Comment; row.Color = annotations.Color;
                }
                rows.Add(row);
            }
            return rows;
        }
    }

    private Exchange MakeRow(Metadata m, long messages, Payload? initial)
    {
        // An inspector can reuse a decoded payload; the index never keeps all loaded bodies alive.
        var cache = new WeakReference<Payload>(initial!);
        Payload Load()
        {
            lock (db)
            {
                if (cache.TryGetTarget(out var payload)) return payload;
                using var q = db.Query("SELECT data FROM payloads WHERE id=?", m.Id);
                if (!q.Next()) throw new JournalEntryExpiredException();
                payload = JsonSerializer.Deserialize<Payload>(q.Bytes(0))!;
                cache.SetTarget(payload);
                return payload;
            }
        }
        return new Exchange
        {
            Id=m.Id, ParentId=m.Parent, Started=m.Started, DurationMs=m.Duration, RequestBytes=m.RequestBytes, StoredBodyPreview=m.BodyPreview,
            ResponseBytes=m.ResponseBytes, ClientApplication=m.App, Note=m.Note, IsTunnel=m.Tunnel,
            Request=new Packet { Method=m.Method, Url=m.Url, HttpVersion=m.RequestVersion, LoadData=()=>Load().Request },
            Response=new Packet { Status=m.Status, StatusText=m.StatusText, Url=m.Url, HttpVersion=m.ResponseVersion, LoadData=()=>Load().Response },
            LoadIncoming=()=>Load().Incoming(), LoadDetails=Load,
            Socket=m.WebSocket ? new SocketHistory(messages, ()=>ReadSocket(m.Id)) : null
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

    private Exchange Insert(Exchange row)
    {
        var raw = row.IncomingRequest;
        var meta = new Metadata(row.Id, row.ParentId, row.Started, row.DurationMs, row.RequestBytes, row.ResponseBytes,
            row.ClientApplication, row.Note, row.IsTunnel, row.Socket != null, row.Request.Method, row.Request.Url,
            row.Request.HttpVersion, row.Response.HttpVersion, row.Response.Status, row.Response.StatusText,
            row.RequestBytes > 0 && row.Query.Length == 0 ? Exchange.PreviewBody(row.Request.Body) : null);
        var payload = new Payload(new(row.Request.Headers,row.Request.Body), new(row.Response.Headers,row.Response.Body),
            raw?.Head, raw?.Length ?? 0, raw?.ContentType,
            raw != null && !ReferenceEquals(raw.Body, row.Request.Body) ? raw.Body : null, raw?.KeepAlive ?? false);
        var snapshot = row.Socket?.ReadSince(-1);
        db.Execute("INSERT INTO entries(id,meta,total,socket_bytes) VALUES (?,?,?,?)", row.Id,
            JsonSerializer.SerializeToUtf8Bytes(meta), snapshot?.Total ?? 0, row.Socket?.Bytes ?? 0);
        db.Execute("INSERT INTO payloads VALUES (?,?)", row.Id, JsonSerializer.SerializeToUtf8Bytes(payload));
        if (snapshot is { } history)
        {
            long n = history.Total - history.Messages.Length;
            foreach (var message in history.Messages) WriteEvent(row.Id, ++n, message);
        }
        db.Execute("UPDATE settings SET last_id=max(last_id,?),rows=rows+1 WHERE key=1",row.Id);
        return MakeRow(meta, snapshot?.Total ?? 0, payload);
    }

    private void WriteEvent(long id, long n, SocketMessage msg) =>
        db.Execute("INSERT INTO events VALUES (?,?,?,?)", id, n, msg.Cost,
            JsonSerializer.SerializeToUtf8Bytes(new EventData(msg.Time,msg.Direction,msg.Kind,msg.Size,msg.Preview,msg.Detail)));
    private sealed record EventData(DateTimeOffset Time, string Direction, string Kind, ulong Size, byte[] Preview, string Detail);

    private (long, SocketMessage[]) ReadSocket(long id)
    {
        lock (db)
        {
            long total = db.Number("SELECT total FROM entries WHERE id=?",id);
            var messages = new List<SocketMessage>();
            using var q = db.Query("SELECT data FROM events WHERE id=? ORDER BY n",id);
            while (q.Next())
            {
                var e=JsonSerializer.Deserialize<EventData>(q.Bytes(0))!;
                messages.Add(new(e.Time,e.Direction,e.Kind,e.Size,e.Preview,e.Detail));
            }
            return (total,messages.ToArray());
        }
    }

    internal (long Total,List<long> Removed) Append(long id, SocketMessage message)
    {
        lock (db) return db.Write(() =>
        {
            long total, bytes;
            using (var q=db.Query("SELECT total,socket_bytes FROM entries WHERE id=?",id))
            {
                if (!q.Next()) return (0L, new List<long>());
                total=q.Number(0)+1; bytes=q.Number(1)+message.Cost;
            }
            WriteEvent(id,total,message);
            while (true)
            {
                using var oldest=db.Query("SELECT n,cost FROM events WHERE id=? ORDER BY n LIMIT 1",id);
                if (!oldest.Next() || (total-oldest.Number(0)<10000 && bytes<=4*1024*1024)) break;
                long n=oldest.Number(0);
                bytes-=oldest.Number(1);
                oldest.Dispose();
                db.Execute("DELETE FROM events WHERE id=? AND n=?",id,n);
            }
            db.Execute("UPDATE entries SET total=?,socket_bytes=? WHERE id=?",total,bytes,id);
            return (total,Trim(Limits));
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
                return Trim(limits);
            });
            Limits=limits;
            return removed;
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
        while (count>0 && db.Number("PRAGMA page_count")-db.Number("PRAGMA freelist_count")>maxPages)
        {
            long id=db.Number("SELECT id FROM entries ORDER BY pinned,ordinal LIMIT 1");
            db.Execute("DELETE FROM entries WHERE id=?",id);
            removed.Add(id);
            count--;
        }
        return removed;
    }
    internal List<long> Annotate(Exchange row,bool pinned,string comment,string color)
    {
        lock(db) return db.Write(() =>
        {
            db.Execute("UPDATE entries SET pinned=?,annotation=? WHERE id=?",pinned?1:0,
                JsonSerializer.SerializeToUtf8Bytes(new Annotations(comment,color)),row.Id);
            return Trim(Limits);
        });
    }
    internal void Remove(List<long> ids)
    {
        lock (db) db.Write(() =>
        {
            foreach (var id in ids) db.Execute("DELETE FROM entries WHERE id=?", id);
            return true;
        });
    }
    internal void Clear() { lock(db) db.Execute("DELETE FROM entries"); }
    public void Dispose() { lock(db) db.Dispose(); }
}
