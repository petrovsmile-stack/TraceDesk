using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private readonly HashSet<(string Host, string Path)> selectedPaths = [];
    private readonly HashSet<(string Host, string Path)> openedPaths = [];

    private bool MatchesHost(TraceDesk.Core.Exchange row) =>
        (hosts.Count == 0 && selectedPaths.Count == 0) || hosts.Contains(row.Host) ||
        selectedPaths.Any(path => path.Host.Equals(row.Host, StringComparison.OrdinalIgnoreCase) &&
            (row.Path == path.Path || row.Path.StartsWith(path.Path + "/", StringComparison.Ordinal)));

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
            HostChoices.Children.Add(new TextBlock { Text = label, Classes = { "muted" }, FontSize = 11, Margin = new Thickness(5, 6, 0, 0) });
            foreach (string host in group)
            {
                var choice = new CheckBox { Content = (pinned.Contains(host) ? "★ " : "") + host,
                    IsChecked = hosts.Contains(host), MinHeight = 29, ContextMenu = CreateHttpsHostMenu(host) };
                ToolTip.SetTip(choice, host);
                choice.IsCheckedChanged += (_, _) =>
                {
                    if (choice.IsChecked == true) hosts.Add(host); else hosts.Remove(host);
                    ApplyFilters();
                    Dispatcher.UIThread.Post(RefreshSources, DispatcherPriority.Background);
                };
                if (!pinned.Contains(host)) { HostChoices.Children.Add(choice); continue; }
                var key = (host, "");
                var toggle = Button(openedPaths.Contains(key) ? "⌄" : "›", () =>
                {
                    if (!openedPaths.Add(key)) openedPaths.Remove(key);
                    PopulateHosts();
                });
                ToolTip.SetTip(toggle, "Показать пути хоста");
                HostChoices.Children.Add(Row(toggle, choice));
                if (!openedPaths.Contains(key)) continue;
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
            var choice = new CheckBox { Content = "/" + branch.Key, IsChecked = selectedPaths.Contains(key), MinHeight = 26 };
            choice.IsCheckedChanged += (_, _) =>
            {
                if (choice.IsChecked == true) selectedPaths.Add(key); else selectedPaths.Remove(key);
                ApplyFilters();
                Dispatcher.UIThread.Post(RefreshSources, DispatcherPriority.Background);
            };
            ToolTip.SetTip(choice, path);
            var row = Row();
            row.Margin = new Thickness(Math.Min(86, depth * 12), 0, 0, 0);
            if (children) row.Children.Add(Button(openedPaths.Contains(key) ? "⌄" : "›", () =>
            {
                if (!openedPaths.Add(key)) openedPaths.Remove(key);
                PopulateHosts();
            }));
            row.Children.Add(choice);
            HostChoices.Children.Add(row);
            if (children && openedPaths.Contains(key)) AddPaths(host, path, branch.ToArray(), depth + 1);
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
        var include = journalConfig.IncludeHosts.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var exclude = journalConfig.ExcludeHosts.ToHashSet(StringComparer.OrdinalIgnoreCase);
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
        include.AcceptsReturn = exclude.AcceptsReturn = true;
        include.MinHeight = exclude.MinHeight = 110;
        var panel = new StackPanel { Width = 430, Spacing = 6, Children =
        {
            Note("По одному имени хоста на строке. Пустой список включения допускает все хосты. Исключения имеют приоритет."),
            Field("Включать в журнал", include), Field("Исключать из журнала", exclude)
        }};
        if (!await Dialog("Хосты для журнала", panel, "Сохранить")) return;
        static string[] Read(TextBox input) => (input.Text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries |
            StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        journalConfig = journalConfig with { IncludeHosts = Read(include), ExcludeHosts = Read(exclude) };
        SetJournalHostPolicy();
        SaveJournalConfiguration();
    }
}
