using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private readonly HashSet<(string Host, string Path)> selectedPaths = [];
    private readonly HashSet<(string Host, string Path)> openedPaths = [];

    private readonly Dictionary<string, Dictionary<string, int>> pathCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> changedPathHosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Control> hostRows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Border> hostBadges = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, StackPanel> pathPanels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> hostGroupLabels = [];

    private void TrackPath(Exchange row, int delta)
    {
        if (!pathCounts.TryGetValue(row.Host, out var paths))
            pathCounts[row.Host] = paths = new(StringComparer.Ordinal);
        if (ChangeCount(paths, row.Path, delta)) changedPathHosts.Add(row.Host);
        if (paths.Count == 0) pathCounts.Remove(row.Host);
    }

    private void RefreshChangedPaths()
    {
        foreach (var host in changedPathHosts)
            if (pathPanels.TryGetValue(host, out var panel)) PopulatePaths(host, panel);
        changedPathHosts.Clear();
    }

    private void PopulatePaths(string host, StackPanel panel)
    {
        panel.Children.Clear();
        var paths = pathCounts.TryGetValue(host, out var counts) ? counts.Keys.AsEnumerable() : [];
        AddPaths(panel, host, "", paths.Concat(selectedPaths.Where(item => item.Host == host)
            .Select(item => item.Path)).Distinct(StringComparer.Ordinal).ToArray(), 1);
    }

    private static TextBlock SourceGroup(string label) => new() { Text = label, Classes = { "sourceGroup" } };

    private static CheckBox SourceChoice(string name, bool selected, Border? count = null, bool showFileIcon = false)
    {
        var caption = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        Control content = caption;
        if (showFileIcon)
        {
            var icon = new IconGlyph { Kind = "File", Width = 14, Height = 14 };
            icon.Bind(IconGlyph.ForegroundProperty, new DynamicResourceExtension("SideInk"));
            var row = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 5 };
            Add(row, icon, 0);
            Add(row, caption, 0, 1);
            content = row;
        }
        else if (count != null)
        {
            var row = new Grid { ColumnDefinitions = new("*,Auto") };
            Add(row, caption, 0);
            Add(row, count, 0, 1);
            content = row;
        }
        var choice = new CheckBox { Content = content, IsChecked = selected, Classes = { "sourceChoice" } };
        AutomationProperties.SetName(choice, name);
        ToolTip.SetTip(choice, name);
        return choice;
    }

    private static Grid SourceBranch(CheckBox choice, bool expanded, Action toggle, string title)
    {
        var chevron = new IconGlyph { Kind = "ChevronDown", Width = 14, Height = 14,
            RenderTransform = expanded ? null : new RotateTransform(-90) };
        var button = new Button { Content = chevron,
            Classes = { "sourceAction" }, MinWidth = 19, Padding = new Thickness(2) };
        button.Click += (_, _) => toggle();
        AutomationProperties.SetName(button, title);
        ToolTip.SetTip(button, title);
        var row = new Grid { ColumnDefinitions = new("Auto,*") };
        Add(row, button, 0);
        Add(row, choice, 0, 1);
        return row;
    }

    private void PopulateHosts(bool incremental = false)
    {
        if (!incremental)
        {
            hostRows.Clear();
            hostBadges.Clear();
            pathPanels.Clear();
        }
        var desired = new List<Control>();
        string search = HostSearch.Text?.Trim() ?? "";
        var pinned = journalConfig.PinnedHosts.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selectedHosts = hosts.Concat(selectedPaths.Select(path => path.Host)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var all = hostCounts.Keys.Concat(hosts).Concat(pinned).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(host => host.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(selectedHosts.Contains).ThenBy(host => host, StringComparer.OrdinalIgnoreCase).ToArray();
        AddGroup("Закреплённые", all.Where(pinned.Contains));
        AddGroup("В журнале", all.Where(host => !pinned.Contains(host)));

        var wanted = desired.ToHashSet();
        for (int i = HostChoices.Children.Count - 1; i >= 0; i--)
            if (!wanted.Contains(HostChoices.Children[i])) HostChoices.Children.RemoveAt(i);
        var retained = HostChoices.Children.ToHashSet();
        for (int i = 0; i < desired.Count; i++)
            if (i >= HostChoices.Children.Count || HostChoices.Children[i] != desired[i])
            {
                if (retained.Contains(desired[i])) HostChoices.Children.Remove(desired[i]);
                HostChoices.Children.Insert(i, desired[i]);
            }
        foreach (var host in hostRows.Keys.Where(host => !wanted.Contains(hostRows[host])).ToArray())
        {
            hostRows.Remove(host);
            hostBadges.Remove(host);
            pathPanels.Remove(host);
        }

        void AddGroup(string label, IEnumerable<string> values)
        {
            var group = values.ToArray();
            if (group.Length == 0) return;
            if (!hostGroupLabels.TryGetValue(label, out var header)) hostGroupLabels[label] = header = SourceGroup(label);
            desired.Add(header);
            foreach (string host in group)
            {
                if (hostRows.TryGetValue(host, out var existing)) { desired.Add(existing); continue; }
                var count = new Border
                {
                    Classes = { "hostCount" }, Margin = new Thickness(6, 0, 0, 0), IsVisible = journalConfig.ShowHostCounts,
                    Child = new TextBlock { Classes = { "mono" }, FontSize = 10, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center }
                };
                var choice = SourceChoice(host, hosts.Contains(host), count);
                choice.Classes.Add("hostChoice");
                hostBadges[host] = count;
                UpdateHostBadge(host);
                choice.ContextMenu = CreateHttpsHostMenu(host);
                choice.IsCheckedChanged += (_, _) =>
                {
                    if (choice.IsChecked == true) hosts.Add(host); else hosts.Remove(host);
                    ApplyFilters();
                    bool hadFocus = choice.IsFocused;
                    var focusMethod = choice.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Pointer;
                    Dispatcher.UIThread.Post(() =>
                    {
                        RefreshSources(incremental: true);
                        if (hadFocus && !choice.IsFocused) choice.Focus(focusMethod);
                    }, DispatcherPriority.Background);
                };
                if (!pinned.Contains(host)) { desired.Add(hostRows[host] = choice); continue; }
                var key = (host, "");
                bool expanded = openedPaths.Contains(key);
                var root = SourceBranch(choice, expanded, () =>
                {
                    if (!openedPaths.Add(key)) openedPaths.Remove(key);
                    PopulateHosts();
                }, expanded ? "Свернуть пути хоста" : "Показать пути хоста");
                if (!expanded) { desired.Add(hostRows[host] = root); continue; }
                var panel = pathPanels[host] = new StackPanel();
                PopulatePaths(host, panel);
                desired.Add(hostRows[host] = new StackPanel { Children = { root, panel } });
            }
        }
    }

    private void UpdateHostBadge(string host)
    {
        if (hostBadges.TryGetValue(host, out var badge) && badge.Child is TextBlock count)
            count.Text = hostCounts.GetValueOrDefault(host).ToString("N0");
    }

    private ContextMenu CreateHostSidebarMenu()
    {
        var menu = new ContextMenu();
        menu.Opening += (_, _) => menu.ItemsSource = new[] { CreateHostCountsMenuItem() };
        return menu;
    }

    private MenuItem CreateHostCountsMenuItem()
    {
        var item = new MenuItem();
        SetHostCountMenuState(item);
        item.Click += ToggleHostCounts;
        return item;
    }

    private void ToggleHostCounts(object? sender, RoutedEventArgs e)
    {
        journalConfig = journalConfig with { ShowHostCounts = !journalConfig.ShowHostCounts };
        UpdateHostCountVisibility();
        if (sender is MenuItem item && item != HostCountsMenu) SetHostCountMenuState(item);
        SaveJournalConfiguration();
    }

    private void UpdateHostCountVisibility()
    {
        AllHostsCount.IsVisible = journalConfig.ShowHostCounts;
        SetHostCountMenuState(HostCountsMenu);
        foreach (var badge in hostBadges.Values) badge.IsVisible = journalConfig.ShowHostCounts;
    }

    private void SetHostCountMenuState(MenuItem item)
    {
        bool shown = journalConfig.ShowHostCounts;
        item.Header = shown ? "Скрыть счётчики запросов по хостам" : "Показать счётчики запросов по хостам";
        IconGlyph.SetMenuIcon(item, shown ? "Eye" : "EyeOff");
    }

    private void AddPaths(StackPanel panel, string host, string parent, string[] paths, int depth)
    {
        if (depth > 100) return;
        var branches = paths.Where(path => path.StartsWith(parent + "/", StringComparison.Ordinal) && path.Length > parent.Length + 1)
            .GroupBy(path => path[(parent.Length + 1)..].Split('/', 2)[0], StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal);
        foreach (var branch in branches)
        {
            if (branch.Key.Length == 0) continue;
            string path = parent + "/" + branch.Key;
            var key = (host, path);
            bool children = branch.Any(value => value.Length > path.Length + 1);
            var choice = SourceChoice("/" + branch.Key, selectedPaths.Contains(key));
            choice.IsCheckedChanged += (_, _) =>
            {
                if (choice.IsChecked == true) selectedPaths.Add(key); else selectedPaths.Remove(key);
                ApplyFilters();
                Dispatcher.UIThread.Post(RefreshSources, DispatcherPriority.Background);
            };
            ToolTip.SetTip(choice, path);
            bool expanded = openedPaths.Contains(key);
            Control row = children ? SourceBranch(choice, expanded, () =>
            {
                if (!openedPaths.Add(key)) openedPaths.Remove(key);
                PopulateHosts();
            }, expanded ? "Свернуть вложенные пути" : "Показать вложенные пути") : choice;
            row.Margin = new Thickness(Math.Min(86, depth * 12), 0, 0, 0);
            panel.Children.Add(row);
            if (children && expanded) AddPaths(panel, host, path, branch.ToArray(), depth + 1);
        }
    }

    private void TogglePinnedHost(string host)
    {
        var set = journalConfig.PinnedHosts.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!set.Add(host)) set.Remove(host);
        journalConfig = journalConfig with { PinnedHosts = set.ToArray() };
        SaveJournalConfiguration();
        PopulateHosts();
    }

    private void SetJournalHostPolicy()
    {
        var include = (journalConfig.IncludeHostsEnabled ? journalConfig.IncludeHosts : []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var exclude = (journalConfig.ExcludeHostsEnabled ? journalConfig.ExcludeHosts : []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        session.IncludeInJournal = include.Count + exclude.Count == 0 ? null
            : host => !exclude.Contains(host) && (include.Count == 0 || include.Contains(host));
    }

    private void MarkJournalHost(string host, bool include)
    {
        var allowed = journalConfig.IncludeHosts.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var excluded = journalConfig.ExcludeHosts.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (include)
        {
            if (!allowed.Add(host)) allowed.Remove(host);
            excluded.Remove(host);
        }
        else
        {
            if (!excluded.Add(host)) excluded.Remove(host);
            allowed.Remove(host);
        }
        journalConfig = journalConfig with { IncludeHosts = allowed.ToArray(), ExcludeHosts = excluded.ToArray() };
        SetJournalHostPolicy();
        SaveJournalConfiguration();
    }

    private async void EditJournalHosts(object? sender, RoutedEventArgs e)
    {
        var include = Input(string.Join(Environment.NewLine, journalConfig.IncludeHosts));
        var exclude = Input(string.Join(Environment.NewLine, journalConfig.ExcludeHosts));
        var includeEnabled = new CheckBox { Content = "Включать в журнал", IsChecked = journalConfig.IncludeHostsEnabled };
        var excludeEnabled = new CheckBox { Content = "Исключать из журнала", IsChecked = journalConfig.ExcludeHostsEnabled };
        include.IsEnabled = includeEnabled.IsChecked == true;
        exclude.IsEnabled = excludeEnabled.IsChecked == true;
        includeEnabled.IsCheckedChanged += (_, _) => include.IsEnabled = includeEnabled.IsChecked == true;
        excludeEnabled.IsCheckedChanged += (_, _) => exclude.IsEnabled = excludeEnabled.IsChecked == true;
        global::Avalonia.Automation.AutomationProperties.SetName(include, "Список включённых хостов");
        global::Avalonia.Automation.AutomationProperties.SetName(exclude, "Список исключённых хостов");
        include.AcceptsReturn = exclude.AcceptsReturn = true;
        include.MinHeight = exclude.MinHeight = 110;
        var panel = new StackPanel { Width = 430, Spacing = 6, Children =
        {
            Note("По одному имени хоста на строке. Пустой список включения допускает все хосты. Активные исключения имеют приоритет."),
            Panel(new StackPanel { Spacing = 5, Children = { includeEnabled, include } }),
            Panel(new StackPanel { Spacing = 5, Children = { excludeEnabled, exclude } })
        }};
        if (!await Dialog("Хосты для журнала", panel, "Сохранить", draft: () =>
            (string.Join('\n', Read(include)), string.Join('\n', Read(exclude)), includeEnabled.IsChecked, excludeEnabled.IsChecked)))
            return;
        static string[] Read(TextBox input) => (input.Text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries |
            StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        journalConfig = journalConfig with
        {
            IncludeHosts = Read(include), ExcludeHosts = Read(exclude),
            IncludeHostsEnabled = includeEnabled.IsChecked == true, ExcludeHostsEnabled = excludeEnabled.IsChecked == true
        };
        SetJournalHostPolicy();
        SaveJournalConfiguration();
    }
}
