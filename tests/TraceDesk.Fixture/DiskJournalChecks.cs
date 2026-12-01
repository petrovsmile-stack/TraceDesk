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
                restored.Import([Entry("big1",new byte[450000]),Entry("big2",new byte[450000]),Entry("ws",history:history)]);
                var trimmed=restored.Snapshot();
                Check(trimmed.Any(x=>x.Id==1) && trimmed.All(x=>x.Path!="/big1") && trimmed.Any(x=>x.Path=="/big2") &&
                    new FileInfo(restored.JournalPath).Length<=1_000_000,"фактическая квота размера, закрепление, новые записи");
                restored.Remove(trimmed.Single(x=>x.Path=="/big2").Id);
            }
            await using(var restored=new TraceSession(directory.FullName))
            {
                var rows=restored.Snapshot();
                Check(restored.JournalLimits==new JournalLimits(8,1) && rows.All(x=>x.Path!="/big2") &&
                    rows[^1].Socket!.ReadSince(-1)!.Value.Messages.Single().Content=="ok","удаление, лимиты и история WSS после перезапуска");
                long last=rows[^1].Id;
                restored.Clear();
                restored.Import([Entry("after-clear")]);
                Check(restored.Snapshot().Single().Id>last,"новый запрос после очистки");
                restored.Clear();
            }
            await using var empty=new TraceSession(directory.FullName);
            Check(empty.Snapshot().Length==0,"очищенная история после перезапуска");
            Console.WriteLine("PASS journal: byte quota, pin, settings, WebSocket, removal and clear across restarts");
        }
        finally { directory.Delete(true); }
    }
}
