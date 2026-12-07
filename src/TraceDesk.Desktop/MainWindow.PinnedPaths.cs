using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private sealed class PathNode
    {
        public int Count;
        public SortedDictionary<string, PathNode> Children { get; } = new(StringComparer.Ordinal);
    }

    private readonly Dictionary<string, PathNode> pinnedTrees = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string Host, string Path)> expandedBranches = [];
    private Dictionary<string, string> selectedPaths = new(StringComparer.OrdinalIgnoreCase);

    private void TrackPinnedPath(Exchange entry, int delta)
    {
        if (!pinnedTrees.TryGetValue(entry.Host, out var node) || entry.Path.Length == 0) return;
        // Keep escaped slashes inside a segment and group a trailing slash with its endpoint.
        foreach (var segment in entry.Path.TrimEnd('/').Split('/').Skip(1).DefaultIfEmpty(""))
        {
            if (!node.Children.TryGetValue(segment, out var child))
                node.Children.Add(segment, child = new PathNode());
            child.Count += delta;
            if (child.Count == 0) { node.Children.Remove(segment); break; }
            node = child;
        }
    }

    private void AddPinnedHost(List<HostItem> rows, string host)
    {
        if (!pinnedTrees.TryGetValue(host, out var root))
        {
            pinnedTrees.Add(host, root = new PathNode());
            foreach (var entry in entries.Where(e => host.Equals(e.Host, StringComparison.OrdinalIgnoreCase)))
                TrackPinnedPath(entry, 1);
        }
        var hostOpen = expandedBranches.Contains((host, ""));
        rows.Add(new HostItem(host, host, Expandable: root.Children.Count > 0, Expanded: hostOpen, Pinned: true));
        if (hostOpen) AppendChildren(root, host, "", 1);
        void AppendChildren(PathNode parent, string host, string prefix, int depth)
        {
            foreach (var (segment, child) in parent.Children)
            {
                var path = prefix + "/" + segment;
                bool open = expandedBranches.Contains((host, path));
                rows.Add(new HostItem("/" + segment, host, path, depth, child.Children.Count > 0, open));
                if (open) AppendChildren(child, host, path, depth + 1);
            }
        }
    }

    private void TogglePinnedBranch(HostItem row)
    {
        if (row.Value == null) return;
        if (!expandedBranches.Remove((row.Value, row.Path ?? ""))) expandedBranches.Add((row.Value, row.Path ?? ""));
        RefreshHosts();
    }

    private void ExpandPinnedClick(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is HostItem row) TogglePinnedBranch(row);
    }

    private void HostTreeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Right or Key.Left) || e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(Hosts, source) is not ListBoxItem { Content: HostItem { Expandable: true } row } ||
            row.Expanded == (e.Key == Key.Right)) return;
        TogglePinnedBranch(row);
        if (Hosts.ItemContainerGenerator.ContainerFromItem(Hosts.Items.Cast<HostItem>()
            .FirstOrDefault(item => item.Value == row.Value && item.Path == row.Path && item.Label == row.Label)) is ListBoxItem item) item.Focus();
        e.Handled = true;
    }

    private static bool MatchesHostSelection(Exchange entry, HashSet<string> hosts, Dictionary<string, string> paths) => hosts.Count == 0 ||
        hosts.Contains(entry.Host) && (!paths.TryGetValue(entry.Host, out var path) ||
        entry.Path == path || entry.Path.StartsWith(path + "/", StringComparison.Ordinal));
}
