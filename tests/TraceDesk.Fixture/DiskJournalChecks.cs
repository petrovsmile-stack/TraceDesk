using System.Diagnostics;
using TraceDesk.Core;

internal static class DiskJournalChecks
{
    internal static async Task Run()
    {
        var directory = Directory.CreateTempSubdirectory("tracedesk-history-");
        try
        {
            var now = DateTimeOffset.UtcNow;
            JournalImport.Entry Entry(string path, byte[]? body = null, SocketHistory? history = null) =>
                new(new Packet { Url="https://example.test/"+path, Method="POST", Headers=[new("X-Example","one"),new("X-Example","two")] },
                    new Packet { Status=200, Body=body ?? [] }, now, 12, history);
            static void Check(bool ok,string label) { if (!ok) throw new Exception(label); }
            await CheckBodyLimit(directory.FullName);
            await CheckOwnershipAndHar(directory.FullName);
            await CheckExportSnapshot(directory.FullName);
            await JournalProducerChecks.Run(directory.FullName);
            await CheckReproductionSteps(directory.FullName);
            await CheckSelectiveCleanup(directory.FullName);
            CheckMixedBatch(directory.FullName);
            var timer=Stopwatch.StartNew();
            await using(var session=new TraceSession(directory.FullName))
            {
                Check(session.JournalLimits==new JournalLimits(100_000,1000),"новые лимиты по умолчанию");
                session.Import([Entry("keep",[0,255,1])]);
                session.Annotate(session.Snapshot().Single(),true,"заметка","#123456");
                session.Import(Enumerable.Range(0,100_000).Select(i=>Entry("row/"+i)));
                var rows=session.Snapshot();
                Check(rows.Length==100_000 && rows[0].Id==1 && rows[1].Id==3 && rows[^1].Id==100001,"вытеснение при 100001 записи");
            }
            await using(var restored=new TraceSession(directory.FullName))
            {
                var rows=restored.Snapshot();
                Check(rows.Length==100000 && rows[0].Pinned && rows[0].Comment=="заметка" && rows[0].Color=="#123456" &&
                    rows[0].Response.Body.SequenceEqual(new byte[]{0,255,1}) && rows[0].Request.Headers.Count==2 &&
                    rows[^1].Request.Url.EndsWith("99999"),"восстановление индекса и выборочное чтение содержимого");
                Console.WriteLine($"PASS journal: 100,001 inserts, quota, reopen and details in {timer.Elapsed.TotalSeconds:F1}s");
                restored.WriteHar(Stream.Null);
                Console.WriteLine("PASS journal: HAR export of 100,000 restored entries");
                restored.ConfigureJournal(new(8,1));
                Check(new FileInfo(restored.JournalPath).Length<=1_000_000 && restored.Snapshot().Length==8,"сжатие файла при уменьшении лимита");
                var history=new SocketHistory();
                history.Append(new(now,"От сервера","text",2,"ok"u8.ToArray()));
                history.Append(new(now,"От сервера","text",3,"end"u8.ToArray()));
                restored.Import([Entry("big1",new byte[550000]),Entry("big2",new byte[550000]),Entry("ws",history:history)]);
                var trimmed=restored.Snapshot();
                Check(trimmed.Any(x=>x.Id==1) && trimmed.All(x=>x.Path!="/big1") && trimmed.Any(x=>x.Path=="/big2") &&
                    new FileInfo(restored.JournalPath).Length<=1_000_000,"фактическая квота размера, закрепление, новые записи");
                restored.Remove(trimmed.Single(x=>x.Path=="/big2").Id);
            }
            await using(var restored=new TraceSession(directory.FullName))
            {
                var rows=restored.Snapshot();
                Check(restored.JournalLimits==new JournalLimits(8,1) && rows.All(x=>x.Path!="/big2") &&
                    rows[^1].Socket!.ReadSince(-1)!.Value.Messages.Length==2 &&
                    rows[^1].Socket!.ReadDelta(1)!.Value.Messages.Single().Content=="end" &&
                    rows[^1].Socket!.ReadDelta(2)==null,"удаление, лимиты и история WSS после перезапуска");
                long last=rows[^1].Id;
                restored.Clear();
                restored.Import([Entry("after-clear")]);
                Check(restored.Snapshot().Single().Id>last,"новый запрос после очистки");
                restored.Clear();
            }
            // Recreate the combined payload layout written by earlier releases.
            using (var db = new JournalDatabase(Path.Combine(directory.FullName, "journal.sqlite")))
            {
                db.Execute("PRAGMA auto_vacuum=FULL");
                db.Execute("INSERT INTO entries(id,meta) VALUES(?,?)", 100010,
                    System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { Id = 100010, Started = now,
                        Method = "POST", Url = "https://example.test/legacy", Status = 200 }));
                var old = new { Request = new { Headers = new[] { new Header("X-Legacy","yes") }, Body = "old request"u8.ToArray() },
                    Response = new { Headers = Array.Empty<Header>(), Body = "old response"u8.ToArray() },
                    Head = "POST /legacy HTTP/1.1", SeparateRawBody = "original"u8.ToArray() };
                db.Execute("INSERT INTO payloads VALUES(?,?)", 100010, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(old));
                db.Execute("UPDATE settings SET rows=1,last_id=100010");
            }
            await using (var legacy = new TraceSession(directory.FullName, backgroundIndex: true))
            {
                await legacy.IndexReady;
                var row = legacy.Snapshot().Single();
                Check(row.Request.Headers.Single().Value == "yes" && row.Request.Text == "old request" &&
                    row.Response.Text == "old response" && row.IncomingRequest!.Body.SequenceEqual("original"u8.ToArray()),
                    "legacy journal body, headers and original request");
                legacy.Clear();
            }
            using (var db = new JournalDatabase(Path.Combine(directory.FullName, "journal.sqlite")))
                Check(db.Number("PRAGMA auto_vacuum") == 2, "старый журнал переходит на инкрементальное освобождение страниц");
            await using var empty=new TraceSession(directory.FullName);
            Check(empty.Snapshot().Length==0,"очищенная история после перезапуска");
            Console.WriteLine("PASS journal: byte quota, pin, settings, WebSocket, removal and clear across restarts");
        }
        finally { directory.Delete(true); }
    }

    private static async Task CheckBodyLimit(string root)
    {
        var path = Directory.CreateDirectory(Path.Combine(root, "body-limit")).FullName;
        using (var db = new JournalDatabase(Path.Combine(path, "journal.sqlite")))
        {
            db.Execute("CREATE TABLE settings (key INTEGER PRIMARY KEY, requests INTEGER, mb INTEGER, last_id INTEGER, rows INTEGER)");
            db.Execute("INSERT INTO settings VALUES (1, 23, 100, 17, 0)");
        }
        var legacy = System.Text.Json.JsonSerializer.Deserialize<JournalLimits>("""{"Requests":23,"Megabytes":100}""")!;
        var larger = legacy with { BodyMebibytes = 2 };
        int size = 2 * JournalLimits.MiB;
        var entry = new JournalImport.Entry(
            new() { Method = "POST", Url = "https://example.test/limit", Body = new byte[size] },
            new() { Status = 200, Body = new byte[size + 1] }, DateTimeOffset.UtcNow, 1);
        await using (var session = new TraceSession(path))
        {
            if (session.JournalLimits != new JournalLimits(23, 100, 1) || session.JournalLimits != legacy)
                throw new Exception("Existing journals and settings files must default to 1 MiB per body");
            foreach (int value in new[] { 0, 65 })
            {
                try { session.ConfigureJournal(legacy with { BodyMebibytes = value }); throw new Exception("Invalid body limit accepted"); }
                catch (ArgumentOutOfRangeException) { }
            }
            session.Import([entry]);
            session.ConfigureJournal(larger);
            session.Import([entry]);
        }
        await using var reopened = new TraceSession(path);
        if (reopened.JournalLimits != larger || !reopened.TryConfigureJournal(legacy, allowTrim: false))
            throw new Exception("The body limit must persist and changing it must not require trimming");
        var rows = reopened.Snapshot();
        if (rows.Length != 2 || rows[0].Id != 18 || rows[0].Request.Body.Length != JournalLimits.MiB ||
            rows[0].Response.Body.Length != JournalLimits.MiB || !rows[0].RequestTruncated || !rows[0].ResponseTruncated ||
            rows[1].Request.Body.Length != size || rows[1].RequestTruncated || rows[1].Response.Body.Length != size ||
            rows[1].ResponseBytes != size + 1 || !rows[1].ResponseTruncated)
            throw new Exception("Changing the body limit altered previous captures or applied the wrong boundary");
        Console.WriteLine("PASS journal body limit: legacy settings, validation, import, independent limits and restart");
    }

    private sealed class EvictDuringExport(Action evict) : MemoryStream
    {
        private bool evicted;
        public override void Write(byte[] buffer, int offset, int count)
        {
            Once();
            base.Write(buffer, offset, count);
        }
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Once();
            base.Write(buffer);
        }
        private void Once()
        {
            if (evicted) return;
            evicted = true;
            evict();
        }
    }

    private static async Task CheckExportSnapshot(string root)
    {
        await using var session = new TraceSession(Path.Combine(root, "export-snapshot"));
        JournalImport.Entry Entry(string path) => new(new Packet { Method = "GET", Url = "https://example.test/" + path },
            new Packet { Status = 200, Body = new byte[64000] }, DateTimeOffset.UtcNow, 2);
        session.ConfigureJournal(new(3, 10));
        session.Import([Entry("one"), Entry("two"), Entry("three")]);
        var ids = session.Snapshot().Select(row => row.Id).Reverse().ToArray();
        using var output = new EvictDuringExport(() => session.Import([Entry("four"), Entry("five"), Entry("six")]));
        session.WriteHar(output, ids);
        output.Position = 0;
        var saved = JournalImport.ReadHar(output);
        if (session.Snapshot().Any(row => ids.Contains(row.Id)) ||
            !saved.Select(row => new Uri(row.Request.Url).AbsolutePath).SequenceEqual(["/three", "/two", "/one"]) ||
            saved.Any(row => row.Response.Body.Length != 64000))
            throw new Exception("HAR snapshot lost order, bodies or entries during eviction");
    }

    private static async Task CheckSelectiveCleanup(string root)
    {
        string profile = Path.Combine(root, "selective-cleanup");
        var cutoff = new DateTimeOffset(2026, 12, 7, 9, 30, 0, TimeSpan.FromHours(4));
        var step = new ReproductionStep("Тестовый шаг", cutoff.AddMinutes(-5), cutoff.AddMinutes(5), "example.test");
        JournalImport.Entry Entry(string path, DateTimeOffset started, string host = "example.test") =>
            new(new Packet { Url = $"https://{host}/{path}", Method = "GET" }, new Packet { Status = 200 }, started, 0);
        await using (var session = new TraceSession(profile, backgroundIndex: true))
        {
            session.AddReproductionStep(step);
            session.Import([Entry("boundary", cutoff.ToUniversalTime()), Entry("old", cutoff.AddSeconds(-1)),
                Entry("other-host", cutoff.AddSeconds(-1), "other.test"), Entry("pinned", cutoff.AddSeconds(-3))]);
            session.Annotate(session.Snapshot().Single(row => row.Path == "/pinned"), true, "", "");
            var preview = await JournalCleanupPreview.PrepareAsync(session, cutoff, step.Contains, default);
            if (preview.Ids.Length != 2 || preview.PinnedCount != 1)
                throw new Exception("Partial cleanup must preview the matching older entries and count pins");

            var pinned = session.Snapshot().Single(row => row.Path == "/pinned");
            session.Remove(pinned.Id);
            session.Import([Entry("late", cutoff.AddSeconds(-2))]);
            if (session.RemoveJournalEntries(preview.Ids) != 1 ||
                !session.Snapshot().Select(row => row.Path).ToHashSet().SetEquals(["/boundary", "/other-host", "/late"]))
                throw new Exception("Partial cleanup must remove only preview IDs that still exist");
        }
        await using var reopened = new TraceSession(profile);
        if (reopened.ClearJournalEntries() != 3 || reopened.Snapshot().Length != 0 ||
            !reopened.ReadReproductionSteps().SequenceEqual([step]))
            throw new Exception("Whole journal cleanup must preserve steps and report the persisted count");
        Console.WriteLine("PASS journal cleanup: strict cutoff, filter, pins, concurrent entries, deletion count, reopen and steps");
    }

    private static async Task CheckReproductionSteps(string root)
    {
        string profile = Path.Combine(root, "reproduction-steps");
        var start = DateTimeOffset.UtcNow;
        var end = start.AddSeconds(1);
        var step = new ReproductionStep("Промокод, попытка 2", start, end, "EXAMPLE.test");
        var empty = new ReproductionStep("Пустой шаг", end, end, null);
        JournalImport.Entry Entry(string url, DateTimeOffset time) =>
            new(new Packet { Url = url, Method = "GET" }, new Packet { Status = 200 }, time, 0);
        bool HasStepsTable(string path)
        {
            using var db = new JournalDatabase(path);
            return db.Number("SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='reproduction_steps')") != 0;
        }

        await using (var ordinary = new TraceSession(profile))
        {
            if (HasStepsTable(ordinary.JournalPath))
                throw new Exception("Opening an ordinary journal created the reproduction steps table");
            if (ordinary.ReadReproductionSteps().Length != 0 || HasStepsTable(ordinary.JournalPath))
                throw new Exception("Reading steps in an ordinary journal created the reproduction steps table");
            ordinary.Import([Entry("https://example.test/before-clear", start.AddTicks(-1))]);
            ordinary.Clear();
            if (ordinary.Snapshot().Length != 0 || HasStepsTable(ordinary.JournalPath))
                throw new Exception("Clearing an ordinary journal changed the reproduction steps schema");
            ordinary.Import([Entry("https://example.test/first-attempt", start.AddTicks(-1))]);
        }

        await using (var session = new TraceSession(profile))
        {
            if (session.ReadReproductionSteps().Length != 0 || session.Snapshot().Length != 1 || HasStepsTable(session.JournalPath))
                throw new Exception("Reopening an ordinary journal changed its records or the reproduction steps schema");
            session.AddReproductionStep(step);
            if (!HasStepsTable(session.JournalPath) || !session.ReadReproductionSteps().SequenceEqual(new[] { step }))
                throw new Exception("Saving the first step did not create its table and record");
            session.AddReproductionStep(empty);
            session.Import([
                Entry("https://example.test/on-start", start),
                Entry("https://other.test/in-window", start.AddMilliseconds(10)),
                Entry("https://example.test/on-end", end),
                Entry("https://example.test/late-response", end.AddTicks(-1))]);
            var rows = session.Snapshot();
            if (!rows.Where(step.Contains).Select(row => row.Path).SequenceEqual(new[] { "/on-start", "/late-response" }) ||
                rows.Any(empty.Contains))
                throw new Exception("A reproduction step lost its host, time boundaries, or late responses");
            session.ConfigureJournal(new(1, 1));
            if (session.Snapshot().Length != 1 || !session.ReadReproductionSteps().SequenceEqual(new[] { empty, step }))
                throw new Exception("Evicting exchanges must preserve the reproduction steps");
        }

        await using (var restored = new TraceSession(profile))
        {
            if (!restored.ReadReproductionSteps().SequenceEqual(new[] { empty, step }))
                throw new Exception("Reproduction steps did not survive reopening the journal");
            restored.Clear();
        }
        await using var cleared = new TraceSession(profile);
        if (cleared.ReadReproductionSteps().Length != 0 || cleared.Snapshot().Length != 0)
            throw new Exception("Clearing the journal did not remove the reproduction steps and exchanges");
        Console.WriteLine("PASS journal: lazy reproduction step storage, interval, retention, reopen and clear");
    }

    private static void CheckMixedBatch(string root)
    {
        string profile = Directory.CreateDirectory(Path.Combine(root, "mixed")).FullName;
        string path = Path.Combine(profile, "journal.sqlite");
        using (var old = new JournalDatabase(path))
        {
            old.Execute("PRAGMA auto_vacuum=FULL");
            old.Execute("CREATE TABLE events (id INTEGER REFERENCES entries(id) ON DELETE CASCADE, n INTEGER, cost INTEGER, data BLOB, PRIMARY KEY(id,n)) WITHOUT ROWID");
        }
        var binary = new SocketMessage(DateTimeOffset.UtcNow, "От сервера", "binary", 3, [0x00, 0xFF, 0x41]);
        var close = new SocketMessage(DateTimeOffset.UtcNow, "К серверу", "close", 2, [0x03, 0xE8]);
        Exchange Row(long id, SocketHistory? socket = null) => new()
        {
            Id = id,
            Request = new Packet { Url = $"https://example.test/{id}" },
            Response = new Packet { Status = socket != null ? 101 : 200 },
            Socket = socket
        };

        using (var journal = new DiskJournal(profile))
        {
            journal.Configure(new(2, 1));
            var written = journal.WriteBatch([
                new(Row(1), 0), new(Row(2, new SocketHistory()), 0),
                new(null, binary.Cost, Event: new(2, binary)), new(Row(3), 0),
                new(null, close.Cost, Event: new(2, close))]);
            if (!written.Rows.Select(row => row.Id).SequenceEqual(new long[] { 1, 2, 3 }) ||
                !written.Removed.SequenceEqual(new long[] { 1 }) || written.Totals[2] != 2)
                throw new Exception("A mixed journal batch lost its order, retention, or WebSocket total");
        }

        using (var old = new JournalDatabase(path))
            old.Execute("UPDATE events SET data=?,preview=NULL WHERE id=2 AND n=2",
                System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { close.Time, close.Direction, close.Kind, close.Size, close.Preview, close.Detail }));
        using var reopened = new DiskJournal(profile);
        var rows = reopened.ReadIndex();
        var history = rows[0].Socket?.ReadDelta(-1);
        if (!rows.Select(row => row.Id).SequenceEqual(new long[] { 2, 3 }) ||
            history is not { Total: 2, Dropped: 0, Messages: [var first, var second] } ||
            first.Content != binary.Content || second.Kind != "close" || second.Content != close.Content)
            throw new Exception("HTTP rows or WebSocket events were restored incorrectly after a mixed commit");
        Console.WriteLine("PASS journal: mixed HTTP and WebSocket commit, eviction, and reopen");
    }

    private static async Task CheckOwnershipAndHar(string root)
    {
        string profile = Path.Combine(root, "first");
        byte[] binary = [0xff, 0x80, 0, 0x41];
        await using (var first = new TraceSession(profile))
        {
            try
            {
                await using var conflicting = new TraceSession(profile);
                throw new Exception("Two writers opened the same journal");
            }
            catch (JournalInUseException) { }
            await using var other = new TraceSession(Path.Combine(root, "other"));
            var entry = new Exchange
            {
                Request = new Packet { Url = "https://example.test/bytes", Method = "POST", Body = binary },
                Response = new Packet { Status = 200, Body = binary, ResponseHeadersSent = true, TransferError = "partial" },
                RequestBytes = 17, ResponseBytes = 9
            };
            using var har = new MemoryStream();
            CaptureTools.WriteHar(har, [entry]);
            har.Position = 0;
            first.Import(JournalImport.ReadHar(har), "Сценарий.har");
            if (other.Snapshot().Length != 0) throw new Exception("Profiles share data");
        }
        await using var reopened = new TraceSession(profile);
        var row = reopened.Snapshot().Single();
        if (row.ImportedFileName != "Сценарий.har" || row.ClientApplication != null)
            throw new Exception("HAR filename was lost or restored as a client application");
        if (!row.Request.Body.SequenceEqual(binary) || !row.Response.Body.SequenceEqual(binary) ||
            row.RequestBytes != 17 || row.ResponseBytes != 9 || !row.RequestTruncated || !row.ResponseTruncated ||
            row.Response.ResponseHeadersSent != true || row.Response.TransferError != "partial")
            throw new Exception("Binary HAR roundtrip lost data or truncation metadata");
        try { CaptureTools.Replay(row, false); }
        catch (InvalidOperationException) when (row.RequestTruncated)
        {
            Console.WriteLine("PASS journal: independent writers, profile reopen, binary HAR roundtrip and replay guard");
            return;
        }
        throw new Exception("Truncated request was accepted for replay");
    }
}
