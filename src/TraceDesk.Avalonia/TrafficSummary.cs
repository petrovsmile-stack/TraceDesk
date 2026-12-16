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
    internal const int ApiMethodsCategory = 4;
    internal bool IncludesMethods { get; private init; }
    internal MethodSeries[] Methods { get; private init; } = [];
    internal static TrafficSummary Create(ImmutableList<Exchange> rows, bool includeMethods = true) =>
        (Empty with { IncludesMethods = includeMethods }).AddRows(rows);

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
            client.ToImmutable(), server.ToImmutable(), Ranked(slow), Ranked(large))
        {
            IncludesMethods = IncludesMethods,
            Methods = IncludesMethods ? MethodSeries.Update(Methods, rows) : []
        };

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
    internal string Markdown(string source, int category = ApiMethodsCategory, string scope = "", IReadOnlyList<MethodSeries>? sorted = null)
    {
        var text = new StringBuilder().AppendLine("# Сводка выборки").AppendLine(source);
        if (scope.Length != 0) text.AppendLine().AppendLine("## Выборка").AppendLine(scope.ReplaceLineEndings("  " + Environment.NewLine));
        text.AppendLine().AppendLine(Counts);
        if (category == 0) Append("Долгие запросы", Slow, 0);
        if (category == 1) Append("Большие ответы", Large, 1);
        if (category == 2) Append("Ошибки 4xx", ClientErrors, category);
        if (category == 3) Append("Ошибки 5xx", ServerErrors, category);
        if (category == ApiMethodsCategory && IncludesMethods)
        {
            text.AppendLine().AppendLine("## Методы API")
                .AppendLine("| Метод | Вызовы | Ср. интервал | Мин. | Медиана | Макс. | Ср. длительность | P95 | 4xx | 5xx |")
                .AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
            foreach (var method in sorted ?? Methods)
            {
                string address = (method.Verb + " " + method.Address).Replace("|", "\\|").ReplaceLineEndings(" ");
                text.Append("| ").Append(address).Append(" | ").Append(method.Count)
                    .Append(" | ").Append(MethodSeries.Time(method.AverageInterval))
                    .Append(" | ").Append(MethodSeries.Time(method.MinInterval))
                    .Append(" | ").Append(MethodSeries.Time(method.MedianInterval))
                    .Append(" | ").Append(MethodSeries.Time(method.MaxInterval))
                    .Append(" | ").Append(MethodSeries.Time(method.AverageDuration))
                    .Append(" | ").Append(MethodSeries.Time(method.P95))
                    .Append(" | ").Append(method.ClientErrors).Append(" | ").Append(method.ServerErrors).AppendLine(" |");
            }
        }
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
        private readonly ComboBox category = new()
        {
            ItemsSource = new[] { "Долгие запросы", "Большие ответы", "Ошибки 4xx", "Ошибки 5xx", "Методы API" },
            SelectedIndex = TrafficSummary.ApiMethodsCategory, MinWidth = 172
        };
        private bool ShowApiMethods => category.SelectedIndex == TrafficSummary.ApiMethodsCategory;
        private readonly MethodSummaryView methods = new();
        private readonly Border content = new();
        private readonly TextBlock callsTitle = new() { TextTrimming = TextTrimming.LeadingCharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly Grid callsHeader = MethodCallLine();
        private string? callsKey;
        private readonly ListBox results = new();
        private readonly TextBlock info = Note();
        private readonly Button go;
        private readonly Button copy;
        private readonly Button back;
        private TrafficSummary? summary;
        private IReadOnlyList<Exchange> rows = [];
        private JournalView? observed;
        private readonly List<Exchange> additions = [];
        private bool rebuild;
        internal string Source { get; set; } = "";
        internal JournalPane? OwnerPane { get; init; }
        internal bool Updating, Dirty;

        internal SummaryPage(Action returnToJournal, Func<long, bool> select, Func<string, Task> copyText, Action refresh)
        {
            Margin = new Thickness(12);
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto");
            RowSpacing = 8;
            Add(this, counts, 0);
            var scopeScroll = new ScrollViewer { Content = scopeText, MaxHeight = 100, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            SizeChanged += (_, e) => scopeScroll.MaxHeight = Math.Clamp(e.NewSize.Height - 345, 32, 100);
            Add(this, new Expander { Header = scopeHeading, HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = scopeScroll }, 1);
            AutomationProperties.SetName(category, "Категория сводки");
            var toolbar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12 };
            methods.Toolbar.IsVisible = callsTitle.IsVisible = callsHeader.IsVisible = false;
            Add(toolbar, category, 0);
            Add(toolbar, methods.Toolbar, 0, 1);
            Add(this, toolbar, 2);
            Add(this, new StackPanel { Spacing = 8, Children = { callsTitle, callsHeader } }, 2);
            ScrollViewer.SetHorizontalScrollBarVisibility(results, ScrollBarVisibility.Disabled);
            results.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>()) {
                Setters = { new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) } });
            content.Child = results;
            Add(this, content, 3);
            go = Button("Перейти к записи", Open);
            copy = Button("Скопировать Markdown", async () =>
            {
                if (summary == null) return;
                var snapshot = summary;
                int index = category.SelectedIndex;
                string source = Source, scope = scopeText.Text ?? "";
                if (!snapshot.IncludesMethods) await copyText(snapshot.Markdown(source, index, scope));
                else
                {
                    var order = methods.Rows;
                    await copyText(await Task.Run(() => snapshot.Markdown(source, index, scope, order)));
                }
            });
            back = Button("Вернуться к журналу", () =>
            {
                if (callsKey == null) returnToJournal();
                else ShowMethods();
            });
            copy.IsEnabled = go.IsEnabled = false;
            var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 8 };
            Add(footer, back, 0);
            Add(footer, info, 0, 1);
            Add(footer, copy, 0, 2);
            Add(footer, go, 0, 3);
            Add(this, footer, 4);
            results.SelectionChanged += (_, _) => UpdateAction();
            results.DoubleTapped += (_, _) => Open();
            results.KeyDown += (_, e) =>
            {
                if (e.Key == global::Avalonia.Input.Key.Enter) { e.Handled = true; Open(); }
                if (callsKey != null && e.Key == global::Avalonia.Input.Key.Escape) { e.Handled = true; ShowMethods(); }
            };
            methods.SelectionChanged += UpdateAction;
            methods.OpenRequested += Open;
            category.SelectionChanged += (_, _) =>
            {
                callsKey = null;
                if (summary != null && summary.IncludesMethods == ShowApiMethods) { Display(); return; }
                rebuild = true;
                copy.IsEnabled = go.IsEnabled = false;
                methods.Toolbar.IsVisible = false;
                content.Child = Note("Расчёт сводки…");
                refresh();
            };

            void ShowMethods()
            {
                callsKey = null;
                Display();
                methods.FocusList();
            }

            void Open()
            {
                if (content.Child == methods && methods.Selected is { } method)
                {
                    callsKey = method.Key;
                    Display();
                    results.Focus();
                    return;
                }
                if (results.SelectedIndex is var index && index >= 0 && index < rows.Count && !select(rows[index].Id))
                    info.Text = "Запись удалена или больше не входит в выборку.";
            }
        }

        private void UpdateAction()
        {
            bool grouped = content.Child == methods;
            go.Content = grouped ? $"Показать вызовы ({methods.Selected?.Count ?? 0})" : "Перейти к записи";
            go.Classes.Set("primary", grouped || callsKey != null);
            go.IsEnabled = grouped ? methods.Selected != null : results.SelectedIndex >= 0;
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
                results.ItemTemplate = null;
                methods.Display([]);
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
                bool includeMethods = ShowApiMethods;
                return Task.Run(() => TrafficSummary.Create(snapshot, includeMethods));
            }
            if (additions.Count == 0) return Task.FromResult(summary);
            var added = additions.ToArray();
            additions.Clear();
            var previous = summary;
            return Task.Run(() => previous.AddRows(added));
        }

        internal void Publish(TrafficSummary value, string scope)
        {
            if (value.IncludesMethods != ShowApiMethods) { rebuild = Dirty = true; return; }
            bool changed = !ReferenceEquals(summary, value);
            summary = value;
            counts.Text = Source + " · " + value.Counts;
            scopeText.Text = scope;
            scopeHeading.Text = "Выборка · " + scope.ReplaceLineEndings(" · ");
            copy.IsEnabled = true;
            if (changed) Display();
        }

        private void Display()
        {
            if (summary == null) return;
            var series = callsKey == null ? null : summary.Methods.FirstOrDefault(method => method.Key == callsKey);
            bool removed = callsKey != null && series == null;
            if (removed) callsKey = null;
            bool grouped = ShowApiMethods && series == null;
            callsTitle.IsVisible = callsHeader.IsVisible = series != null;
            category.IsVisible = copy.IsVisible = series == null;
            back.Content = series == null ? "Вернуться к журналу" : "Вернуться к сводке";
            methods.Toolbar.IsVisible = grouped;
            info.Text = removed ? "Метод больше не входит в выборку." : "";
            if (grouped)
            {
                results.ItemsSource = null;
                results.ItemTemplate = null;
                rows = [];
                content.Child = methods;
                methods.Display(summary.Methods);
                UpdateAction();
                return;
            }
            if (series != null && ReferenceEquals(rows, series.Calls)) return;
            content.Child = results;
            if (!ShowApiMethods && methods.Rows.Count != 0) methods.Display([]);
            var selected = results.SelectedItem as Exchange;
            if (series != null)
            {
                callsTitle.Text = $"{series.Verb} {series.Address} · Вызовов {series.Count}";
                ToolTip.SetTip(callsTitle, callsTitle.Text);
                AutomationProperties.SetName(results, "Вызовы метода");
            }
            else AutomationProperties.SetName(results, "Записи сводки");
            rows = series?.Calls ?? (category.SelectedIndex switch { 0 => summary.Slow, 1 => summary.Large, 2 => summary.ClientErrors, _ => summary.ServerErrors });
            results.ItemTemplate = new global::Avalonia.Controls.Templates.FuncDataTemplate<Exchange>((row, _) =>
            {
                if (row == null) return null;
                if (series != null) return MethodCallLine(series, row);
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
            if (series != null && results.SelectedIndex < 0) results.SelectedIndex = 0;
            UpdateAction();
            info.Text = rows.Count == 0 ? "В этой группе нет записей." : "";
        }

        private static Grid MethodCallLine(MethodSeries? series = null, Exchange? row = null)
        {
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("62,104,*,64,96,112,85"), ColumnSpacing = 6 };
            string address = row == null ? "" : MethodSeries.AddressOf(row);
            string[] cells = row == null
                ? ["№", "Начало", "Метод и путь", "Статус", "Интервал", "Длительность", "Ответ"]
                : [row.Id.ToString(), JournalFormat.FormatTime(row.Started), $"{row.Request.Method} {address}",
                    row.JournalStatus, MethodSeries.Time(series!.IntervalBefore(row)),
                    MethodSeries.Time(row.DurationMs), JournalFormat.FormatBytes(row.ResponseBytes)];
            if (row == null) line.Margin = new Thickness(12, 0, 12, 0);
            for (int i = 0; i < cells.Length; i++)
            {
                if (i == 2 && row != null)
                {
                    Add(line, MethodSummaryView.MethodLabel(row.Request.Method, address, MethodSeries.NameOf(row.Path)), 0, i);
                    continue;
                }
                var label = Label(cells[i]);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                if (i > 2) label.TextAlignment = TextAlignment.Right;
                if (row == null) label.FontWeight = FontWeight.SemiBold;
                if (i == 3 && row?.StatusClass is 4 or 5) Message(label, cells[i], "Error");
                Add(line, label, 0, i);
            }
            string description = string.Join(" · ", cells);
            ToolTip.SetTip(line, description);
            AutomationProperties.SetName(line, description);
            return line;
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
        }, CopyText, RefreshTrafficSummary) { OwnerPane = origin };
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
