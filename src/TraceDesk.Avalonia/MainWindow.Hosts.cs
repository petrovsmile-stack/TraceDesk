using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private readonly HashSet<(string Host, string Path)> selectedPaths = [];
    private readonly HashSet<(string Host, string Path)> openedPaths = [];

    private static TextBlock SourceGroup(string label) => new() { Text = label, Classes = { "sourceGroup" } };

    private static CheckBox SourceChoice(string name, bool selected, string? icon = null)
    {
        var caption = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        caption.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("SideInk"));
        Control content = caption;
        if (icon != null)
        {
            var glyph = new IconGlyph { Kind = icon, Width = 13, Height = 13 };
            glyph.Bind(IconGlyph.ForegroundProperty, new DynamicResourceExtension("SideMuted"));
            var row = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 4 };
            Add(row, glyph, 0);
            Add(row, caption, 0, 1);
            content = row;
        }
        var choice = new CheckBox { Content = content, IsChecked = selected, Classes = { "sourceChoice" } };
        AutomationProperties.SetName(choice, name);
        ToolTip.SetTip(choice, name);
        return choice;
    }

    private static Grid SourceBranch(CheckBox choice, bool expanded, Action toggle, string title)
    {
        var button = new Button { Content = new IconGlyph { Kind = expanded ? "ChevronDown" : "Expand", Width = 12, Height = 12 },
            Classes = { "sourceAction" }, MinWidth = 19, Padding = new Thickness(2) };
        button.Click += (_, _) => toggle();
        AutomationProperties.SetName(button, title);
        ToolTip.SetTip(button, title);
        var row = new Grid { ColumnDefinitions = new("Auto,*") };
        Add(row, button, 0);
        Add(row, choice, 0, 1);
        return row;
    }

    private void PopulateHosts()
    {
        HostChoices.Children.Clear();
        string search = HostSearch.Text?.Trim() ?? "";
        var pinned = journalConfig.PinnedHosts.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var all = hostCounts.Keys.Concat(hosts).Concat(pinned).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(host => host.Contains(search, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        AddGroup("Выбранные", all.Where(host => hosts.Contains(host) || selectedPaths.Any(path => path.Host == host)));
        AddGroup("Закреплённые", all.Where(host => pinned.Contains(host) && !hosts.Contains(host) && !selectedPaths.Any(path => path.Host == host)));
        AddGroup("В журнале", all.Where(host => !pinned.Contains(host) && !hosts.Contains(host) && !selectedPaths.Any(path => path.Host == host)));

        void AddGroup(string label, IEnumerable<string> values)
        {
            var group = values.ToArray();
            if (group.Length == 0) return;
            HostChoices.Children.Add(SourceGroup(label));
            foreach (string host in group)
            {
                var choice = SourceChoice(host, hosts.Contains(host), pinned.Contains(host) ? "Pin" : null);
                choice.ContextMenu = CreateHttpsHostMenu(host);
                choice.IsCheckedChanged += (_, _) =>
                {
                    if (choice.IsChecked == true) hosts.Add(host); else hosts.Remove(host);
                    ApplyFilters();
                    Dispatcher.UIThread.Post(RefreshSources, DispatcherPriority.Background);
                };
                if (!pinned.Contains(host)) { HostChoices.Children.Add(choice); continue; }
                var key = (host, "");
                bool expanded = openedPaths.Contains(key);
                HostChoices.Children.Add(SourceBranch(choice, expanded, () =>
                {
                    if (!openedPaths.Add(key)) openedPaths.Remove(key);
                    PopulateHosts();
                }, expanded ? "Свернуть пути хоста" : "Показать пути хоста"));
                if (!expanded) continue;
                var paths = entries.Values.Where(entry => entry.Host.Equals(host, StringComparison.OrdinalIgnoreCase))
                    .Select(entry => entry.Path).Concat(selectedPaths.Where(path => path.Host == host).Select(path => path.Path))
                    .Distinct(StringComparer.Ordinal).ToArray();
                AddPaths(host, "", paths, 1);
            }
        }
    }

    private void AddPaths(string host, string parent, string[] paths, int depth)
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
            HostChoices.Children.Add(row);
            if (children && expanded) AddPaths(host, path, branch.ToArray(), depth + 1);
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
        if (!await Dialog("Хосты для журнала", panel, "Сохранить")) return;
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
