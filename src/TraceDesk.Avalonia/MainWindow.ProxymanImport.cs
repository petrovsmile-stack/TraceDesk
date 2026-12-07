using Avalonia.Controls;
using Avalonia;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private Task? pendingProfileImport;

    private async void ImportProxyman(object? sender, RoutedEventArgs args)
    {
        try
        {
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string path = Path.Combine(roaming, "Proxyman");
            var profile = string.IsNullOrEmpty(roaming) ? null : await Task.Run(() => ProxymanProfile.ReadIfPresent(path));
            if (closing) return;
            if (profile == null)
            {
                var selected = await PickProxymanFolder(StorageProvider, roaming);
                if (selected == null || closing) return;
                path = selected;
                profile = await Task.Run(() => ProxymanProfile.Read(path));
                if (closing) return;
            }
            await PreviewProxyman(profile, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or InvalidDataException)
        {
            Feedback.Text = $"Импорт Proxyman: {ex.Message}";
        }
    }

    private static async Task<string?> PickProxymanFolder(IStorageProvider provider, string start)
    {
        var folders = await provider.OpenFolderPickerAsync(new()
        {
            Title = "Выберите папку профиля Proxyman",
            SuggestedStartLocation = Directory.Exists(start) ? await provider.TryGetFolderFromPathAsync(start) : null
        });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task PreviewProxyman(ProxymanProfile profile, string path)
    {
        bool loading = false, finished = false;
        var body = new StackPanel { Width = Math.Clamp(ClientSize.Width - 64, 420, 920), Spacing = 8 };
        var header = new DockPanel { LastChildFill = true };
        var change = new Button { Content = "Сменить папку…", Classes = { "tool" } };
        DockPanel.SetDock(change, Dock.Right);
        header.Children.Add(change);
        var location = Note(path);
        header.Children.Add(location);
        body.Children.Add(header);
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch, Height = Math.Clamp(ClientSize.Height - 200, 240, 520) };
        body.Children.Add(host);
        var error = Note();
        body.Children.Add(error);
        change.Click += (_, _) => LoadProfile(true);
        host.Content = new ProxymanImportOptions(profile, () => LoadProfile(false));

        async void LoadProfile(bool choose)
        {
            if (loading || finished || TopLevel.GetTopLevel(body) is not { } dialog) return;
            loading = true;
            change.IsEnabled = host.IsEnabled = false;
            try
            {
                string? selected = choose ? await PickProxymanFolder(dialog.StorageProvider, path) : path;
                if (selected == null || finished) return;
                var loaded = await Task.Run(() => ProxymanProfile.Read(selected));
                if (finished) return;
                host.Content = new ProxymanImportOptions(loaded, () => LoadProfile(false));
                path = selected;
                location.Text = path;
                error.Text = "";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or InvalidDataException)
            {
                error.Text = $"Профиль не загружен. Сохранён текущий выбор. {ex.Message}";
            }
            finally
            {
                loading = false;
                change.IsEnabled = host.IsEnabled = true;
            }
        }

        bool accepted = await Dialog("Импорт настроек Proxyman", body, "Импортировать", validate: () =>
        {
            if (loading) return false;
            if (host.Content is ProxymanImportOptions { HasSelection: true }) return true;
            error.Text = "Выберите данные для импорта.";
            return false;
        });
        finished = true;
        if (!accepted) return;
        var options = (ProxymanImportOptions)host.Content!;
        profile = options.Profile;
        if (closing || pendingProfileImport != null) return;
        pendingProfileImport = ApplySelection();
        try { await pendingProfileImport; }
        finally { pendingProfileImport = null; }

        async Task ApplySelection()
        {
            bool takeBp = options.Breakpoints.IsChecked == true, takeScripts = options.Scripts.IsChecked == true, takeMaps = options.Maps.IsChecked == true;
            int count = await Task.Run(() => session.Rules.ImportRules(profile, takeBp, takeScripts, takeMaps, options.SkippedMaps));
            var updated = journalConfig with
            {
                PinnedHosts = Merge(journalConfig.PinnedHosts, options.Hosts(ProxymanProfile.HostList.Pinned), options.Pinned),
                IncludeHosts = Merge(journalConfig.IncludeHosts, options.Hosts(ProxymanProfile.HostList.Include), options.Include),
                ExcludeHosts = Merge(journalConfig.ExcludeHosts, options.Hosts(ProxymanProfile.HostList.Exclude), options.Exclude),
                IncludeHostsEnabled = options.Include.IsChecked == true && journalConfig.IncludeHosts.Length == 0
                    ? profile.IncludeEnabled ?? journalConfig.IncludeHostsEnabled : journalConfig.IncludeHostsEnabled,
                ExcludeHostsEnabled = options.Exclude.IsChecked == true && journalConfig.ExcludeHosts.Length == 0
                    ? profile.ExcludeEnabled ?? journalConfig.ExcludeHostsEnabled : journalConfig.ExcludeHostsEnabled
            };
            if (options.Include.IsChecked == true || options.Exclude.IsChecked == true || options.Pinned.IsChecked == true)
            {
                WriteJournalConfiguration(updated);
                journalConfig = updated;
                SetJournalHostPolicy();
                RefreshSources();
            }
            if (options.Https.IsChecked == true) session.SetInspectHosts(session.InspectHosts.Concat(profile.Https));
            var preferences = settings with { Port = options.Port.IsChecked == true ? profile.Port!.Value : settings.Port,
                Wrap = options.Wrap.IsChecked == true ? profile.Wrap!.Value : settings.Wrap };
            bool restart = session.Running && session.Port != preferences.Port && options.Port.IsChecked == true;
            if (preferences != settings)
            {
                WritePreferences(preferences);
                settings = preferences;
                UpdateWrap();
            }
            UpdateCaptureStatus();
            Feedback.Text = $"Импорт завершён. Добавлено правил: {count}." + (restart ? " Новый порт применится при следующем запуске захвата." : "");
        }

        static string[] Merge(string[] existing, IEnumerable<string> values, CheckBox choice) => choice.IsChecked == true
            ? existing.Union(values, StringComparer.OrdinalIgnoreCase).ToArray() : existing;
    }
}
