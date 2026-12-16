using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static class MethodSummaryChecks
{
    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }

    private static void CheckStatistics()
    {
        var start = DateTimeOffset.UtcNow;
        Exchange E(long id, int ms, long duration, int status = 200, string url = "https://a.test/p",
            string method = "GET", bool tunnel = false, bool tls = false) => new()
        {
            Id = id, Started = start.AddMilliseconds(ms), DurationMs = duration, IsTunnel = tunnel,
            TlsError = tls ? "failed" : null, Request = new() { Method = method, Url = url },
            Response = new() { Status = status }
        };
        var initial = TrafficSummary.Create([E(3, 900, 20, 404), E(1, 0, 10, url: "https://a.test/p?secret=123"),
            E(8, 0, 1, tunnel: true), E(9, 0, 1, tls: true)]);
        var updated = initial.AddRows([E(2, 100, -1, 503), E(4, 900, 30), E(5, 400, 40, method: "POST"),
            E(6, 200, 30, url: "https://b.test/p"), E(7, 200, -1, url: "https://a.test/P")]);
        var row = updated.Methods.Single(r => r.Count == 4);
        Check(initial.Methods.Single().AverageInterval == 900 && updated.Http == 7 && updated.Methods.Length == 4 &&
            row.Calls.Select(call => call.Id).SequenceEqual([1L, 2, 3, 4]) && row.Address == "https://a.test/p",
            "Method grouping ignores query parameters, separates verbs, origins and path case, excludes CONNECT and failed TLS");
        Check(row.AverageInterval == 300 && row.MinInterval == 0 && row.MedianInterval == 100 && row.MaxInterval == 800 &&
            row.IntervalBefore(row.Calls[0]) == null && row.IntervalBefore(row.Calls[2]) == 800 &&
            row.ClientErrors == 1 && row.ServerErrors == 1 && row.ErrorCalls[0].Id == 2 &&
            row.AverageDuration == 20 && row.P95 == 30, "Late inserts, simultaneous starts, durations and error series");
        var markdown = updated.Markdown("Журнал");
        Check(updated.Methods.Where(r => r.Count == 1).All(r => r.AverageInterval == null && r.MedianInterval == null) &&
            markdown.Contains("## Методы API") && !markdown.Contains("secret"), "Single calls have no interval and Markdown omits query strings");
        var many = MethodSeries.Update([], Enumerable.Range(1, 20).Select(i => E(i, 1000 * i, i))).Single();
        Check(many.P95 == 19 && many.AverageDuration == 10.5, "P95 uses nearest rank");
        Check(MethodSeries.NameOf("/") == "/" && MethodSeries.NameOf("/orders") == "/orders" &&
            MethodSeries.NameOf("/v1/Trading/Order/Cancel/") == "/Order/Cancel/" &&
            MethodSeries.NameOf("/v1/Trading/Order%2FData/List") == "/Order%2FData/List",
            "The method label keeps the last two path segments, including trailing and escaped slashes");
    }

    internal static void Run(MainWindow owner, TraceSession session, Action<Func<bool>> wait, string? output)
    {
        CheckStatistics();
        var app = (App)Application.Current!;
        app.ApplyTheme("Paper");
        Resize(1080, 800);
        var journal = owner.FindControl<DataGrid>("Journal")!;
        var panel = owner.FindControl<Panel>("ToolWorkspaces")!;
        var menu = owner.FindControl<Menu>("CaptionMenu")!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "_Вид"));
        var summary = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Сводка выборки"));
        void Open() => summary.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        IEnumerable<T> Visible<T>() where T : Control => panel.GetVisualDescendants().OfType<T>().Where(item => item.IsEffectivelyVisible);
        Button Find(string name) => Visible<Button>().Single(button => Equals(button.Content, name) || AutomationProperties.GetName(button) == name);
        void Click(string name) => Find(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Resize(double width, double height)
        {
            owner.Width = width;
            owner.Height = height;
            // A pending compact resize can leave the last rows virtualized when screenshots are disabled.
            wait(() => Math.Abs(owner.ClientSize.Width - width) <= 1 && Math.Abs(owner.ClientSize.Height - height) <= 1);
        }
        void Shot(string name)
        {
            owner.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            if (output == null) return;
            Directory.CreateDirectory(output);
            using var frame = owner.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(output, name + ".png"));
        }

        var start = new DateTimeOffset(2026, 12, 16, 14, 32, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 16)));
        JournalImport.Entry Entry(string path, int ms, int duration, int status = 200, string verb = "GET") => new(
            new() { Url = "https://api.demo.test/v1/" + path, Method = verb },
            new() { Status = status, Text = "{}" }, start.AddMilliseconds(ms), duration);
        var sample = Enumerable.Range(0, 30).Select(i => Entry("quotes?id=" + i, 750 + 2000 * i, 80 + i % 17))
            .Concat(Enumerable.Range(0, 15).Select(i => Entry("portfolio", 1000 + 4000 * i, 112 + 8 * i)))
            .Concat(Enumerable.Range(0, 15).Select(i => Entry("events", 1500 + i / 5 * 27400 + i % 5 * 300,
                i is 2 or 8 ? 452 : 92, i is 2 or 8 ? 503 : 200, "POST")))
            .Concat(Enumerable.Range(0, 6).Select(i => Entry("notifications/unread", 2500 + i * 10000, 81)))
            .Concat(new[] { 5110, 16400, 17650, 47830 }.Select(t => Entry("orders", t, 526, t == 16400 ? 409 : 201, "POST")))
            .Append(Entry("session/refresh", 42300, 198, 200, "POST")).ToArray();
        session.Import(sample);
        wait(() => journal.ItemsSource?.Cast<Exchange>().Count() == 71);
        Open();
        wait(() => Visible<ComboBox>().Any());
        var category = Visible<ComboBox>().Single();
        Check(Equals(category.SelectedItem, "Методы API") && category.Items.Cast<string>().SequenceEqual(
            ["Долгие запросы", "Большие ответы", "Ошибки 4xx", "Ошибки 5xx", "Методы API"]),
            "A new summary defaults to API methods and offers the four existing record categories");
        wait(() => Visible<MethodSummaryView>().Any(view => view.Rows.Count == 6));
        var methods = Visible<MethodSummaryView>().Single();
        var list = Visible<ListBox>().Single();
        list.SelectedItem = methods.Rows.Single(r => r.Path == "/v1/events");
        wait(() => methods.Selected?.Path == "/v1/events" && Visible<MethodTimeline>().Any());
        Check(methods.Selected!.AverageInterval == 4000 && methods.Selected.MedianInterval == 300 &&
            methods.Selected.MaxInterval == 26200 && methods.Selected.Errors == 2, "Burst detection and initial timeline");
        Shot("timeline");
        var target = Find("Таблица");
        var point = target.TranslatePoint(new Rect(target.Bounds.Size).Center, owner)!.Value;
        owner.MouseMove(point);
        owner.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        owner.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        owner.MouseMove(new Point(5, 5));
        wait(() => !Visible<MethodTimeline>().Any());
        Shot("table");
        Click("Ошибки");
        Click("Шкала");
        Check(methods.Rows[0].Path == "/v1/events" && methods.Selected == methods.Rows[0], "Switch keeps selected method and error sort");
        app.ApplyTheme("Midnight");
        Shot("dark");
        Resize(830, 480);
        app.ApplyTheme("Harbor");
        Shot("narrow");
        Check(list.Bounds.Height > 30 && Find("Шкала").Bounds.Width > 0, "Compact window retains list and display switch");
        Resize(1080, 800);
        app.ApplyTheme("Paper");
        Click("Показать вызовы (15)");
        wait(() => Visible<ListBox>().Any(box => box.ItemCount == 15));
        var calls = Visible<ListBox>().Single();
        calls.SelectedIndex = 5;
        var selected = (Exchange)calls.SelectedItem!;
        Shot("calls");
        Click("Вернуться к сводке");
        Check(methods.Selected?.Path == "/v1/events" && methods.Rows[0] == methods.Selected, "Back retains method and ordering");
        Click("Показать вызовы (15)");
        Visible<ListBox>().Single().SelectedIndex = 5;
        Click("Перейти к записи");
        wait(() => (journal.SelectedItem as Exchange)?.Id == selected.Id);
        Check(journal.ItemsSource!.Cast<Exchange>().Count() == 71, "Opening a call leaves the original journal scope unchanged");
        Open();
        wait(() => Visible<ListBox>().Any(box => box.ItemCount == 15));
        Click("Вернуться к сводке");
        category.SelectedItem = "Большие ответы";
        category.SelectedItem = "Методы API";
        category.SelectedItem = "Ошибки 5xx";
        wait(() => Visible<ListBox>().Any(box => box.ItemCount == 2));
        Check(Visible<ListBox>().Single().Items.Cast<Exchange>().All(row => row.StatusClass == 5),
            "Fast category changes retain the latest selection");
        category.SelectedItem = "Ошибки 4xx";
        wait(() => Visible<ListBox>().Any(box => box.ItemCount == 1));
        category.SelectedItem = "Большие ответы";
        wait(() => Visible<ListBox>().Any(box => box.ItemCount == 10));
        category.SelectedItem = "Методы API";
        wait(() => methods.Rows.Count == 6);
        session.Import([Entry("events?test=1", 6000, 50, 429, "POST")]);
        wait(() => methods.Rows.Single(r => r.Path == "/v1/events").Count == 16);
        var added = methods.Rows.Single(r => r.Path == "/v1/events").Calls.Single(e => e.Response.Status == 429);
        session.Remove(added.Id);
        wait(() => methods.Rows.Single(r => r.Path == "/v1/events").Count == 15);
        Click("Скопировать Markdown");
        wait(() => owner.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult()?.Contains("## Методы API") == true);
        Check(methods.Selected?.Path == "/v1/events", "Live insertion, removal, selection and Markdown export");
        Click("Вернуться к журналу");
        owner.FindControl<TextBox>("UrlSearch")!.Text = "/v1/portfolio";
        wait(() => journal.ItemsSource.Cast<Exchange>().Count() == 15);
        Open();
        wait(() => methods.Rows.Count == 1 && methods.Selected?.Path == "/v1/portfolio");
        Check(methods.Selected!.AverageInterval == 4000, "Summary uses the filtered journal");
        Click("Вернуться к журналу");
        owner.FindControl<TextBox>("UrlSearch")!.Text = "/v1/missing";
        wait(() => !journal.ItemsSource.Cast<Exchange>().Any());
        Open();
        wait(() => Visible<TextBlock>().Any(label => label.Text == "В выборке нет HTTP-запросов."));
        Check(methods.Selected == null && !Find("Показать вызовы (0)").IsEnabled, "Empty selection clears the previous method and disables drill-down");

        Click("Вернуться к журналу");
        const string prefix = "/ui-api-mi/kib/itrd/mi_api/Trading";
        const string host = "https://invest.demo.test";
        string[] routes = ["/Order/List", "/Order/Cancel", "/Order/Move", "/Order/Info", "/Order/List", "/StopOrder/List"];
        int[] counts = [48, 12, 3, 1, 1, 1];
        session.Import(routes.SelectMany((route, i) => Enumerable.Range(0, counts[i]).Select(j =>
            new JournalImport.Entry(
                new() { Method = "POST", Url = (i == 4 ? "https://mobile.demo.test" : host) + prefix + route + "?id=" + j },
                new() { Status = i == 0 && j == 3 ? 503 : 200 }, start.AddMilliseconds(8300 * j + i * 1200), 90 + i * 7))));
        owner.FindControl<TextBox>("UrlSearch")!.Text = "/Trading/";
        wait(() => journal.ItemsSource.Cast<Exchange>().Count() == 66);
        Open();
        wait(() => methods.Rows.Count == routes.Length);
        list.SelectedItem = methods.Rows.Single(r => r.Count == 12);
        Click("Таблица");
        Shot("methods-long-table");
        CheckLabels();
        Click("Шкала");
        Resize(830, 800);
        app.ApplyTheme("Midnight");
        Shot("methods-long-timeline");
        CheckLabels();
        Click("Показать вызовы (12)");
        Shot("methods-long-calls");
        Check(Visible<TextBlock>().Any(label => label.Text == "/Order/Cancel"), "The call list keeps the operation visible");

        void CheckLabels()
        {
            var labels = list.GetVisualDescendants().OfType<TextBlock>().ToArray();
            bool Readable(string text) => labels.Any(label => label.Text == text && label.Bounds.Width > 0 &&
                label.TextLayout.TextLines is [{ HasCollapsed: false }]);
            Check(routes.All(Readable) && Readable("invest.demo.test") && Readable("mobile.demo.test") &&
                methods.Selected?.Address == host + prefix + "/Order/Cancel",
                "Common URL prefixes do not hide operations, and identical routes retain different hosts");
        }
    }
}
