using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace TraceDesk.Core;

internal enum RequestRepeatState { Pending, First, Repeated, Incomplete, NotApplicable }

internal readonly record struct RequestRepeatInterval(RequestRepeatState State, long PreviousId = 0, long Ticks = 0);

internal readonly record struct RequestRepeatOptions(bool IgnoreBody, bool IgnoreQuery);

/// <summary>Temporary index of saved HTTP requests. All access belongs to one background consumer.</summary>
internal sealed class RequestRepeatIndex : IDisposable
{
    private const int PageSize = 64;
    internal const int MaxPendingChanges = 8192;
    private const int BodyReadBudget = 2 * JournalLimits.MiB;
    private const long BodyBytesPerSecond = 4L * 1024 * 1024;
    private readonly JournalDatabase journal;
    private readonly JournalDatabase index;
    private readonly RequestRepeatOptions options;
    private readonly Dictionary<long, bool> changes = [];
    private readonly Queue<long> changeOrder = new();
    private DiskJournal.RepeatRequest[] page = [];
    private int pagePosition;
    private long cursor;
    private long through;
    private long checkedId;
    private long checkedThrough;
    private bool scanning;
    private bool scanRequested = true;
    private bool preferChanges;
    private bool covered;
    private long nextRead;

    public RequestRepeatIndex(string journalPath, RequestRepeatOptions options = default)
    {
        this.options = options;
        journal = new(journalPath, readOnly: true, busyTimeout: 25);
        try
        {
            // SQLite owns and removes this temporary database. It can spill beyond its small page cache.
            index = new("");
            index.Execute("PRAGMA cache_size=-4096");
            index.Execute("PRAGMA journal_mode=MEMORY");
            CreateIndex();
        }
        catch
        {
            index?.Dispose();
            journal.Dispose();
            throw;
        }
    }

    private void CreateIndex()
    {
        index.Execute("CREATE TABLE repeats (id INTEGER PRIMARY KEY, started INTEGER, digest BLOB, group_id INTEGER, state INTEGER, previous INTEGER, ticks INTEGER)");
        index.Execute("CREATE INDEX digests ON repeats(digest,group_id,id DESC)");
        index.Execute("CREATE INDEX sequence ON repeats(group_id,started,id)");
    }

    public bool HasWork => scanning || scanRequested || changes.Count != 0;
    public bool IsCovered => covered;
    public long Revision { get; private set; }

    public void Observe(bool reset, Exchange[] added, long[] removed)
    {
        if (reset || added.Length + (long)removed.Length + changes.Count > MaxPendingChanges)
        {
            // Reconcile in bounded batches. Keep completed work even if notifications overflow again.
            scanRequested = true;
            Revision++;
            changes.Clear();
            changeOrder.Clear();
            return;
        }
        foreach (var row in added) Mark(row.Id, true);
        foreach (long id in removed) Mark(id, false);

        void Mark(long id, bool exists)
        {
            if (changes.TryAdd(id, exists)) changeOrder.Enqueue(id);
            else changes[id] = exists;
        }
    }

    public void Advance(CancellationToken cancellationToken)
    {
        long start = Stopwatch.GetTimestamp();
        if (start < nextRead) return;
        int bodyBytes = 0;
        preferChanges = !preferChanges;
        for (int step = 0; step < PageSize; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (step > 0 && (bodyBytes >= BodyReadBudget || Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 5)) break;
            if (changes.Count > 0 && ((!scanning && !scanRequested) || (step % 2 == 0) == preferChanges))
            {
                long id = changeOrder.Peek();
                if (changes[id] && DiskJournal.ReadRepeatRequest(journal, id) is { } request)
                {
                    if (!Add(request, ref bodyBytes)) break;
                }
                else Remove(id);
                changeOrder.Dequeue();
                changes.Remove(id);
                continue;
            }
            if (!scanning)
            {
                if (!scanRequested) break;
                BeginScan();
            }
            if (checkedId < checkedThrough)
            {
                long id = index.Number("SELECT id FROM repeats WHERE id>? AND id<=? ORDER BY id LIMIT 1", checkedId, checkedThrough);
                checkedId = id == 0 ? checkedThrough : id;
                if (id != 0 && !Exists(id)) Remove(id);
                continue;
            }
            if (pagePosition == page.Length)
            {
                page = DiskJournal.ReadRepeatPage(journal, cursor, through, PageSize);
                pagePosition = 0;
                if (page.Length == 0)
                {
                    covered = true;
                    scanning = false;
                    continue;
                }
            }
            var next = page[pagePosition];
            // A removal can arrive while a fetched page still contains this ID.
            if (Exists(next.Id) && !Add(next, ref bodyBytes)) break;
            pagePosition++;
            cursor = next.Id;
        }
        nextRead = start + bodyBytes * Stopwatch.Frequency / BodyBytesPerSecond;
    }

    private void BeginScan()
    {
        // The live feed handles newer IDs and late commits below this upper bound.
        cursor = checkedId = 0;
        through = journal.Number("SELECT max(id) FROM entries");
        checkedThrough = index.Number("SELECT max(id) FROM repeats");
        page = [];
        pagePosition = 0;
        scanning = true;
        scanRequested = false;
    }

    private bool Exists(long id) => journal.Number("SELECT id FROM entries WHERE id=?", id) != 0;

