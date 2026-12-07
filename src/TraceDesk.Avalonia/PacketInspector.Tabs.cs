using Avalonia.Controls;

namespace TraceDesk.Avalonia;

public sealed partial class PacketInspector
{
    private Dictionary<string, bool> tabVisibility = new(StringComparer.Ordinal);

    internal void ConfigureTabVisibility(Dictionary<string, bool> settings, Action<Dictionary<string, bool>> save)
    {
        tabVisibility = new(settings, StringComparer.Ordinal);
        foreach (var tab in Tabs.Items.OfType<TabItem>())
        {
            var menu = new ContextMenu();
            menu.Opening += (_, _) =>
            {
                var available = Tabs.Items.OfType<TabItem>().Where(IsTabAvailable).ToArray();
                int visibleCount = available.Count(item => item.IsVisible);
                menu.ItemsSource = available.Select(item =>
                {
                    var option = new MenuItem
                    {
                        Header = item.Header,
                        ToggleType = MenuItemToggleType.CheckBox,
                        IsChecked = item.IsVisible,
                        IsEnabled = !item.IsVisible || visibleCount > 1
                    };
                    option.Click += (_, _) =>
                    {
                        string key = TabVisibilityKey(item);
                        bool visible = !item.IsVisible;
                        if (visible == TabVisibleByDefault(item)) tabVisibility.Remove(key);
                        else tabVisibility[key] = visible;
                        RefreshTabVisibility();
                        save(new(tabVisibility, StringComparer.Ordinal));
                    };
                    return option;
                }).ToArray();
            };
            tab.ContextMenu = menu;
        }
        RefreshTabVisibility();
    }

    private bool IsTabAvailable(TabItem tab) =>
        tab == SocketTab ? socketHistory is not null :
        tab == ImageTab ? imageExchange is not null :
        tab == TimingTab || tab == QueryTab ? response :
        previewExchange?.IsWebSocket != true || tab != BodyTab && tab != TreeTab && tab != ParametersTab;

    private bool IsImageBodyTab(TabItem tab) => imageExchange is not null && (tab == BodyTab || tab == TreeTab);

    private string TabVisibilityKey(TabItem tab) => IsImageBodyTab(tab) ? $"Image:{tab.Name}" : tab.Name!;

    private bool TabVisibleByDefault(TabItem tab) => !journalLayout || !IsImageBodyTab(tab);

    private void RefreshTabVisibility(TabItem? preferred = null)
    {
        var tabs = Tabs.Items.OfType<TabItem>().ToArray();
        var visible = tabs.Where(tab => IsTabAvailable(tab) &&
            tabVisibility.GetValueOrDefault(TabVisibilityKey(tab), TabVisibleByDefault(tab))).ToHashSet();
        if (visible.Count == 0) visible.Add(imageExchange is null ? HeadersTab : ImageTab);

        foreach (var tab in visible) tab.IsVisible = true;
        if (preferred is not null && visible.Contains(preferred))
            Tabs.SelectedItem = preferred;
        else if (Tabs.SelectedItem is not TabItem selected || !visible.Contains(selected))
            Tabs.SelectedItem = visible.Contains(ImageTab) ? ImageTab :
                visible.Contains(BodyTab) ? BodyTab : tabs.First(visible.Contains);
        var first = tabs.First(visible.Contains);
        var last = tabs.Last(visible.Contains);
        foreach (var tab in tabs)
        {
            if (!visible.Contains(tab)) tab.IsVisible = false;
            tab.Classes.Set("firstPacketTab", tab == first);
            tab.Classes.Set("lastPacketTab", tab == last);
        }
        UpdateHeading();
    }
}
