using System.Collections.Immutable;
using System.Collections.Specialized;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed record TrafficSummary(int Total, int Http, int Tunnels, int FailedConnections,
    ImmutableList<Exchange> ClientErrors, ImmutableList<Exchange> ServerErrors, Exchange[] Slow, Exchange[] Large)
{
    private static readonly TrafficSummary Empty = new(0, 0, 0, 0, [], [], [], []);
    internal static TrafficSummary Create(ImmutableList<Exchange> rows) => Empty.AddRows(rows);

    internal TrafficSummary AddRows(IReadOnlyCollection<Exchange> rows)
    {
        var client = ClientErrors.ToBuilder();
        var server = ServerErrors.ToBuilder();
        var slow = new PriorityQueue<Exchange, (long, long)>();
        var large = new PriorityQueue<Exchange, (long, long)>();
        foreach (var row in Slow) Add(slow, row, row.DurationMs);
        foreach (var row in Large) Add(large, row, row.ResponseBytes);
        int tunnels = Tunnels, failed = FailedConnections;
        foreach (var row in rows)
        {
            if (row.IsTlsFailure) { failed++; continue; }
            if (row.IsTunnel) { tunnels++; continue; }
            if (row.StatusClass == 4) client.Add(row);
            if (row.StatusClass == 5) server.Add(row);
            Add(slow, row, row.DurationMs);
            Add(large, row, row.ResponseBytes);
        }
        int total = Total + rows.Count;
        return new(total, total - tunnels - failed, tunnels, failed,
            client.ToImmutable(), server.ToImmutable(), Ranked(slow), Ranked(large));

        static void Add(PriorityQueue<Exchange, (long, long)> queue, Exchange row, long value)
        {
            queue.Enqueue(row, (value, row.Id));
            if (queue.Count > 10) queue.Dequeue();
        }
        static Exchange[] Ranked(PriorityQueue<Exchange, (long, long)> queue) =>
            queue.UnorderedItems.OrderByDescending(item => item.Priority).Select(item => item.Element).ToArray();
    }

    internal string Counts => $"Записей {Total} · HTTP {Http} · CONNECT {Tunnels} · TLS без HTTP {FailedConnections} · 4xx {ClientErrors.Count} · 5xx {ServerErrors.Count}";
    internal static string Address(Exchange row) => $"№{row.Id} · {row.Request.Method} {row.Host}{row.Path}";
    internal static string Metric(Exchange row, int category) => category switch
        {
            0 => $"{row.DurationMs:N0} мс",
            1 => JournalFormat.FormatBytes(row.ResponseBytes),
            _ => $"HTTP {row.Response.Status}"
        };
    internal string Markdown(string source, int category = 0, string scope = "")
    {
        var text = new StringBuilder().AppendLine("# Сводка выборки").AppendLine(source);
        if (scope.Length != 0) text.AppendLine().AppendLine("## Выборка").AppendLine(scope.ReplaceLineEndings("  " + Environment.NewLine));
        text.AppendLine().AppendLine(Counts);
        if (category == 0) Append("Долгие запросы", Slow, 0);
        if (category == 1) Append("Большие ответы", Large, 1);
        if (category == 2) Append("Ошибки 4xx", ClientErrors, category);
        if (category == 3) Append("Ошибки 5xx", ServerErrors, category);
        return text.ToString();
        void Append(string title, IEnumerable<Exchange> exchanges, int category)
        {
            text.AppendLine().Append("## ").AppendLine(title);
            foreach (var row in exchanges) text.Append("- ").Append(Address(row)).Append(" · ").AppendLine(Metric(row, category));
        }
    }
}

public sealed partial class MainWindow
{
    private sealed class SummaryPage : Grid
    {
        private readonly TextBlock counts = Note();
        private readonly TextBlock scopeHeading = new() { TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly SelectableTextBlock scopeText = new() { TextWrapping = TextWrapping.Wrap, Focusable = true };
        private readonly ComboBox category = new() { ItemsSource = new[] { "Долгие запросы", "Большие ответы", "Ошибки 4xx", "Ошибки 5xx" }, SelectedIndex = 0 };
        private readonly ListBox results = new();
        private readonly TextBlock info = Note();
        private readonly Button go;
        private readonly Button copy;
        private TrafficSummary? summary;
        private IReadOnlyList<Exchange> rows = [];
        private JournalView? observed;
        private readonly List<Exchange> additions = [];
        private bool rebuild;
        internal string Source { get; set; } = "";
        internal JournalPane? OwnerPane { get; init; }
        internal bool Updating, Dirty;

        internal SummaryPage(Action back, Func<long, bool> select, Func<string, Task> copyText)
        {
            Margin = new Thickness(12);
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*,Auto");
            RowSpacing = 8;
            Add(this, Label("Сводка выборки"), 0);
            Add(this, counts, 1);
            Add(this, new Expander { Header = scopeHeading, HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new ScrollViewer { Content = scopeText, MaxHeight = 100, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } }, 2);
            Add(this, category, 3);
            ScrollViewer.SetHorizontalScrollBarVisibility(results, ScrollBarVisibility.Disabled);
            results.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>()) {
                Setters = { new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) } });
            Add(this, results, 4);
            go = Button("Перейти к записи", Open);
            copy = Button("Скопировать Markdown", async () =>
            {
                if (summary != null) await copyText(summary.Markdown(Source, category.SelectedIndex, scopeText.Text ?? ""));
            });
            copy.IsEnabled = go.IsEnabled = false;
            Add(this, Footer(info, Button("Вернуться к журналу", back), go, copy), 5);
            results.SelectionChanged += (_, _) => go.IsEnabled = results.SelectedIndex >= 0;
            results.DoubleTapped += (_, _) => Open();
            results.KeyDown += (_, e) => { if (e.Key == global::Avalonia.Input.Key.Enter) { e.Handled = true; Open(); } };
            category.SelectionChanged += (_, _) => Display();

