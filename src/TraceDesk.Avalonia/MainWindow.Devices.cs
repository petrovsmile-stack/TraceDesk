using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    // The device list covers the whole journal. Host, path and application counts cover the selected devices.
    private readonly Dictionary<string, int> deviceCounts = [];
    private readonly HashSet<string> selectedDevices = [];

    private static bool IsRemoteDevice(string id) => id is not ("" or ClientOrigin.Local);
    private bool MatchesDevice(string id) => selectedDevices.Count == 0 || selectedDevices.Contains(id);

    private string DeviceName(string id) => id switch
    {
        ClientOrigin.Local => "Этот компьютер",
        "" => "Устройство неизвестно",
        _ => journalConfig.DeviceNames.GetValueOrDefault(id, id)
    };

    private string DescribeDevices() => "Устройства: " + string.Join(", ", selectedDevices.Select(DeviceName));

    private void ClearSourceCounts()
    {
        hostCounts.Clear();
        pathCounts.Clear();
        changedPathHosts.Clear();
        appCounts.Clear();
    }

    private bool DeviceAvailable(string id) => id == ClientOrigin.Local || deviceCounts.ContainsKey(id);

    private bool SetDevices(IEnumerable<string> ids)
    {
        var next = ids.ToHashSet();
        if (selectedDevices.SetEquals(next)) return false;
        selectedDevices.Clear();
        selectedDevices.UnionWith(next);
        ClearSourceCounts();
        foreach (var item in entries.Values)
            if (MatchesDevice(item.DeviceId ?? ""))
                TrackSelectedSource(item, 1);
        // All host rows will be recreated from the new counts.
        changedPathHosts.Clear();
        return true;
    }

    private bool PruneDeviceSelection()
    {
        bool showDevices = deviceCounts.Keys.Any(IsRemoteDevice);
        JournalState Prune(JournalState state) =>
            state.Devices.Length == 0 || showDevices && state.Devices.All(DeviceAvailable)
                ? state
                : state with { Devices = showDevices ? state.Devices.Where(DeviceAvailable).ToArray() : [] };

        if (primaryJournalState != null) primaryJournalState = Prune(primaryJournalState);
        if (pendingJournalRestore != null) pendingJournalRestore = Prune(pendingJournalRestore);
        foreach (var tab in workTabs)
            if (tab.Page is JournalPane pane) pane.State = Prune(pane.State);
        return selectedDevices.Count > 0 && SetDevices(showDevices ? selectedDevices.Where(DeviceAvailable) : []);
    }

    private void PopulateDevices()
    {
        Devices.IsVisible = deviceCounts.Keys.Any(IsRemoteDevice);
        SelectedDevicesBadge.IsVisible = selectedDevices.Count > 0;
        SelectedDevicesCount.Text = selectedDevices.Count.ToString();
        ToolTip.SetTip(SelectedDevicesBadge, DescribeDevices());
        var rows = DeviceChoices.Children;
        if (!Devices.IsVisible)
        {
            rows.Clear();
            deviceBadges.Clear();
            return;
        }

        foreach (var key in deviceBadges.Keys.Where(key => !DeviceAvailable(key)).ToArray()) deviceBadges.Remove(key);
        var ids = deviceCounts.Keys.Where(IsRemoteDevice).Order().Prepend(ClientOrigin.Local);
        if (deviceCounts.ContainsKey("")) ids = ids.Append("");
        int index = 0;
        foreach (var id in ids)
        {
            string name = DeviceName(id);
            bool selected = selectedDevices.Contains(id);
            if (index < rows.Count && rows[index] is CheckBox existing && Equals(existing.Tag, id) &&
                existing.IsChecked == selected && AutomationProperties.GetName(existing) == name)
            {
                if (deviceBadges.TryGetValue(id, out var countLabel)) countLabel.Text = deviceCounts.GetValueOrDefault(id).ToString("N0");
                index++;
                continue;
            }
            var count = deviceBadges[id] = SourceCount(deviceCounts.GetValueOrDefault(id));
            var choice = SourceChoice(name, selected, count, symbol: SourceIcons.Glyph(id switch
            {
                ClientOrigin.Local => "Laptop", "" => "Help", _ => "Phone"
            }));
            choice.Tag = id;
            choice.Margin = new Thickness(SourceRowInset, 0, 0, 0);
            if (IsRemoteDevice(id))
            {
                ToolTip.SetTip(choice, name == id ? id : $"{name}\n{id}");
                var rename = new MenuItem { Header = "Переименовать…" };
                rename.Click += async (_, _) => await RenameDevice(id);
                choice.ContextMenu = new ContextMenu { Items = { rename } };
            }
            choice.IsCheckedChanged += (_, _) =>
            {
                SetDevices(choice.IsChecked == true ? selectedDevices.Append(id) : selectedDevices.Where(key => key != id));
                RefreshSources();
                ApplyFilters();
            };
            if (index < rows.Count) rows[index] = choice;
            else rows.Add(choice);
            index++;
        }
        while (rows.Count > index) rows.RemoveAt(rows.Count - 1);
    }

    private async Task RenameDevice(string id)
    {
        var input = ToolEditorUi.Input(journalConfig.DeviceNames.GetValueOrDefault(id, ""), "Имя устройства");
        input.MaxLength = 100;
        input.Watermark = id;
        input.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => { input.Focus(); input.SelectAll(); });
        var panel = new StackPanel { Spacing = 8, Children =
        {
            ToolEditorUi.Note($"IP-адрес: {id}"), input,
            ToolEditorUi.Note("Оставьте поле пустым, чтобы снова показывать IP-адрес.")
        } };
        if (!await Dialog("Переименовать устройство", panel, "Сохранить")) return;
        var names = new Dictionary<string, string>(journalConfig.DeviceNames);
        string value = input.Text?.Trim() ?? "";
        if (value.Length == 0 || value == id) names.Remove(id);
        else names[id] = value;
        Run(() =>
        {
            var updated = journalConfig with { DeviceNames = names };
            WriteJournalConfiguration(updated);
            journalConfig = updated;
            PopulateDevices();
            PublishJournalScope(DescribeJournalScope());
            UpdateEmptyJournal();
        });
    }
}
