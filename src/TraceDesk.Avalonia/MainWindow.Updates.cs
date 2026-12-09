using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using TraceDesk.Updates;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private static readonly HttpClient UpdateHttp = new();
    private static readonly ReleaseUpdateCheck UpdateCheck = new(UpdateHttp, UpdateBundle.Current?.Rid);
    private CancellationTokenSource? startupUpdateCheck;
    private ReleaseUpdateCheck.UpdateRelease? pendingStartupUpdate;
    private PreparedUpdate? preparedUpdate;
    private bool installUpdateOnClose;

    internal Task<bool> ShowUpdateFailureAsync(string log) => Dialog("Не удалось установить обновление TraceDesk",
        new TextBlock { Width = 400, TextWrapping = TextWrapping.Wrap, Text =
            $"Запущена прежняя версия. Подробности сохранены в журнале обновления.\n\n{log}" });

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
        _ = ShowUpdateAsync(update);
    }

    private async void CheckForUpdates(object? sender, RoutedEventArgs e)
    {
        startupUpdateCheck?.Cancel();
        pendingStartupUpdate = null;
        await ShowUpdateAsync();
    }

    private async Task ShowUpdateAsync(ReleaseUpdateCheck.UpdateRelease? update = null)
    {
        if (!CheckForUpdatesMenu.IsEnabled || closing) return;
        CheckForUpdatesMenu.IsEnabled = false;
        try
        {
            if (preparedUpdate is not null)
            {
                await OfferInstallationAsync();
                return;
            }

            var bundle = UpdateBundle.Current;
            var target = bundle?.Locate(Environment.ProcessPath);
            bool canInstall = bundle is not null && target is { } location && File.Exists(Path.Combine(location.Root, bundle.Updater));
            var available = await OfferDownloadAsync(update, canInstall);
            if (available?.Package is not { } archive || bundle is null || target is not { } install || closing) return;

            if (UpdateBundle.ContainsPath(install.Root, App.DataDirectory) || UpdateBundle.ContainsPath(install.Root, App.ProfileDirectory))
            {
                await Dialog("Обновление TraceDesk", Note("Папка приложения содержит данные профиля. Установите обновление вручную, сохранив данные."));
                return;
            }

            preparedUpdate = await DownloadUpdateAsync(available.Tag, archive, bundle, install);
            if (preparedUpdate is not null && !closing) await OfferInstallationAsync();
        }
        finally { CheckForUpdatesMenu.IsEnabled = true; }
    }

    internal async Task<ReleaseUpdateCheck.UpdateRelease?> OfferDownloadAsync(ReleaseUpdateCheck.UpdateRelease? update, bool canInstall)
    {
        using var cancellation = new CancellationTokenSource();
        var status = Note("Проверяем обновления…");
        var details = Note();
        details.IsVisible = false;
        var download = Button("Скачать обновление", null, primary: true);
        download.IsDefault = true;
        download.IsVisible = false;
        var release = Button("Открыть релиз на GitHub", null);
        release.IsVisible = false;
        var close = Button("Закрыть", null);
        close.IsCancel = true;
        var offer = UpdateWindow(update is null ? "Обновления TraceDesk" : "Доступно обновление TraceDesk",
            new StackPanel { Spacing = 8, Children = { Label($"Установленная версия {AppVersion}"), status, details } },
            release, close, download);
        offer.Closed += (_, _) => cancellation.Cancel();
        close.Click += (_, _) => offer.Close(false);
        download.Click += (_, _) => offer.Close(true);
        var dialog = WindowChrome.ShowDialog<bool>(offer, this, "Import");

        async Task<ReleaseUpdateCheck.UpdateRelease?> PopulateAsync()
        {
            var latest = update ?? await FindUpdateAsync(UpdateCheck, cancellation.Token, status);
            if (latest is null || cancellation.IsCancellationRequested) return null;
            status.Text = $"Доступна версия {latest.Tag}.";
            release.IsVisible = true;
            release.Click += async (_, _) =>
            {
                try { if (await Launcher.LaunchUriAsync(latest.Page)) return; }
                catch (Exception ex) { Trace.TraceError("Could not open the TraceDesk release page: {0}", ex); }
                Message(details, "Не удалось открыть страницу релиза.", "Error");
                details.IsVisible = true;
            };
            if (canInstall && latest.Package is { } package)
            {
                details.Text = $"Архив для вашей системы · {package.Size / (1024d * 1024d):N1} МиБ";
                details.IsVisible = true;
                download.IsVisible = true;
                close.Content = "Позже";
            }
            return latest;
        }

        var check = PopulateAsync();
        bool approved = await dialog;
        var available = await check;
        return approved ? available : null;
    }

    private async Task<PreparedUpdate?> DownloadUpdateAsync(string tag, UpdatePackage package, UpdateBundle bundle,
        (string Root, string Executable) install)
    {
        using var cancellation = new CancellationTokenSource();
        var status = Note("Скачиваем архив…");
        var progressBar = new ProgressBar { Minimum = 0, Maximum = 100 };
        var cancel = Button("Отмена", null);
        cancel.IsCancel = true;
        var window = UpdateWindow("Скачивание обновления TraceDesk",
            new StackPanel { Spacing = 8, Children = { Label($"Версия {tag}"), status, progressBar } }, cancel);
        cancel.Click += (_, _) => window.Close();
        window.Closed += (_, _) => cancellation.Cancel();
        var dialog = WindowChrome.ShowDialog(window, this, "Import");
        var progress = new Progress<int>(value =>
        {
            if (cancellation.IsCancellationRequested) return;
            progressBar.Value = value;
            status.Text = value == 100 ? "Проверяем и распаковываем архив…" : $"Скачано {value}%";
        });

        try
        {
            var downloader = new UpdateDownload(UpdateHttp);
            var prepared = await Task.Run(() => downloader.PrepareAsync(tag, package, bundle, install.Root, install.Executable,
                progress, cancellation.Token));
            if (cancellation.IsCancellationRequested)
            {
                prepared.Discard();
                return null;
            }
            window.Close();
            return prepared;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
        {
            Trace.TraceError("Could not prepare TraceDesk update: {0}", ex);
            if (window.IsVisible)
            {
                Message(status, ex is HttpRequestException or OperationCanceledException
                    ? "Не удалось скачать архив. Попробуйте ещё раз позже." : ex.Message, "Error");
                progressBar.IsVisible = false;
                cancel.Content = "Закрыть";
                await dialog;
            }
        }

        return null;
    }

    private async Task OfferInstallationAsync()
    {
        if (preparedUpdate is not { } update) return;
        if (await ConfirmInstallationAsync(update.Tag) && !closing)
        {
            installUpdateOnClose = true;
            Close();
        }
    }

    internal Task<bool> ConfirmInstallationAsync(string tag)
    {
        var install = Button("Установить и перезапустить", null, primary: true);
        var later = Button("Позже", null);
        later.IsCancel = true;
        var dialog = UpdateWindow("Архив обновления скачан", Note(
            $"Заменить текущую версию TraceDesk {AppVersion} на {tag}? Приложение закроется и запустится снова после установки."), later, install);
        install.Click += (_, _) => dialog.Close(true);
        later.Click += (_, _) => dialog.Close(false);
        return WindowChrome.ShowDialog<bool>(dialog, this, "Import");
    }

    private async Task<bool> FinishUpdateOnCloseAsync()
    {
        if (preparedUpdate is not { } update) return true;
        if (!installUpdateOnClose)
        {
            preparedUpdate = null;
            update.Discard();
            return true;
        }

        installUpdateOnClose = false;
        try
        {
            await update.StartInstallerAsync(App.ProfileDirectory);
            preparedUpdate = null;
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException)
        {
            Trace.TraceError("Could not start the TraceDesk updater: {0}", ex);
            Feedback.Text = $"Не удалось запустить установщик обновления. {ex.Message}";
            return false;
        }
    }

    private static Window UpdateWindow(string title, Control content, params Control[] buttons)
    {
        var actions = Row(buttons);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        return new Window
        {
            Title = title, CanResize = false, SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Width = 395, Margin = new Thickness(14), Spacing = 14, Children = { content, actions } }
        };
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
}
