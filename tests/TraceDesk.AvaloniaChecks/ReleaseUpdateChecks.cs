using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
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
            new("v0.1.0-alpha.10", prerelease: true, assets:
            [
                new("TraceDesk-0.1.0-alpha.10-osx-arm64.zip", 10, "sha256:" + new string('a', 64)),
                new("TraceDesk-0.1.0-alpha.10-win-x64.zip", 20, "sha256:" + new string('b', 64))
            ]),
            new("0.2.0", draft: true),
            new("nightly")
        ]));
        var update = await new ReleaseUpdateCheck(alpha, "win-x64").FindAsync("0.1.0-alpha.2+local");
        if (update?.Page.AbsoluteUri != "https://github.com/petrovsmile-stack/TraceDesk-releases/releases/tag/v0.1.0-alpha.10")
            throw new InvalidOperationException("The alpha build must find the highest published alpha version.");
        if (update.Package is not { Size: 20 } package || package.Sha256 != new string('b', 64) ||
            !package.Download.AbsoluteUri.EndsWith("/v0.1.0-alpha.10/TraceDesk-0.1.0-alpha.10-win-x64.zip", StringComparison.Ordinal))
            throw new InvalidOperationException("The update must select the ZIP and checksum for the active architecture.");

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

    internal static void CheckStartup(MainWindow owner, Action<Func<bool>> wait)
    {
        const string title = "Доступно обновление TraceDesk";
        Window? Prompt() => owner.OwnedWindows.SingleOrDefault(window => window.Title == title && window.IsVisible);

        void CompleteCheck(GitHubReply reply)
        {
            using var http = new HttpClient(reply);
            var check = owner.CheckForUpdatesOnStartupAsync(new ReleaseUpdateCheck(http));
            wait(() => check.IsCompleted);
            check.GetAwaiter().GetResult();
        }

        CompleteCheck(new GitHubReply([]));
        CompleteCheck(new GitHubReply([], HttpStatusCode.ServiceUnavailable));
        if (Prompt() is not null)
            throw new InvalidOperationException("A startup check without an update must stay silent.");

        var existingDialog = new Window { Title = "Справка", Content = new TextBlock { Text = "Справка" } };
        _ = existingDialog.ShowDialog(owner);
        try
        {
            CompleteCheck(new GitHubReply([new("99.0.0")]));
            if (Prompt() is not null)
                throw new InvalidOperationException("The update prompt must wait for the other dialog to close.");
        }
        finally { existingDialog.Close(); }

        wait(() => Prompt() is not null);
        var prompt = Prompt()!;
        try
        {
            if (!prompt.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "Доступна версия 99.0.0.") ||
                !prompt.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, "Открыть релиз на GitHub")))
                throw new InvalidOperationException("The startup prompt must show the new version and the release action.");
        }
        finally { prompt.Close(); }

        Console.WriteLine("Startup update prompt checks passed.");
    }

    internal static void CheckConfirmations(MainWindow owner, Action<Func<bool>> wait)
    {
        const string offerTitle = "Доступно обновление TraceDesk";
        const string installTitle = "Архив обновления скачан";
        var page = new Uri("https://github.com/petrovsmile-stack/TraceDesk-releases/releases/tag/99.0.0");
        var update = new ReleaseUpdateCheck.UpdateRelease("99.0.0", page, new UpdatePackage(page, 1024, new string('a', 64)));

        void Press(string title, string name)
        {
            var window = owner.OwnedWindows.Single(w => w.Title == title && w.IsVisible);
            window.GetVisualDescendants().OfType<Button>().Single(button => button.IsVisible && Equals(button.Content, name))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        var skipDownload = owner.OfferDownloadAsync(update, canInstall: true);
        Press(offerTitle, "Позже");
        wait(() => skipDownload.IsCompleted);
        if (skipDownload.GetAwaiter().GetResult() is not null)
            throw new InvalidOperationException("Skipping the download must not authorize it.");

        var download = owner.OfferDownloadAsync(update, canInstall: true);
        Press(offerTitle, "Скачать обновление");
        wait(() => download.IsCompleted);
        if (download.GetAwaiter().GetResult() != update || owner.OwnedWindows.Any(w => w.Title == installTitle && w.IsVisible))
            throw new InvalidOperationException("Downloading must require a separate installation decision.");

        var skipInstall = owner.ConfirmInstallationAsync(update.Tag);
        Press(installTitle, "Позже");
        wait(() => skipInstall.IsCompleted);
        if (skipInstall.GetAwaiter().GetResult() || !owner.IsVisible)
            throw new InvalidOperationException("Deferring installation must leave TraceDesk open.");

        var install = owner.ConfirmInstallationAsync(update.Tag);
        Press(installTitle, "Установить и перезапустить");
        wait(() => install.IsCompleted);
        if (!install.GetAwaiter().GetResult()) throw new InvalidOperationException("The install button must confirm replacement.");
        Console.WriteLine("Separate update confirmations passed.");
    }

    private sealed record Release(string tag_name, bool prerelease = false, bool draft = false, Asset[]? assets = null);
    private sealed record Asset(string name, long size, string digest);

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
