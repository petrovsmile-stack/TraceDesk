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
using static TraceDesk.Avalonia.JournalFilters;

internal static class JournalCellChecks
{
    internal static void Run(MainWindow owner, TraceSession session, Action<Func<bool>> wait, string? screenshots)
    {
        var journal = owner.FindControl<DataGrid>("Journal")!;
        var search = owner.FindControl<TextBox>("UrlSearch")!;
        var tags = owner.FindControl<StackPanel>("FilterTags")!;
        var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        if (screenshots != null) Directory.CreateDirectory(screenshots);
        owner.Width = 1360;
        search.Text = "order";
        const string query = "groupBy=accounts&offset=0&pageSize=50";
        JournalImport.Entry Entry(string url, string body = "") => new(new() { Method = "POST", Url = url, Text = body },
            new() { Status = 200, Text = "{}" }, DateTimeOffset.UtcNow, 2151);
        session.Import([
            Entry("https://orders.test/api/list?groupBy=date"),
            Entry("https://other.test/order?" + query),
            Entry("https://orders.test/api/count", """{"groupBy":"accounts"}"""),
            Entry("https://orders.test/api/search?" + query)
        ]);
        Exchange[] Rows() => journal.ItemsSource?.Cast<Exchange>().ToArray() ?? [];
        wait(() => Rows().Length == 4);
        var row = Rows().Single(r => r.Path == "/api/search");
        var parameters = Column("Параметры запроса");
        journal.ScrollIntoView(row, parameters);
        wait(() => parameters.GetCellContent(row)?.Bounds.Width > 0);

        Click(Position("Метод", 1));
        Check(journal.SelectedItem == row && Value() == null && Copy() == "POST", "single click and whole-cell copy");
        Command(Position("Хост", 2), journal.ContextMenu!, "Добавить в фильтры");
        wait(() => Rows().Length == 3);
        Check(Rows().All(r => r.Host == row.Host) && tags.Children.Count == 1 && search.Text == "order",
            "right-click filters the pointed column, preserving search");
        Command(Position("Хост", 2), journal.ContextMenu!, "Добавить в фильтры");
        Check(tags.Children.Count == 1, "an identical condition is not duplicated");
        TagAction("Приостановить условие «orders.test»");
        wait(() => Rows().Length == 4);
        Command(Position("Хост", 2), journal.ContextMenu!, "Добавить в фильтры");
        wait(() => Rows().Length == 3);
        Check(tags.Children.Count == 1, "adding a paused condition resumes it");

        var start = Position("Параметры запроса", 8);
        var end = Position("Параметры запроса", 16);
        owner.MouseMove(start);
        owner.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        owner.MouseMove(end, RawInputModifiers.LeftMouseButton);
        owner.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
        Check(Value() is { IsReadOnly: true, SelectedText: "accounts" } && Copy() == "accounts",
            $"drag selects and copies only a fragment (selected '{Value()?.SelectedText}')");
        var app = (App)Application.Current!;
        var original = app.CurrentThemeKey;
        foreach (var theme in new[] { "Paper", "Midnight", "Harbor" })
        {
            app.ApplyTheme(theme);
            owner.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            if (screenshots != null)
            {
                using var frame = owner.CaptureRenderedFrame()!;
                frame.Save(Path.Combine(screenshots, $"selection-{theme}.png"));
            }
            Check(Value()!.SelectedText == "accounts" && Value()!.Bounds.Height <= journal.RowHeight,
                $"selection survives theme change in {theme}");
        }
        app.ApplyTheme(original);
        Command(Position("Параметры запроса", 11), Value()!.ContextMenu!, "Добавить в фильтры");
        wait(() => Rows().Length == 2);
        Check(Value() == null && Rows().All(r => r.Host == row.Host && r.RequestParameters.Contains("accounts")) &&
            tags.Children.Count == 2, "fragment filter matches query and body preview together with the host");
        var aliasPoint = Position("Алиас", 2);
        Click(aliasPoint);
        Click(aliasPoint);
        Check(Value()?.SelectedText == row.Path && Copy() == row.Path, "double-click selects the complete path in the alias cell");
        KeyStroke(Key.Escape, PhysicalKey.Escape);
        Check(Value() == null && journal.SelectedItem == row, "Escape keeps the journal row selected");
        journal.CurrentColumn = parameters;
        KeyStroke(Key.Enter, PhysicalKey.Enter);
        Check(Value()?.SelectedText == query, "Enter selects the full parameter value");
        KeyStroke(Key.End, PhysicalKey.End);
        KeyStroke(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Check(Copy() == "0", "keyboard selection reaches beyond the visible end of a clipped cell");
        KeyStroke(Key.A, PhysicalKey.A, modifier);
        Check(Copy() == query && journal.SelectedItems.Count == 1, "Select All is confined to the active value");
        KeyStroke(Key.Escape, PhysicalKey.Escape);
        Click(Position("Метод", 2), MouseButton.Right);
        wait(() => journal.ContextMenu!.IsOpen);
        var commands = journal.ContextMenu!.ItemsView.OfType<MenuItem>().Select(item => item.Header).ToArray();
        Check(!commands.Contains("Выделить значение") && commands.Contains("Добавить в фильтры"),
            "row menu keeps filtering without a separate selection command");
        journal.ContextMenu.Close();
        Check(CellCondition(row, "Алиас", "") is { Field: "Путь" } && CellCondition(row, "◷", "") is
            { Field: "Длительность", Value: "2151" } && CellCondition(row, "Параметры запроса", "accounts") is
            { Field: "Параметры запроса", Operator: "содержит", ReadsPayload: true }, "cell filter mapping");
        foreach (var column in journal.Columns)
        {
            string field = (string)column.Header!;
            if (CellCondition(row, field, "") is { } condition)
                Check(condition.Matches(row), $"filter on {field} retains its source");
        }
        TagAction("Убрать условие «accounts»");
        wait(() => Rows().Length == 3);
        TagAction("Убрать условие «orders.test»");
        wait(() => Rows().Length == 4);
        Check(tags.Children.Count == 0 && !owner.FindControl<Button>("ClearFiltersButton")!.IsEnabled &&
            search.Text == "order", "removing the last cell condition leaves only search");

        foreach (var header in new[] { "Алиас", "URL", "Путь" })
        {
            var column = Column(header);
            column.IsVisible = true;
            journal.SelectedItem = Rows().First(other => other != row);
            journal.ScrollIntoView(row, column);
            owner.UpdateLayout();
            var cell = column.GetCellContent(row)!.FindAncestorOfType<DataGridCell>()!;
            var padding = new Point(cell.Bounds.Width - 3, cell.Bounds.Height - 3);
            Click(cell.TranslatePoint(padding, owner)!.Value);
            Check(journal.SelectedItem == row && journal.CurrentColumn == column && Value() == null,
                $"clicking the empty corner of {header} selects its row and column");
        }

        void TagAction(string prefix) => tags.GetVisualDescendants().OfType<Button>().Single(button =>
            AutomationProperties.GetName(button)?.StartsWith(prefix, StringComparison.Ordinal) == true)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        DataGridColumn Column(string header) => journal.Columns.Single(c => Equals(c.Header, header));
        TextBox? Value() => journal.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(t => t.Classes.Contains("journalValue"));
        Point Position(string header, int index)
        {
            journal.ScrollIntoView(row, Column(header));
            owner.UpdateLayout();
            var content = Column(header).GetCellContent(row)!;
            var label = content as TextBlock ?? content.GetVisualDescendants().OfType<TextBlock>().First();
            var rect = label.TextLayout.HitTestTextPosition(index);
            return label.TranslatePoint(new Point(rect.X + 0.1, rect.Center.Y), owner)!.Value;
        }
        void Click(Point point, MouseButton button = MouseButton.Left)
        {
            owner.MouseMove(point);
            owner.MouseDown(point, button, RawInputModifiers.None);
            owner.MouseUp(point, button, RawInputModifiers.None);
        }
        void Command(Point point, ContextMenu menu, string title)
        {
            Click(point, MouseButton.Right);
            wait(() => menu.IsOpen);
            menu.ItemsView.OfType<MenuItem>().Single(item => Equals(item.Header, title))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
        }
        void KeyStroke(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            owner.KeyPress(key, modifiers, physical, null);
            owner.KeyRelease(key, modifiers, physical, null);
        }
        string? Copy()
        {
            KeyStroke(Key.C, PhysicalKey.C, modifier);
            var copied = owner.Clipboard!.TryGetTextAsync();
            wait(() => copied.IsCompleted);
            return copied.GetAwaiter().GetResult();
        }
        static void Check(bool success, string label)
        {
            if (!success) throw new Exception(label);
            Console.WriteLine("PASS " + label);
        }
    }
}
