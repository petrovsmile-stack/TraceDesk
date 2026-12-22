using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static class RequestRepeatUiChecks
{
    private const string Header = "Интервал повторов";

    internal static void Run(MainWindow owner, string profile, TraceSession session, Action<Func<bool>> wait)
    {
        var journal = owner.FindControl<DataGrid>("Journal")!;
        var view = owner.FindControl<Menu>("CaptionMenu")!.Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, "_Вид")).Items.OfType<MenuItem>().ToArray();
        var toggle = view.Single(item => item.Name == "RepeatIntervalsMenu");
        var originalTemplates = journal.Columns.OfType<DataGridTemplateColumn>()
            .ToDictionary(column => column, column => column.CellTemplate);
        if (toggle.ToggleType != MenuItemToggleType.None || !ShowsMenuAction(false) ||
            journal.Columns.Any(column => Equals(column.Header, Header)))
            throw new Exception("Unexpected initial repeat interval settings.");
        CheckFormat();

        const string url = "https://repeat.test/items?mode=1";
        var start = DateTimeOffset.UtcNow.AddMinutes(-1);
        JournalImport.Entry Entry(int seconds, string body, int status, string address = url) =>
            new(new() { Method = "POST", Url = address, Text = body }, new() { Status = status }, start.AddSeconds(seconds), 15);
        session.Import([Entry(0, "A", 200), Entry(3, "B", 200), Entry(12, "A", 503)], "test.har");
        wait(() => journal.ItemsSource?.Cast<Exchange>().Count() == 3);

        var repeat = journal.ItemsSource!.Cast<Exchange>().Single(row => row.Response.Status == 503);
        Toggle(true);
        SetColumns(true, true, true);
        CheckBadge("Алиас", "12с");
        Console.WriteLine($"Repeat badge for 12 seconds: {Badges().Single().Bounds.Width:0.##} DIP.");
        if (ToolTip.GetTip(Badges().Single()) is not string hint || !hint.Contains("№1", StringComparison.Ordinal))
            throw new Exception("The interval tooltip did not identify the previous request.");

        session.Import([Entry(9, "A", 200)], "later-import.har");
        CheckBadge("Алиас", "3,0с");
        session.Remove(4);
        CheckBadge("Алиас", "12с");
        SetColumns(false, true, true);
        CheckBadge("Путь", "12с");
        SetColumns(false, false, true);
        CheckBadge("URL", "12с");
        SetColumns(false, false, false);
        wait(() => !Badges().Any());
        SetColumns(true, true, true);
        CheckBadge("Алиас", "12с");

        session.Import([Entry(-10000, "depth", 210), Entry(-6400, "depth", 211), Entry(-2799, "depth", 212)]);
        wait(() => journal.ItemsSource?.Cast<Exchange>().Count() == 6);
        repeat = journal.ItemsSource!.Cast<Exchange>().Single(row => row.Response.Status == 211);
        if (Badges().Any()) throw new Exception("A historical pair appeared outside the analysis window.");
        SetMinutes("RepeatWindowMinutes", 60, 180);
        CheckBadge("Алиас", "1ч00м");
        repeat = journal.ItemsSource!.Cast<Exchange>().Single(row => row.Response.Status == 212);
        wait(() => !Badges().Any());
        SetMinutes("RepeatDepthMinutes", 60, 61);
        CheckBadge("Алиас", "1ч00м");
        SetMinutes("RepeatDepthMinutes", 61, 60);
        wait(() => !Badges().Any());
        repeat = journal.ItemsSource!.Cast<Exchange>().Single(row => row.Response.Status == 211);
        CheckBadge("Алиас", "1ч00м");
        SetMinutes("RepeatWindowMinutes", 180, 60);
        wait(() => !Badges().Any());

        const string otherQuery = "https://repeat.test/items?mode=2";
        session.Import([Entry(6, "A", 200, otherQuery), Entry(10, "different", 200, otherQuery)]);
        wait(() => journal.ItemsSource?.Cast<Exchange>().Count() == 8);
        repeat = journal.ItemsSource!.Cast<Exchange>().Single(row => row.Response.Status == 503);
        CheckBadge("Алиас", "12с");
        if (journal.GetVisualDescendants().OfType<RepeatIntervalBadge>().Any(cell =>
            cell.IsEffectivelyVisible && cell.DataContext is Exchange { Response.Status: 211 }))
            throw new Exception("Shrinking the analysis window retained a historical interval.");
        SetMatching(true, false);
        CheckBadge("Алиас", "9с");
        SetMatching(true, true);
        CheckBadge("Алиас", "2,0с");
        SetMatching(false, true);
        CheckBadge("Алиас", "6с");
        SetMatching(false, false);
        CheckBadge("Алиас", "12с");
        Console.WriteLine("PASS saved body and query options independently regroup existing requests.");

        Toggle(false);
        wait(() => !journal.GetVisualDescendants().OfType<RepeatIntervalBadge>().Any());
        if (originalTemplates.Any(pair => !ReferenceEquals(pair.Key.CellTemplate, pair.Value)))
            throw new Exception("Disabling repeat badges did not restore the journal cell templates.");
        Console.WriteLine("PASS repeat interval badge: toggle, priority, formatting, late results, deletion, and inclusive saved depth.");

        IEnumerable<RepeatIntervalBadge> Badges() => journal.GetVisualDescendants().OfType<RepeatIntervalBadge>()
            .Where(cell => cell.DataContext is Exchange row && row.Id == repeat.Id && cell.IsEffectivelyVisible);

        void CheckBadge(string target, string value)
        {
            var column = journal.Columns.Single(column => Equals(column.Header, target));
            journal.ScrollIntoView(repeat, column);
            wait(() => Badges().Select(cell => (cell.ColumnName, cell.Text)).SequenceEqual([(target, value)]));
            var badge = Badges().Single();
            wait(() => badge.Bounds.Width > 0 && badge.Child is TextBlock { DesiredSize.Width: > 0 });
            double insets = badge.Bounds.Width - badge.Child!.DesiredSize.Width;
            if (Math.Abs(insets - 2) > 1)
                throw new Exception($"Repeat badge adds {insets:0.##} DIP around its text instead of 2 DIP.");
        }

        bool ShowsMenuAction(bool enabled) =>
            Equals(toggle.Header, enabled ? "Скрыть интервалы повторов" : "Показать интервалы повторов") &&
            toggle.Icon is IconGlyph icon && icon.Kind == (enabled ? "Clock" : "ClockOff");

        void Toggle(bool enabled)
        {
            toggle.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            wait(() => ShowsMenuAction(enabled));
            using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(profile, "journal-ui.json")));
            bool saved = config.RootElement.TryGetProperty("ShowRepeatIntervals", out var value) && value.GetBoolean();
            if (saved != enabled) throw new Exception("Repeat badge visibility was not persisted.");
        }

        void SetColumns(bool alias, bool path, bool address)
        {
            view.Single(item => Equals(item.Header, "Настроить столбцы…")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var dialog = owner.OwnedWindows.Single(window => window.Title == "Столбцы журнала");
            var choices = dialog.GetVisualDescendants().OfType<CheckBox>().ToArray();
            choices.Single(box => Equals(box.Content, "Алиас")).IsChecked = alias;
            choices.Single(box => Equals(box.Content, "Путь")).IsChecked = path;
            choices.Single(box => Equals(box.Content, "URL")).IsChecked = address;
            dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Сохранить"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            wait(() => !dialog.IsVisible);
        }

        void SetMatching(bool ignoreBody, bool ignoreQuery)
        {
            var dialog = SettingsChecks.Open(owner, "SettingsJournal");
            SettingsChecks.Get<CheckBox>(dialog, "RepeatIgnoreBody").IsChecked = ignoreBody;
            SettingsChecks.Get<CheckBox>(dialog, "RepeatIgnoreQuery").IsChecked = ignoreQuery;
            SettingsChecks.Press(dialog, "Сохранить");
            wait(() => !dialog.IsVisible);
            using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(profile, "journal-ui.json")));
            var saved = config.RootElement.GetProperty("RepeatOptions").Deserialize<RequestRepeatOptions>();
            if (saved != new RequestRepeatOptions(ignoreBody, ignoreQuery))
                throw new Exception("Repeat matching options were not persisted.");
        }

        void SetMinutes(string name, int previous, int next)
        {
            var dialog = SettingsChecks.Open(owner, "SettingsJournal");
            var depth = SettingsChecks.Get<NumericUpDown>(dialog, name);
            if (depth.Value != previous) throw new Exception($"Expected {name} to be {previous} minutes.");
            depth.Value = next;
            dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Сохранить"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            wait(() => !dialog.IsVisible);
            using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(profile, "journal-ui.json")));
            if (config.RootElement.GetProperty(name).GetInt32() != next)
                throw new Exception($"{name} was not persisted.");
        }
    }

    private static void CheckFormat()
    {
        (long Milliseconds, string Value)[] cases = [
            (999, "999мс"), (1000, "1,0с"), (4999, "4,9с"), (5000, "5с"), (59999, "59с"),
            (60000, "1м00с"), (635000, "10м35с"), (3599999, "59м59с"), (3600000, "1ч00м")
        ];
        foreach (var (milliseconds, value) in cases)
            if (RepeatIntervalBadge.Format(milliseconds * TimeSpan.TicksPerMillisecond) != value)
                throw new Exception($"Unexpected repeat interval format at {milliseconds} ms.");
    }
}
