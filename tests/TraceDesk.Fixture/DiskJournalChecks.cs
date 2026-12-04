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
                CaptureTools.WriteHar(Stream.Null,rows);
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
            await using var empty=new TraceSession(directory.FullName);
            Check(empty.Snapshot().Length==0,"очищенная история после перезапуска");
            Console.WriteLine("PASS journal: byte quota, pin, settings, WebSocket, removal and clear across restarts");
        }
        finally { directory.Delete(true); }
    }
}