            void Open()
            {
                if (results.SelectedIndex is var index && index >= 0 && index < rows.Count && !select(rows[index].Id))
                    info.Text = "Запись удалена или больше не входит в выборку.";
            }
        }

        internal void Observe(JournalView? view)
        {
            if (observed == view) return;
            if (observed != null) observed.CollectionChanged -= Changed;
            observed = view;
            rebuild = true;
            additions.Clear();
            if (view != null) view.CollectionChanged += Changed;
            else
            {
                summary = null;
                rows = [];
                results.ItemsSource = null;
                counts.Text = "";
                copy.IsEnabled = go.IsEnabled = false;
            }
        }

        private void Changed(object? sender, NotifyCollectionChangedEventArgs change)
        {
            if (change.Action != NotifyCollectionChangedAction.Add) rebuild = true;
            else if (!rebuild && change.NewItems != null) additions.AddRange(change.NewItems.Cast<Exchange>());
        }

        internal Task<TrafficSummary> Calculate(JournalView view)
        {
            Observe(view);
            if (rebuild || summary == null)
            {
                rebuild = false;
                additions.Clear();
                var snapshot = view.Snapshot();
                return Task.Run(() => TrafficSummary.Create(snapshot));
            }
            if (additions.Count == 0) return Task.FromResult(summary);
            var added = additions.ToArray();
            additions.Clear();
            var previous = summary;
            return Task.Run(() => previous.AddRows(added));
        }

        internal void Publish(TrafficSummary value, string scope)
        {
            summary = value;
            counts.Text = Source + Environment.NewLine + value.Counts;
            scopeText.Text = scope;
            scopeHeading.Text = "Выборка · " + scope.ReplaceLineEndings(" · ");
            copy.IsEnabled = true;
            Display();
        }

        private void Display()
        {
            if (summary == null) return;
            var selected = results.SelectedItem as Exchange;
            rows = category.SelectedIndex switch { 0 => summary.Slow, 1 => summary.Large, 2 => summary.ClientErrors, _ => summary.ServerErrors };
            results.ItemTemplate = new global::Avalonia.Controls.Templates.FuncDataTemplate<Exchange>((row, _) =>
            {
                if (row == null) return null;
                string address = TrafficSummary.Address(row);
                string value = TrafficSummary.Metric(row, category.SelectedIndex);
                var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
                Add(line, new TextBlock { Text = address, TextTrimming = TextTrimming.CharacterEllipsis }, 0);
                Add(line, new TextBlock { Text = value }, 0, 1);
                ToolTip.SetTip(line, address);
                AutomationProperties.SetName(line, address + " · " + value);
                return line;
            });
            results.ItemsSource = rows;
            if (selected != null) results.SelectedItem = selected;
            go.IsEnabled = results.SelectedIndex >= 0;
            info.Text = rows.Count == 0 ? "В этой группе нет записей." : "";
        }
    }

    private void OpenTrafficSummary(object? sender, RoutedEventArgs e)
    {
        var origin = journalPane;
        string key = $"traffic-summary-{origin?.Number ?? 1}";
        if (ActivateWorkspace(key)) return;
        var page = new SummaryPage(() => ShowWorkspace(origin), id =>
        {
            if (!entries.TryGetValue(id, out var row) || !visibleEntries.ContainsSorted(row)) return false;
            ShowWorkspace(origin);
            Journal.SelectedItem = row;
            Journal.ScrollIntoView(row, null);
            Journal.Focus();
            return true;
        }, CopyText) { OwnerPane = origin };
        AddWorkspace(page, origin == null && primaryJournalTitle == "Журнал"
            ? "Сводка выборки" : $"Сводка · {origin?.Title ?? primaryJournalTitle}", key);
    }

    private async void RefreshTrafficSummary()
    {
        if (closing || activeWorkspace is not SummaryPage page) return;
        page.Dirty = true;
        if (page.Updating) return;
        page.Updating = true;
        try
        {
            while (page.Dirty && !closing && activeWorkspace == page)
            {
                page.Dirty = false;
                var view = visibleEntries;
                string source = page.OwnerPane?.Title ?? primaryJournalTitle;
                string scope = publishedJournalScope;
                var summary = await page.Calculate(view);
                if (closing || activeWorkspace != page) return;
                if (view != visibleEntries) continue;
                page.Source = source;
                page.Publish(summary, scope);
            }
        }
        catch (Exception ex) { if (!closing) Feedback.Text = ex.Message; }
        finally { page.Updating = false; }
    }
}
