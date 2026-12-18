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

            await CheckOptions(new(IgnoreBody: true, IgnoreQuery: false), 3, 0);
            await CheckOptions(new(IgnoreBody: false, IgnoreQuery: true), 2, 5);
            await CheckOptions(new(IgnoreBody: true, IgnoreQuery: true), 2, 3);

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
            session.Import([
                Entry(24, address), Entry(25, address + "%3Fa=1"), Entry(26, "https://other.test/items"),
                Entry(27, address + "?page=2&size=10", "longer body")
            ]);
            using var relaxed = new RequestRepeatIndex(session.JournalPath, new(IgnoreBody: true, IgnoreQuery: true));
            await Drain(relaxed);
            if (relaxed.Read(16).PreviousId != 15 || relaxed.Read(17).State != RequestRepeatState.First ||
                relaxed.Read(18).State != RequestRepeatState.First || relaxed.Read(19).PreviousId != 16)
                throw new Exception("Ignoring body and query must retain the host and the exact encoded path.");
            Console.WriteLine("PASS repeat intervals: full URL and body, history, late rows, deletion, tie breaking, and reset.");

            async Task Apply()
            {
                var (reset, added, removed) = session.TakeViewChanges();
                index.Observe(reset, added, removed);
                await Drain();
            }

            async Task CheckOptions(RequestRepeatOptions options, long previousForOne, long previousForTwo)
            {
                using var custom = new RequestRepeatIndex(session.JournalPath, options);
                await Drain(custom);
                if (custom.Read(1).PreviousId != previousForOne || custom.Read(2).PreviousId != previousForTwo ||
                    custom.Read(4).State != RequestRepeatState.First || custom.Read(9).State != RequestRepeatState.NotApplicable ||
                    custom.Read(8).State != (options.IgnoreBody ? RequestRepeatState.Repeated : RequestRepeatState.Incomplete))
                    throw new Exception($"Unexpected repeat groups for {options}.");
            }

            async Task Drain(RequestRepeatIndex? target = null)
            {
                target ??= index;
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (target.HasWork)
                {
                    target.Advance(deadline.Token);
                    if (target.HasWork) await Task.Delay(10, deadline.Token);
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
