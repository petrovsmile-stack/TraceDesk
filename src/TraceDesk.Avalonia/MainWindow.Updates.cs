using Avalonia.Controls;
using Avalonia.Interactivity;
using System.Diagnostics;
using System.Text.Json;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private static readonly ReleaseUpdateCheck UpdateCheck = new(new HttpClient());

    private async void CheckForUpdates(object? sender, RoutedEventArgs e)
    {
        if (!CheckForUpdatesMenu.IsEnabled) return;
        CheckForUpdatesMenu.IsEnabled = false;
        try
        {
            using var cancellation = new CancellationTokenSource();
            var status = Note("Проверяем обновления…");
            var content = new StackPanel
            {
                Width = 340, Spacing = 8, Children = { Label($"Установленная версия {AppVersion}"), status }
            };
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
        try
        {
            var update = await UpdateCheck.FindAsync(AppVersion, cancellationToken);
            if (cancellationToken.IsCancellationRequested) return;
            if (update is null)
            {
                status.Text = "Обновлений нет.";
                return;
            }

            status.Text = $"Доступна версия {update.Tag}.";
            var launchStatus = Note();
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
            launchStatus.IsVisible = false;
            content.Children.Add(openRelease);
            content.Children.Add(launchStatus);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidDataException or OperationCanceledException)
        {
            Trace.TraceError("Could not check for TraceDesk updates: {0}", ex);
            Message(status, "Не удалось проверить обновления. Попробуйте ещё раз позже.", "Error");
        }
    }
}