    public RequestRepeatInterval Read(long id)
    {
        if (!covered) return default;
        using var entry = index.Query("SELECT state,previous,ticks FROM repeats WHERE id=?", id);
        if (!entry.Next()) return default;
        var result = new RequestRepeatInterval((RequestRepeatState)entry.Number(0), entry.Number(1), entry.Number(2));
        if ((scanning || scanRequested) && result.State == RequestRepeatState.Repeated
            && (!Exists(id) || !Exists(result.PreviousId))) return default;
        return result;
    }

    private bool Add(DiskJournal.RepeatRequest request, ref int bodyBytes)
    {
        if (index.Number("SELECT id FROM repeats WHERE id=?", request.Id) != 0) return true;
        if (!request.IsHttp)
        {
            StoreState(request.Id, RequestRepeatState.NotApplicable);
            return true;
        }
        byte[]? body = options.IgnoreBody ? [] : DiskJournal.ReadRepeatBody(journal, request, ref bodyBytes);
        if (body == null)
        {
            StoreState(request.Id, RequestRepeatState.Incomplete);
            return true;
        }

        string url = MatchUrl(request.Url);
        byte[] digest = RepeatDigest(request.Method, url, body);
        if (FindGroup(request, url, body, digest, ref bodyBytes) is not { } group) return false;
        var previous = Previous(group, request.Started, request.Id);
        var next = Next(group, request.Started, request.Id);
        index.Execute("INSERT INTO repeats VALUES (?,?,?,?,?,?,?)", request.Id, request.Started, digest, group,
            (int)(previous.Id == 0 ? RequestRepeatState.First : RequestRepeatState.Repeated), previous.Id,
            previous.Id == 0 ? 0 : request.Started - previous.Time);
        UpdatePrevious(next, request.Id, request.Started);
        Revision++;
        return true;
    }

    private string MatchUrl(string url)
    {
        if (!options.IgnoreQuery) return url;
        int query = url.IndexOf('?');
        if (query < 0) return url;
        // Keep the original spelling of the path and any fragment in imported URLs.
        int fragment = url.IndexOf('#');
        if (fragment < 0) return url[..query];
        return fragment < query ? url : url.Remove(query, fragment - query);
    }

    private static byte[] RepeatDigest(string requestMethod, string requestUrl, byte[] body)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var method = Encoding.UTF8.GetBytes(requestMethod);
        var url = Encoding.UTF8.GetBytes(requestUrl);
        hash.AppendData(BitConverter.GetBytes(method.Length));
        hash.AppendData(method);
        hash.AppendData(BitConverter.GetBytes(url.Length));
        hash.AppendData(url);
        hash.AppendData(body);
        return hash.GetHashAndReset();
    }

    private long? FindGroup(DiskJournal.RepeatRequest request, string url, byte[] body, byte[] digest, ref int bodyBytes)
    {
        long after = 0;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            long group;
            long id;
            using (var candidate = index.Query("SELECT group_id,id FROM repeats WHERE digest=? AND group_id>? ORDER BY group_id,id DESC LIMIT 1", digest, after))
            {
                if (!candidate.Next()) return request.Id;
                group = candidate.Number(0);
                id = candidate.Number(1);
            }
            if (DiskJournal.ReadRepeatRequest(journal, id) is not { } peer)
            {
                // A committed deletion can reach the reader before its view notification.
                Remove(id);
                continue;
            }
            if (peer.Method == request.Method && MatchUrl(peer.Url) == url &&
                (options.IgnoreBody || peer.BodyBytes == request.BodyBytes))
            {
                if (options.IgnoreBody) return group;
                var savedBody = DiskJournal.ReadRepeatBody(journal, peer, ref bodyBytes);
                if (savedBody == null && !Exists(id))
                {
                    Remove(id);
                    continue;
                }
                if (savedBody != null && body.AsSpan().SequenceEqual(savedBody)) return group;
            }
            after = group;
        }
        return null;
    }

    private void StoreState(long id, RequestRepeatState state)
    {
        index.Execute("INSERT INTO repeats(id,state) VALUES (?,?)", id, (int)state);
        Revision++;
    }

    private void Remove(long id)
    {
        long group;
        long time;
        using (var row = index.Query("SELECT group_id,started FROM repeats WHERE id=?", id))
        {
            if (!row.Next()) return;
            group = row.Number(0);
            time = row.Number(1);
        }
        index.Execute("DELETE FROM repeats WHERE id=?", id);
        Revision++;
        if (group == 0) return;
        var previous = Previous(group, time, id);
        UpdatePrevious(Next(group, time, id), previous.Id, previous.Time);
    }

    private (long Id, long Time) Previous(long group, long time, long id) =>
        Neighbour("SELECT id,started FROM repeats WHERE group_id=? AND (started,id)<(?,?) ORDER BY started DESC,id DESC LIMIT 1", group, time, id);

    private (long Id, long Time) Next(long group, long time, long id) =>
        Neighbour("SELECT id,started FROM repeats WHERE group_id=? AND (started,id)>(?,?) ORDER BY started,id LIMIT 1", group, time, id);

    private (long Id, long Time) Neighbour(string sql, long group, long time, long id)
    {
        using var row = index.Query(sql, group, time, id);
        return row.Next() ? (row.Number(0), row.Number(1)) : default;
    }

    private void UpdatePrevious((long Id, long Time) next, long previous, long previousTime)
    {
        if (next.Id == 0) return;
        index.Execute("UPDATE repeats SET state=?,previous=?,ticks=? WHERE id=?",
            (int)(previous == 0 ? RequestRepeatState.First : RequestRepeatState.Repeated),
            previous, previous == 0 ? 0 : next.Time - previousTime, next.Id);
    }

    public void Dispose()
    {
        index.Dispose();
        journal.Dispose();
    }
}
