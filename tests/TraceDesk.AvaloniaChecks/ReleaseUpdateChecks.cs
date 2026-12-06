using System.Net;
using System.Net.Http.Json;
using TraceDesk.Avalonia;

internal static class ReleaseUpdateChecks
{
    internal static async Task RunAsync()
    {
        using var alpha = new HttpClient(new GitHubReply(
        [
            new("0.1.0-alpha.9", prerelease: true),
            new("0.1.0-alpha.2", prerelease: true),
            new("v0.1.0-alpha.10", prerelease: true),
            new("0.2.0", draft: true),
            new("nightly")
        ]));
        var update = await new ReleaseUpdateCheck(alpha).FindAsync("0.1.0-alpha.2+local");
        if (update?.Page.AbsoluteUri != "https://github.com/petrovsmile-stack/TraceDesk-releases/releases/tag/v0.1.0-alpha.10")
            throw new InvalidOperationException("The alpha build must find the highest published alpha version.");

        using var stable = new HttpClient(new GitHubReply(
        [
            new("0.3.0", prerelease: true),
            new("0.3.0-alpha.2"),
            new("0.2.0"),
            new("0.1.0")
        ]));
        var check = new ReleaseUpdateCheck(stable);
        if ((await check.FindAsync("0.1.0"))?.Tag != "0.2.0" || await check.FindAsync("0.2.0+local") is not null)
            throw new InvalidOperationException("Stable builds must only see newer stable versions.");
        using var graduation = new HttpClient(new GitHubReply([new("0.2.0")]));
        if ((await new ReleaseUpdateCheck(graduation).FindAsync("0.2.0-rc.1"))?.Tag != "0.2.0")
            throw new InvalidOperationException("Prerelease builds must be able to move to a stable version.");

        using var unavailable = new HttpClient(new GitHubReply([], HttpStatusCode.ServiceUnavailable));
        try { await new ReleaseUpdateCheck(unavailable).FindAsync("0.1.0"); }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            Console.WriteLine("Release update checks passed.");
            return;
        }

        throw new InvalidOperationException("A network error must be distinguishable from no updates.");
    }

    private sealed record Release(string tag_name, bool prerelease = false, bool draft = false);

    private sealed class GitHubReply(Release[] releases, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsoluteUri != "https://api.github.com/repos/petrovsmile-stack/TraceDesk-releases/releases?per_page=100&page=1"
                || request.Headers.UserAgent.ToString() != "TraceDesk")
                throw new InvalidOperationException("The update checker must request the TraceDesk release feed.");

            return Task.FromResult(new HttpResponseMessage(status) { Content = JsonContent.Create(releases) });
        }
    }
}
