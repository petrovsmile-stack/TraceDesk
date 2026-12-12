using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static class AliasRuleOrderChecks
{
    internal static void Seed(string profile) =>
        File.WriteAllText(Path.Combine(profile, "journal-ui.json"), """
            {"AliasRules":[{"Template":"Первый"},{"Template":"Второй"},{"Template":"Третий","Enabled":false}]}
            """);

    internal static void Run(MainWindow owner, string profile, TraceSession session, Action<Func<bool>> wait)
    {
        ((App)Application.Current!).ApplyTheme("Harbor");
        session.Import([new(new() { Method = "GET", Url = "https://alias.test/items" }, new() { Status = 200 },
            DateTimeOffset.UtcNow, 1)]);
        var journal = owner.FindControl<DataGrid>("Journal")!;
        wait(() => journal.ItemsSource?.Cast<Exchange>().SingleOrDefault()?.Alias == "Первый");

        var menu = owner.FindControl<Menu>("CaptionMenu")!.Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, "_Инструменты")).Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, "Правила алиасов…"));
        var (dialog, table) = Open();
        CheckRows(table, "Первый", "Второй", "Третий");
        var selected = (AliasRule)RenderedRows(table)[1].DataContext!;
        Click(dialog, RenderedRows(table)[1], new Point(85, RenderedRows(table)[1].Bounds.Height / 2));
        if (!ReferenceEquals(table.SelectedItem, selected)) throw new Exception("Clicking a rule did not select it.");

        ClickButton(dialog, "Выше");
        CheckRows(table, "Второй", "Первый", "Третий");
        if (!ReferenceEquals(table.SelectedItem, selected) || !FindButton(dialog, "Сохранить").IsEnabled)
            throw new Exception("Moving a rule did not retain selection and mark the draft as changed.");

        ClickButton(dialog, "Ниже");
        CheckRows(table, "Первый", "Второй", "Третий");
        if (FindButton(dialog, "Сохранить").IsEnabled) throw new Exception("Restoring the original order changed the draft.");

        ClickButton(dialog, "Выше");
        CheckRows(table, "Второй", "Первый", "Третий");
        ClickButton(dialog, "Сохранить");
        wait(() => !dialog.IsVisible && journal.ItemsSource?.Cast<Exchange>().Single().Alias == "Второй");
        using (var saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(profile, "journal-ui.json"))))
        {
            var rules = saved.RootElement.GetProperty("AliasRules").EnumerateArray().ToArray();
            if (!rules.Select(rule => rule.GetProperty("Template").GetString()).SequenceEqual(["Второй", "Первый", "Третий"])
                || rules[2].GetProperty("Enabled").GetBoolean())
                throw new Exception("Saved rule order or enabled states do not match the editor.");
        }

        (dialog, table) = Open();
        CheckRows(table, "Второй", "Первый", "Третий");
        table.SelectedItem = RenderedRows(table)[0].DataContext;
        if (table.SelectedItem is not AliasRule { Template: "Второй" })
            throw new Exception("Selecting the first rule after reopening did not take effect.");
        FindButton(dialog, "Ниже").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CheckRows(table, "Первый", "Второй", "Третий");
        FindButton(dialog, "Отмена").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        wait(() => !dialog.IsVisible);
        (dialog, table) = Open();
        CheckRows(table, "Второй", "Первый", "Третий");
        FindButton(dialog, "Отмена").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        wait(() => !dialog.IsVisible);
        Console.WriteLine("PASS alias rules: pointer selection, moving up and down, saved priority, and cancelling a move.");

        (Window Window, DataGrid Table) Open()
        {
            menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var window = owner.OwnedWindows.Single(candidate => candidate.Title == "Правила алиасов" && candidate.IsVisible);
            return (window, window.GetVisualDescendants().OfType<DataGrid>().Single());
        }

        void CheckRows(DataGrid grid, params string[] expected)
        {
            string[] Actual() => RenderedRows(grid).Select(row => ((AliasRule)row.DataContext!).Template).ToArray();
            try { wait(() => Actual().SequenceEqual(expected)); }
            catch (TimeoutException ex)
            {
                throw new InvalidOperationException($"Expected [{string.Join(", ", expected)}], displayed [{string.Join(", ", Actual())}].", ex);
            }
        }

        void ClickButton(Window window, string label)
        {
            var button = FindButton(window, label);
            wait(() => button.Bounds.Width > 0);
            Click(window, button, new Rect(button.Bounds.Size).Center);
        }
    }

    private static DataGridRow[] RenderedRows(DataGrid grid) =>
        grid.GetVisualDescendants().OfType<DataGridRow>().Where(row => row.DataContext is AliasRule && row.IsEffectivelyVisible)
            .OrderBy(row => row.TranslatePoint(default, grid)?.Y).ToArray();

    private static Button FindButton(Window window, string label) =>
        window.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, label));

    private static void Click(Window window, Control target, Point location)
    {
        var point = target.TranslatePoint(location, window)!.Value;
        window.MouseDown(point, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
    }
}
