using TraceDesk.Core;

internal static class RequestRepeatChecks
{
    internal static async Task Run()
    {
        var profile = Directory.CreateTempSubdirectory("tracedesk-repeat-check-");
        try
        {
            await using var session = new TraceSession(profile.FullName);
            var start = DateTimeOffset.UtcNow;
            const string address = "https://repeat.test/items";
            const string query = address + "?a=1";
            JournalImport.Entry Entry(int seconds, string url = query, string body = "A", string method = "POST", long? size = null) =>
                new(new() { Method = method, Url = url, Text = body }, new() { Status = 200 }, start.AddSeconds(seconds), 444, RequestBytes: size);

            session.Import([
                Entry(10), Entry(9, address + "?a=2"), Entry(8, body: "B"), Entry(7, method: "PUT"),
                Entry(2), Entry(4, body: "", method: "GET"), Entry(5, body: "", method: "GET"),
                Entry(6, size: 2), Entry(3, url: "https://repeat.test:443", body: "", method: "CONNECT"), Entry(10)
            ], "repeats.har");
            using var index = new RequestRepeatIndex(session.JournalPath);
            Check(1, RequestRepeatState.Pending);
            await Drain();
            Check(1, RequestRepeatState.Repeated, 5, 8);
            Check(2, RequestRepeatState.First);
            Check(3, RequestRepeatState.First);
            Check(4, RequestRepeatState.First);
            Check(5, RequestRepeatState.First);
            Check(7, RequestRepeatState.Repeated, 6, 1);
            Check(8, RequestRepeatState.Incomplete);
            Check(9, RequestRepeatState.NotApplicable);
            Check(10, RequestRepeatState.Repeated, 1, 0);

            _ = session.TakeViewChanges();
            session.Import([Entry(8)]);
            await Apply();
            Check(11, RequestRepeatState.Repeated, 5, 6);
            Check(1, RequestRepeatState.Repeated, 11, 2);

            session.Remove([11]);
            // Simulate a deletion notification lost when the view delta buffer overflows.
            _ = session.TakeViewChanges();
            var retained = session.Snapshot().Single(row => row.Id == 10);
            index.Observe(false, Enumerable.Repeat(retained, RequestRepeatIndex.MaxPendingChanges + 1).ToArray(), []);
            Check(10, RequestRepeatState.Repeated, 1, 0);
            Check(1, RequestRepeatState.Pending);
            await Drain();
            Check(11, RequestRepeatState.Pending);
            Check(1, RequestRepeatState.Repeated, 5, 8);
            session.Remove([5]);
            await Apply();
            Check(1, RequestRepeatState.First);

            session.Clear();
            session.Import([Entry(20)]);
            await Apply();
            Check(1, RequestRepeatState.Pending);
            Check(12, RequestRepeatState.First);
            string large = new string('x', JournalLimits.MiB) + "tail";
            session.ConfigureJournal(session.JournalLimits with { BodyMebibytes = 2 });
            session.Import([Entry(21, body: large), Entry(22, body: large)]);
            session.ConfigureJournal(session.JournalLimits with { BodyMebibytes = 1 });
            session.Import([Entry(23, body: large)]);
            await Apply();
            Check(13, RequestRepeatState.First);
            Check(14, RequestRepeatState.Repeated, 13, 1);
            Check(15, RequestRepeatState.Incomplete);
            Console.WriteLine("PASS repeat intervals: full URL and body, history, late rows, deletion, tie breaking, and reset.");

            async Task Apply()
            {
                var (reset, added, removed) = session.TakeViewChanges();
                index.Observe(reset, added, removed);
                await Drain();
            }

            async Task Drain()
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (index.HasWork)
                {
                    index.Advance(deadline.Token);
                    if (index.HasWork) await Task.Delay(10, deadline.Token);
                }
            }

            void Check(long id, RequestRepeatState state, long previous = 0, int seconds = 0)
            {
                var expected = new RequestRepeatInterval(state, previous, TimeSpan.FromSeconds(seconds).Ticks);
                if (index.Read(id) != expected) throw new Exception($"Repeat row #{id}: expected {expected}, got {index.Read(id)}.");
            }
        }
        finally { profile.Delete(true); }
    }
}
