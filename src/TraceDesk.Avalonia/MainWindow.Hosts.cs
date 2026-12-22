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
    private readonly Dictionary<JournalSource, TextBlock> applicationBadges = new(JournalSource.Comparer);
    private readonly Dictionary<string, TextBlock> deviceBadges = [];
    private readonly Dictionary<string, StackPanel> pathPanels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Control> hostGroupLabels = [];
    private const int SourceIndent = 20;
    private const int SourceRowInset = 30;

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
        var selected = selectedPaths.Where(item => item.Host.Equals(host, StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Path).ToHashSet(StringComparer.Ordinal);
        var ancestors = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in selected)
            for (int i = path.LastIndexOf('/'); i > 0; i = path.LastIndexOf('/', i - 1))
                ancestors.Add(path[..i]);
        AddPaths(panel, host, "", paths.Union(selected, StringComparer.Ordinal).ToArray(), 1, selected, ancestors);
    }

    private static TextBlock SourceGroup(string label, bool pinned = false) => new()
    {
        Text = label, Classes = { "sourceGroup" }, Margin = new Thickness(pinned ? 0 : SourceIndent, 8, 0, 0)
    };

    private static Control HostGroup(string label, bool pinned)
    {
        var caption = SourceGroup(label, pinned);
        if (!pinned) return caption;
        var pin = new IconGlyph { Kind = "Pin", StrokeThickness = 2, Margin = new Thickness(2, 8, 0, 0) };
        pin.Bind(IconGlyph.ForegroundProperty, new DynamicResourceExtension("SideMuted"));
        return new StackPanel
        {
            Orientation = global::Avalonia.Layout.Orientation.Horizontal, Spacing = 6,
            Margin = new Thickness(10, 0, 0, 0), Children = { pin, caption }
        };
    }

    // The mixed state describes descendant filters. Toggling the parent never changes those filters.
    private sealed class SourceCheckBox(bool hasSelectedChildren) : CheckBox
    {
        protected override Type StyleKeyOverride => typeof(CheckBox);
        protected override void Toggle() =>
            SetCurrentValue(IsCheckedProperty, IsChecked != true ? true : hasSelectedChildren ? null : false);
    }

    private static TextBlock SourceCount(int number) => new()
    {
        Text = number.ToString("N0"), Classes = { "mono", "sourceCount" },
        VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center
    };

    private static CheckBox SourceChoice(string name, bool selected, Control? count = null, bool showFileIcon = false,
        bool hasSelectedChildren = false, Control? symbol = null)
    {
        var caption = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        Control content = caption;
        if (showFileIcon)
        {
            var row = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 5 };
            Add(row, SourceIcons.Glyph("File", 14), 0);
            Add(row, caption, 0, 1);
            if (count != null) Add(row, count, 0, 2);
            content = row;
        }
        else if (count != null)
        {
            var row = new Grid { ColumnDefinitions = new("*,Auto") };
            Add(row, caption, 0);
            Add(row, count, 0, 1);
            content = row;
        }
        var choice = new SourceCheckBox(hasSelectedChildren)
        {
            Content = content, IsChecked = selected ? true : hasSelectedChildren ? null : false, Classes = { "sourceChoice" }
        };
        if (symbol != null)
        {
            choice.Classes.Add("withSymbol");
            SourceIcons.SetSymbol(choice, symbol);
        }
        AutomationProperties.SetName(choice, name);
        ToolTip.SetTip(choice, name);
        return choice;
    }

    private static Grid SourceBranch(CheckBox choice, bool expanded, Action toggle, string title)
    {
        var chevron = new IconGlyph { Kind = "ChevronDown", Width = 14, Height = 14,
            RenderTransform = expanded ? null : new RotateTransform(-90) };
        var button = new Button { Content = chevron,
            Classes = { "sourceAction" }, Width = SourceIndent, MinWidth = SourceIndent, Padding = new Thickness(2) };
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
        var pathHosts = selectedPaths.Select(path => path.Host).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var all = hostCounts.Keys.Concat(hosts).Concat(pathHosts).Concat(pinned).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(host => host.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(host => hosts.Contains(host) || pathHosts.Contains(host))
            .ThenBy(host => host, StringComparer.OrdinalIgnoreCase).ToArray();
        AddGroup("Закреплённые", all.Where(pinned.Contains), isPinned: true);
        AddGroup("В журнале", all.Where(host => !pinned.Contains(host)), isPinned: false);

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

        void AddGroup(string label, IEnumerable<string> values, bool isPinned)
        {
            var group = values.ToArray();
            if (group.Length == 0) return;
            if (!hostGroupLabels.TryGetValue(label, out var header)) hostGroupLabels[label] = header = HostGroup(label, isPinned);
            desired.Add(header);
            foreach (string host in group)
            {
                if (hostRows.TryGetValue(host, out var existing)) { desired.Add(existing); continue; }
                var count = new Border
                {
                    Classes = { "hostCount" }, Margin = new Thickness(6, 0, 0, 0), IsVisible = journalConfig.ShowHostCounts,
                    Child = SourceCount(0)
                };
                var choice = SourceChoice(host, hosts.Contains(host), count, hasSelectedChildren: pathHosts.Contains(host));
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
                if (!isPinned)
                {
                    choice.Margin = new Thickness(SourceRowInset + SourceIndent, 0, 0, 0);
                    desired.Add(hostRows[host] = choice);
                    continue;
                }
                var key = (host, "");
                bool expanded = openedPaths.Contains(key);
                var root = SourceBranch(choice, expanded, () =>
                {
                    if (!openedPaths.Add(key)) openedPaths.Remove(key);
                    PopulateHosts();
                }, expanded ? "Свернуть пути хоста" : "Показать пути хоста");
                Control row = root;
                if (expanded)
                {
                    var panel = pathPanels[host] = new StackPanel();
                    PopulatePaths(host, panel);
                    row = new StackPanel { Children = { root, panel } };
                }
                row.Margin = new Thickness(SourceRowInset, 0, 0, 0);
                desired.Add(hostRows[host] = row);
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
        HostCountsIcon.Kind = journalConfig.ShowHostCounts ? "EyeOff" : "Eye";
        string action = (string)HostCountsMenu.Header!;
        AutomationProperties.SetName(HostCountsButton, action);
        ToolTip.SetTip(HostCountsButton, action);
        foreach (var badge in hostBadges.Values) badge.IsVisible = journalConfig.ShowHostCounts;
    }

    private void SetHostCountMenuState(MenuItem item)
    {
        bool shown = journalConfig.ShowHostCounts;
        item.Header = shown ? "Скрыть счётчики запросов по хостам" : "Показать счётчики запросов по хостам";
        IconGlyph.SetMenuIcon(item, shown ? "Eye" : "EyeOff");
    }

    private void AddPaths(StackPanel panel, string host, string parent, string[] paths, int depth,
        HashSet<string> selected, HashSet<string> ancestors)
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
            var choice = SourceChoice("/" + branch.Key, selected.Contains(path), hasSelectedChildren: ancestors.Contains(path));
            choice.IsCheckedChanged += (_, _) =>
            {
                if (choice.IsChecked == true) selectedPaths.Add(key);
                else selectedPaths.RemoveWhere(item => item.Path == path && item.Host.Equals(host, StringComparison.OrdinalIgnoreCase));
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
            row.Margin = new Thickness(Math.Min(86, depth * SourceIndent) + (children ? 0 : SourceIndent), 0, 0, 0);
            panel.Children.Add(row);
            if (children && expanded) AddPaths(panel, host, path, branch.ToArray(), depth + 1, selected, ancestors);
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
        IncludeHostsIndicator.IsVisible = include.Count > 0;
        ExcludeHostsIndicator.IsVisible = exclude.Count > 0;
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

    private static string[] SettingsHosts(TextBox input) => (input.Text ?? "")
        .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private SettingsSection CreateJournalSettingsSection(Action refreshDraft)
    {
        var toolbar = CreateToolbarSettings(refreshDraft);
        var include = Input(string.Join(Environment.NewLine, journalConfig.IncludeHosts), "Список включённых хостов");
        var exclude = Input(string.Join(Environment.NewLine, journalConfig.ExcludeHosts), "Список исключённых хостов");
        var includeEnabled = new CheckBox { Content = "Включать в журнал", IsChecked = journalConfig.IncludeHostsEnabled };
        var excludeEnabled = new CheckBox { Content = "Исключать из журнала", IsChecked = journalConfig.ExcludeHostsEnabled };
        static StackPanel HostList(CheckBox toggle, TextBox list)
        {
            list.AcceptsReturn = true;
            list.MinLines = 4;
            list.MaxLines = 8;
            list.IsEnabled = toggle.IsChecked == true;
            toggle.IsCheckedChanged += (_, _) => list.IsEnabled = toggle.IsChecked == true;
            return new StackPanel { Spacing = 5, Children = { toggle, list } };
        }
        var lists = SettingsPair(HostList(includeEnabled, include), HostList(excludeEnabled, exclude));
        var window = SettingsNumber("RepeatWindowMinutes");
        window.Value = journalConfig.RepeatWindowMinutes;
        var depth = SettingsNumber("RepeatDepthMinutes");
        depth.Value = journalConfig.RepeatDepthMinutes;
        static CheckBox RepeatOption(string name, string label, bool enabled)
        {
            var box = new CheckBox { Name = name, Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, IsChecked = enabled };
            AutomationProperties.SetName(box, label);
            return box;
        }
        var ignoreBody = RepeatOption("RepeatIgnoreBody", "Не учитывать тело запроса", journalConfig.RepeatOptions.IgnoreBody);
        var ignoreQuery = RepeatOption("RepeatIgnoreQuery", "Не учитывать параметры URL", journalConfig.RepeatOptions.IgnoreQuery);
        RequestRepeatOptions ReadRepeatOptions() => new(ignoreBody.IsChecked == true, ignoreQuery.IsChecked == true);
        const string windowTitle = "Период анализа, мин";
        const string depthTitle = "Максимальный интервал, мин";
        var panel = new StackPanel { Spacing = 13, Children =
        {
            SettingsHeading("Хосты для записи"), lists,
            Note("По одному хосту на строку. Если первый список пуст или отключён, в журнал попадут запросы ко всем хостам, кроме исключённых. Исключения имеют приоритет."),
            SettingsDivider(), SettingsHeading("Поиск повторов"),
            SettingsPair(Field(windowTitle, window), Field(depthTitle, depth)),
            SettingsPair(ignoreBody, ignoreQuery),
            Note("Период отсчитывается от текущего времени назад. Оба запроса должны попасть в этот период, " +
                 "а разница между их стартами не должна превышать максимальный интервал.\n" +
                 "Чтобы включить поиск, выберите «Вид → Показать интервалы повторов»."),
            SettingsDivider(), toolbar
        }};
        string? initialInclude = include.Text, initialExclude = exclude.Text;
        bool Dirty() => CurrentToolbarSettings != journalConfig.Toolbar ||
            ReadRepeatOptions() != journalConfig.RepeatOptions ||
            SettingsNumberChanged(window, journalConfig.RepeatWindowMinutes) ||
            SettingsNumberChanged(depth, journalConfig.RepeatDepthMinutes) ||
            includeEnabled.IsChecked != journalConfig.IncludeHostsEnabled || excludeEnabled.IsChecked != journalConfig.ExcludeHostsEnabled ||
            include.Text != initialInclude || exclude.Text != initialExclude;

        void Save()
        {
            var next = journalConfig with
            {
                IncludeHosts = SettingsHosts(include), ExcludeHosts = SettingsHosts(exclude),
                IncludeHostsEnabled = includeEnabled.IsChecked == true, ExcludeHostsEnabled = excludeEnabled.IsChecked == true,
                RepeatWindowMinutes = (int)window.Value!.Value,
                RepeatDepthMinutes = (int)depth.Value!.Value,
                RepeatOptions = ReadRepeatOptions(),
                Toolbar = CurrentToolbarSettings
            };
            bool depthChanged = next.RepeatDepthMinutes != journalConfig.RepeatDepthMinutes;
            bool matchingChanged = next.RepeatOptions != journalConfig.RepeatOptions ||
                next.RepeatWindowMinutes != journalConfig.RepeatWindowMinutes;
            WriteJournalConfiguration(next);
            journalConfig = next;
            initialInclude = include.Text;
            initialExclude = exclude.Text;
            SetJournalHostPolicy();
            if (matchingChanged) ApplyRepeatIntervalVisibility(rebuild: true);
            else if (depthChanged) DisplayRepeatCells();
        }
        return new(panel, Dirty, () => ValidateSettingsNumber(window, windowTitle) &&
            ValidateSettingsNumber(depth, depthTitle), Save, includeEnabled);
    }
}
