using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static class PauseQueueChecks
{
    internal static void Run(MainWindow owner, RuleEngine engine, Action<Func<bool>> wait, string? screenshots)
    {
        static void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            Console.WriteLine("PASS " + message);
        }

        var app = (App)Application.Current!;
        string previousTheme = app.CurrentThemeKey;
        var previousRules = engine.Read();
        using var stop = new CancellationTokenSource();
        var menu = owner.FindControl<Menu>("CaptionMenu")!.Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, "_Инструменты")).Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, "Очередь пауз"));
        void Open() => menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Task<Packet> Exchange(string path, string body) => engine.ProcessAsync(new Packet
        {
            Url = "https://api.example.test" + path, Method = "POST", Text = body,
            Headers = [new("Content-Type", "application/json")]
        }, (request, _) => Task.FromResult(new Packet
        {
            Status = 200, Text = request.Text, Headers = [new("Content-Type", "application/json")]
        }), _ => { }, stop.Token);

        try
        {
            app.ApplyTheme("Studio");
            engine.Save(new RuleSet { Breakpoints = [
                new() { Name = "Создание заказа", Stage = "Request", Host = "api.example.test", Path = "/orders" },
                new() { Name = "Проверка доставки", Stage = "Response", Host = "api.example.test", Path = "/delivery" }
            ] });
            Open();
            var queue = owner.OwnedWindows.OfType<PauseQueueWindow>().Single();
            var list = queue.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "PauseList");
            Button Action(string caption) => queue.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, caption));
            void Press(string caption) => Action(caption).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BreakpointPauseEditor Editor() => queue.GetVisualDescendants().OfType<BreakpointPauseEditor>().Single();
            TextBox Input(string name) => Editor().GetVisualDescendants().OfType<TextBox>()
                .Single(box => AutomationProperties.GetName(box) == name);
            ToolTextEditor Body()
            {
                var tabs = Editor().GetVisualDescendants().OfType<TabControl>().Single();
                tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(t => Equals(t.Header, "Тело"));
                queue.UpdateLayout();
                return Editor().GetVisualDescendants().OfType<ToolTextEditor>().Single();
            }
            void EditValue(string tab, string value)
            {
                var tabs = Editor().GetVisualDescendants().OfType<TabControl>().Single();
                tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(t => Equals(t.Header, tab));
                wait(() => Editor().GetVisualDescendants().OfType<DataGridRow>().Any(row => row.IsEffectivelyVisible));
                var table = Editor().GetVisualDescendants().OfType<DataGrid>().Single();
                table.SelectedIndex = 0;
                table.CurrentColumn = table.Columns[1];
                table.Focus();
                Check(table.BeginEdit(), $"Start editing {tab}");
                wait(() => table.GetVisualDescendants().OfType<TextBox>().Any());
                table.GetVisualDescendants().OfType<TextBox>().Single().Text = value;
            }
            void Capture(string name)
            {
                if (screenshots == null) return;
                Directory.CreateDirectory(screenshots);
                var caption = queue.GetVisualDescendants().OfType<Border>().SingleOrDefault(b => b.Name == "WindowCaption");
                caption?.SetCurrentValue(Visual.IsVisibleProperty, true);
                queue.UpdateLayout();
                using var frame = queue.CaptureRenderedFrame()!;
                frame.Save(Path.Combine(screenshots, name + ".png"));
            }
            Open();
            Check(owner.OwnedWindows.OfType<PauseQueueWindow>().Count() == 1 && !queue.IsDialog &&
                !owner.GetVisualDescendants().OfType<ModalScrim>().Any() && owner.IsEnabled &&
                !Action("Продолжить").IsEnabled && !Action("Отменить обмен").IsEnabled &&
                !Action("Продолжить все").IsEnabled && Action("Правила брейкпоинтов").IsEnabled,
                "The empty modeless queue opens once and keeps rules and the journal available");

            var first = Exchange("/orders?view=short", """{"quantity":1}""");
            wait(() => list.Items.Count == 1 && list.SelectedIndex == 0);
            var request = Editor();
            Input("HTTP-метод").Text = "PUT";
            Input("Полный URL").Text = "https://api.example.test/orders?view=full";
            Body().Text = """{"quantity":2}""";
            var second = Exchange("/delivery", """{"status":"created"}""");
            wait(() => list.Items.Count == 2);
            Check(Editor() == request && Body().Text.Contains("2") && queue.OwnedWindows.Count == 0,
                "An arriving response leaves the active request editor and its draft intact");
            list.SelectedIndex = 1;
            var response = Editor();
            Input("HTTP-статус").Text = "700";
            Body().Text = "{";
            list.SelectedIndex = 0;
            Check(Editor() == request && Input("HTTP-метод").Text == "PUT" &&
                Input("Полный URL").Text!.EndsWith("view=full") && Body().Text == """{"quantity":2}""" &&
                !first.IsCompleted && !second.IsCompleted, "Switching exchanges preserves both drafts without continuing either");
            var third = Exchange("/orders?view=recent", """{"quantity":3}""");
            wait(() => list.Items.Count == 3);
            var original = (PendingPause)list.SelectedItem!;
            Capture("request");
            Press("Правила брейкпоинтов");
            wait(() => owner.GetVisualDescendants().OfType<ToolRuleList>().Any(tool => tool.IsEffectivelyVisible && tool.Bounds.Width > 0));
            var header = owner.FindControl<StackPanel>("WorkspaceTabItems")!;
            var close = header.GetVisualDescendants().OfType<Button>().Single(button =>
                AutomationProperties.GetName(button) == "Закрыть вкладку «Брейкпоинты»");
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Open();
            Check(queue.WindowState == WindowState.Normal && Editor() == request && Body().Text.Contains("2"),
                "Opening the breakpoint rules keeps the queue and its current draft");
            EditValue("Заголовки", "application/json; charset=utf-8");
            list.SelectedIndex = 1;
            list.SelectedIndex = 0;
            EditValue("Параметры URL", "summary");
            list.SelectedIndex = 1;
            list.SelectedIndex = 0;
            Press("Продолжить все");
            Check(list.SelectedIndex == 1 && Editor() == response && Input("HTTP-статус").Text == "700" &&
                Body().Text == "{" && engine.Pending.All(p => !p.Completion.IsCompleted),
                "An invalid response selects its draft and blocks the whole batch");
            Input("HTTP-статус").Text = "202";
            Press("Продолжить все");
            Check(engine.Pending.Count == 3 && engine.Pending.All(p => !p.Completion.IsCompleted),
                "Invalid JSON blocks the batch without releasing a valid request");
            Body().Text = """{"status":"approved"}""";
            Press("Продолжить");
            wait(() => second.IsCompleted && list.Items.Count == 2);
            Check(second.Result.Status == 202 && second.Result.Text.Contains("approved") && !first.IsCompleted && !third.IsCompleted,
                "Continue applies just the edited response");
            list.SelectedItem = original;
            Check(Editor() == request && Body().Text.Contains("2"), "A completed neighbor leaves the request draft intact");
            Press("Продолжить все");
            wait(() => first.IsCompleted && third.IsCompleted && list.Items.Count == 0);
            Check(original.Completion.Result.Method == "PUT" && original.Completion.Result.Url.EndsWith("view=summary") &&
                original.Completion.Result.Headers.Any(h => h.Value == "application/json; charset=utf-8") &&
                first.Result.Text == """{"quantity":2}""" && third.Result.Text == """{"quantity":3}""" &&
                !queue.GetVisualDescendants().OfType<BreakpointPauseEditor>().Any(),
                $"Continue all keeps in-cell edits and forwards untouched messages unchanged ({original.Completion.Result.Url}, {original.Completion.Result.Headers[0].Value})");

            var cancelled = Exchange("/orders", "{}");
            wait(() => list.Items.Count == 1);
            Press("Отменить обмен");
            wait(() => cancelled.IsCanceled && list.Items.Count == 0);
            Check(!Action("Отменить обмен").IsEnabled && !Action("Продолжить все").IsEnabled,
                "Cancelling removes the pause and disables the empty queue");
            var waiting = Exchange("/delivery", """{"status":"created"}""");
            wait(() => list.Items.Count == 1);
            var other = Exchange("/orders?view=short", "{}");
            wait(() => list.Items.Count == 2);
            var waitingEditor = Editor();
            engine.Pending.Single(p => p.Stage == "Request").Continue();
            wait(() => other.IsCompleted && list.Items.Count == 1);
            Check(Editor() == waitingEditor && !waiting.IsCompleted, "An external completion only removes its own row");
            app.ApplyTheme("Harbor");
            queue.Width = queue.MinWidth;
            queue.Height = queue.MinHeight;
            Capture("response");
            queue.Close();
            Check(!waiting.IsCompleted, "Closing the queue does not complete the exchange");
            engine.Pending.Single().Continue();
            wait(() => waiting.IsCompleted);
        }
        finally
        {
            stop.Cancel();
            foreach (var queue in owner.OwnedWindows.OfType<PauseQueueWindow>().ToArray()) queue.Close();
            engine.Save(previousRules);
            app.ApplyTheme(previousTheme);
        }
    }
}
