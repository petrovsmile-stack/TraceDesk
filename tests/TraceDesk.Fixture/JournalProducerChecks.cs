using System.Net;
using TraceDesk.Core;

internal static class JournalProducerChecks
{
    internal static async Task Run(string root)
    {
        using var certificates = new Certificates(root);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sixteen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var excluded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int buffered = 0, bypass = 0;
        await using var proxy = new ProxyTransport(certificates, _ => false, async (request, token) =>
        {
            if (request.Url.EndsWith("/hold"))
            {
                if (new Uri(request.Url).Host == "capture.test")
                {
                    if (Interlocked.Increment(ref buffered) == 16) sixteen.SetResult();
                }
                else if (Interlocked.Increment(ref bypass) == 20) excluded.SetResult();
                await release.Task.WaitAsync(token);
            }
            return new Packet { Status = 200 };
        }, (_, _, _) => { });
        proxy.RecordsHost = host => host == "capture.test";
        proxy.Start(0);
        using var client = new HttpClient(new SocketsHttpHandler
        {
            Proxy = new WebProxy("http://127.0.0.1:" + proxy.Port), UseProxy = true
        });
        async Task Post(string host)
        {
            using var content = new ByteArrayContent([1]);
            using var response = await client.PostAsync("http://" + host + "/hold", content);
            response.EnsureSuccessStatusCode();
        }
        var pending = Enumerable.Range(0, 20).Select(_ => Post("bypass.test")).ToList();
        try
        {
            await excluded.Task.WaitAsync(TimeSpan.FromSeconds(15));
            pending.AddRange(Enumerable.Range(0, 20).Select(_ => Post("capture.test")));
            await sixteen.Task.WaitAsync(TimeSpan.FromSeconds(15));
            using var probe = await client.GetAsync("http://bypass.test/probe").WaitAsync(TimeSpan.FromSeconds(5));
            if (!probe.IsSuccessStatusCode || Volatile.Read(ref buffered) != 16)
                throw new Exception("Capture admission did not bound buffered producers independently of excluded requests");
        }
        finally
        {
            release.TrySetResult();
            await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(15));
        }
        if (buffered != 20) throw new Exception("Backpressure lost waiting requests");
        Console.WriteLine("PASS journal producer budget: 20 bypass uploads, 20 captured uploads, independent traffic, lossless drain");
    }
}
