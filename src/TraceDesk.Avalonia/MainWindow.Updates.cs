using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using System.Diagnostics;
using System.Text.Json;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private static readonly ReleaseUpdateCheck UpdateCheck = new(new HttpClient());
    private CancellationTokenSource? startupUpdateCheck;
    private ReleaseUpdateCheck.UpdateRelease? pendingStartupUpdate;

    internal async Task CheckForUpdatesOnStartupAsync(ReleaseUpdateCheck? releaseCheck = null)
    {
        using var cancellation = new CancellationTokenSource();
        startupUpdateCheck = cancellation;
        void Cancel(object? sender, EventArgs e) => cancellation.Cancel();
        Closed += Cancel;
        try
        {
            var update = await FindUpdateAsync(releaseCheck ?? UpdateCheck, cancellation.Token);
            if (update is null || cancellation.IsCancellationRequested) return;
            pendingStartupUpdate = update;
            ShowStartupUpdate();
        }
        finally
        {
            Closed -= Cancel;
            startupUpdateCheck = null;
        }
    }

    private void ShowStartupUpdate()
    {
        if (pendingStartupUpdate is not { } update || closing || !IsVisible) return;
        if (OwnedWindows.FirstOrDefault(window => window.IsVisible && window.IsDialog) is { } dialog)
        {
            dialog.Closed += (_, _) => Dispatcher.UIThread.Post(ShowStartupUpdate);
            return;
        }

        pendingStartupUpdate = null;
        var status = Note();
        var content = UpdateContent(status);
        AddReleaseOffer(content, status, update);
        _ = Dialog("Доступно обновление TraceDesk", content);
    }

    private async void CheckForUpdates(object? sender, RoutedEventArgs e)
    {
        if (!CheckForUpdatesMenu.IsEnabled) return;
        startupUpdateCheck?.Cancel();
        pendingStartupUpdate = null;
        CheckForUpdatesMenu.IsEnabled = false;
        try
        {
            using var cancellation = new CancellationTokenSource();
            var status = Note("Проверяем обновления…");
            var content = UpdateContent(status);
            var dialog = Dialog("Обновления TraceDesk", content);
            var check = ShowUpdateResultAsync(content, status, cancellation.Token);
            await dialog;
            cancellation.Cancel();
            await check;
        }
        finally { CheckForUpdatesMenu.IsEnabled = true; }
    }

    private async Task ShowUpdateResultAsync(StackPanel content, TextBlock status, CancellationToken cancellationToken)
    {
        var update = await FindUpdateAsync(UpdateCheck, cancellationToken, status);
        if (update is not null && !cancellationToken.IsCancellationRequested)
            AddReleaseOffer(content, status, update);
    }

    private static async Task<ReleaseUpdateCheck.UpdateRelease?> FindUpdateAsync(ReleaseUpdateCheck releaseCheck,
        CancellationToken cancellationToken, TextBlock? status = null)
    {
        try
        {
            var update = await releaseCheck.FindAsync(AppVersion, cancellationToken);
            if (update is null && status is not null && !cancellationToken.IsCancellationRequested)
                status.Text = "Обновлений нет.";
            return update;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidDataException or OperationCanceledException)
        {
            Trace.TraceError("Could not check for TraceDesk updates: {0}", ex);
            if (status is not null && !cancellationToken.IsCancellationRequested)
                Message(status, "Не удалось проверить обновления. Попробуйте ещё раз позже.", "Error");
        }

        return null;
    }

    private static StackPanel UpdateContent(TextBlock status) => new()
    {
        Width = 340, Spacing = 8, Children = { Label($"Установленная версия {AppVersion}"), status }
    };

    private void AddReleaseOffer(StackPanel content, TextBlock status, ReleaseUpdateCheck.UpdateRelease update)
    {
        status.Text = $"Доступна версия {update.Tag}.";
        var launchStatus = Note();
        launchStatus.IsVisible = false;
        var openRelease = Button("Открыть релиз на GitHub", async () =>
        {
            try
            {
                if (await Launcher.LaunchUriAsync(update.Page))
                {
                    launchStatus.IsVisible = false;
                    return;
                }
            }
            catch (Exception ex) { Trace.TraceError("Could not open the TraceDesk release page: {0}", ex); }

            Message(launchStatus, "Не удалось открыть страницу релиза.", "Error");
            launchStatus.IsVisible = true;
        }, primary: true);
        content.Children.Add(openRelease);
        content.Children.Add(launchStatus);
    }
}
