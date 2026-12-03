using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private static readonly string[] FilterFields = ["URL", "Хост", "Путь", "Метод", "Статус", "Алиас",
        "Тело запроса", "Тело ответа", "Заголовки запроса", "Заголовки ответа", "Всё"];
    private static readonly string[] FilterOperators = ["содержит", "не содержит", "равно", "не равно"];
    private sealed record JournalCondition(string Name, string Field, string Operator, string Value, bool Enabled)
    {
        internal bool Active => Enabled && !string.IsNullOrWhiteSpace(Value);
        internal bool Matches(Exchange row)
        {
            bool exact = Operator is "равно" or "не равно";
            bool Test(string value) => exact ? value.Equals(Value, StringComparison.OrdinalIgnoreCase)
                : value.Contains(Value, StringComparison.OrdinalIgnoreCase);
            bool FieldMatches(string field) => field switch
            {
                "URL" => exact ? Test(row.Request.Url) : row.UrlContains(Value),
                "Хост" => Test(row.Host), "Путь" => Test(row.Path), "Метод" => Test(row.Request.Method),
                "Статус" => Test(row.Response.Status.ToString()), "Алиас" => Test(row.Alias),
                "Тело запроса" => Test(row.Request.Text), "Тело ответа" => Test(row.Response.Text),
                "Заголовки запроса" => Test(Headers(row.Request)), "Заголовки ответа" => Test(Headers(row.Response)),
                _ => false
            };
            static string Headers(Packet packet) => string.Join("\n", packet.Headers.Select(h => $"{h.Name}: {h.Value}"));
            bool match = Field == "Всё" ? FilterFields.Any(FieldMatches) || Test(row.Comment) || Test(row.Note) : FieldMatches(Field);
            return Operator is "не равно" or "не содержит" ? !match : match;
        }
    }
    private sealed record FilterGroup(string Name, bool RequireAll, JournalCondition[] Conditions)
    {
        internal bool Matches(Exchange row)
        {
            var active = Conditions.Where(condition => condition.Active);
            return RequireAll ? active.All(condition => condition.Matches(row))
                : !active.Any() || active.Any(condition => condition.Matches(row));
        }
    }
    private sealed record JournalFilterSet(int Method, int Status, FilterGroup[] Groups);
    private FilterGroup[] filterGroups = [];
    private readonly DispatcherTimer urlDebounce = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private bool loadingFilters;

    private void ScheduleUrlSearch()
    {
        if (!ready) return;
        urlDebounce.Stop();
        urlDebounce.Start();
    }

    private void FinishFilterChange()
    {
        urlDebounce.Stop();
        UpdateFilterLabel();
        ApplyFilters();
        if (!ready || loadingFilters) return;
        journalConfig = journalConfig with { Filter = new(MethodFilter.SelectedIndex, StatusFilter.SelectedIndex, filterGroups) };
        SaveJournalConfiguration();
    }

    private void UpdateFilterLabel()
    {
        int count = filterGroups.Sum(group => group.Conditions.Count(condition => condition.Active)) +
            (MethodFilter.SelectedIndex > 0 ? 1 : 0) + (StatusFilter.SelectedIndex > 0 ? 1 : 0);
        FilterButton.Content = count == 0 ? "Фильтры…" : $"Фильтры · {count}";
    }

    private void ApplyFilterSet(JournalFilterSet set)
    {
        loadingFilters = true;
        MethodFilter.SelectedIndex = Math.Clamp(set.Method, 0, MethodFilter.ItemCount - 1);
        StatusFilter.SelectedIndex = Math.Clamp(set.Status, 0, StatusFilter.ItemCount - 1);
        filterGroups = set.Groups;
        loadingFilters = false;
        FinishFilterChange();
    }

    private void RememberUrl()
    {
        if (!ready || string.IsNullOrWhiteSpace(UrlSearch.Text)) return;
        string value = UrlSearch.Text.Trim();
        if (journalConfig.UrlHistory.FirstOrDefault() == value) return;
        journalConfig = journalConfig with
        {
            UrlHistory = journalConfig.UrlHistory.Prepend(value).Distinct(StringComparer.OrdinalIgnoreCase).Take(15).ToArray()
        };
        SaveJournalConfiguration();
    }

    private void OpenUrlHistory(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        foreach (string value in journalConfig.UrlHistory)
            menu.Items.Add(Command(value, () => { UrlSearch.Text = value; RememberUrl(); return Task.CompletedTask; }));
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "История пока пуста", IsEnabled = false });
        menu.ShowAt(UrlHistoryButton);
    }

    private void OpenFilterSets(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(Command("Без набора", () => { ApplyFilterSet(new(0, 0, [])); return Task.CompletedTask; }));
        foreach (var (name, value) in journalConfig.FilterSets.OrderBy(pair => pair.Key, StringComparer.CurrentCultureIgnoreCase))
            menu.Items.Add(Command(name, () => { ApplyFilterSet(value); return Task.CompletedTask; }));
        menu.ShowAt(FilterSetsButton);
    }

    private async void EditAdvancedFilters(object? sender, RoutedEventArgs e)
    {
        FilterButton.Flyout?.Hide();
        var draft = new List<Func<FilterGroup>>();
        var groups = new StackPanel { Spacing = 8 };
        var setName = Input("", "Название набора");
        var methods = MethodFilter.ItemsSource!.Cast<string>().ToArray();
        var statuses = StatusFilter.ItemsSource!.Cast<string>().ToArray();
        var method = Choices(methods, methods[Math.Max(0, MethodFilter.SelectedIndex)], "Метод");
        var status = Choices(statuses, statuses[Math.Max(0, StatusFilter.SelectedIndex)], "Статус");
        var names = new ComboBox { MinWidth = 210, PlaceholderText = "Сохранённые наборы" };
        var message = Note();
        Dictionary<string, JournalFilterSet> sets = new(journalConfig.FilterSets, StringComparer.OrdinalIgnoreCase);
        JournalFilterSet Read() => new(method.SelectedIndex, status.SelectedIndex, draft.Select(read => read()).ToArray());
        void RefreshNames(string? selected = null)
        {
            names.ItemsSource = sets.Keys.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            names.SelectedItem = selected;
        }
        void ShowSet(JournalFilterSet set)
        {
            method.SelectedIndex = Math.Clamp(set.Method, 0, methods.Length - 1);
            status.SelectedIndex = Math.Clamp(set.Status, 0, statuses.Length - 1);
            groups.Children.Clear();
            draft.Clear();
            foreach (var group in set.Groups) AddGroup(group);
        }
        void AddGroup(FilterGroup group)
        {
            var name = Input(group.Name, "Название группы");
            name.Width = 190;
            var match = Choices(["Все условия", "Любое условие"], group.RequireAll ? "Все условия" : "Любое условие", "Совпадение");
            var conditionRows = new StackPanel { Spacing = 4 };
            var conditions = new List<Func<JournalCondition>>();
            FilterGroup ReadGroup() => new(name.Text?.Trim() ?? "", match.SelectedIndex == 0, conditions.Select(read => read()).ToArray());
            void AddCondition(JournalCondition condition)
            {
                var enabled = new CheckBox { IsChecked = condition.Enabled };
                var label = Input(condition.Name, "Название условия");
                var field = Choices(FilterFields, condition.Field, "Поле");
                var comparison = Choices(FilterOperators, condition.Operator, "Сравнение");
                var value = Input(condition.Value, "Значение");
                var row = new Grid { ColumnDefinitions = new("Auto,110,145,112,*,Auto"), ColumnSpacing = 4 };
                JournalCondition ReadCondition() => new(label.Text ?? "", (string)field.SelectedItem!, (string)comparison.SelectedItem!,
                    value.Text ?? "", enabled.IsChecked == true);
                Control[] editors = [enabled, label, field, comparison, value,
                    Button("×", () => { conditions.Remove(ReadCondition); conditionRows.Children.Remove(row); })];
                for (int i = 0; i < editors.Length; i++) Add(row, editors[i], 0, i);
                conditions.Add(ReadCondition);
                conditionRows.Children.Add(row);
            }
            var content = new StackPanel { Spacing = 5 };
            var block = Panel(content);
            content.Children.Add(Row(name, match, Button("↑", () =>
            {
                int index = draft.IndexOf(ReadGroup);
                if (index <= 0) return;
                draft.RemoveAt(index); draft.Insert(index - 1, ReadGroup);
                groups.Children.RemoveAt(index); groups.Children.Insert(index - 1, block);
            }), Button("Удалить группу", () => { draft.Remove(ReadGroup); groups.Children.Remove(block); })));
            content.Children.Add(conditionRows);
            content.Children.Add(Button("+ Добавить условие", () => AddCondition(new("", "URL", "содержит", "", true))));
            foreach (var condition in group.Conditions) AddCondition(condition);
            groups.Children.Add(block);
            draft.Add(ReadGroup);
        }
        var named = Row(names, Button("Выбрать", () =>
        {
            if (names.SelectedItem is string name && sets.TryGetValue(name, out var saved)) { setName.Text = name; ShowSet(saved); }
        }), Button("Удалить набор", () =>
        {
            if (names.SelectedItem is not string name) return;
            sets.Remove(name); setName.Clear(); RefreshNames();
        }), Button("Переименовать", () =>
        {
            if (names.SelectedItem is not string old || !sets.TryGetValue(old, out var saved)) return;
            string name = setName.Text?.Trim() ?? "";
            if (name.Length == 0 || !old.Equals(name, StringComparison.OrdinalIgnoreCase) && sets.ContainsKey(name))
            {
                Message(message, "Введите свободное название набора.", "Error");
                return;
            }
            sets.Remove(old); sets[name] = saved; RefreshNames(name);
        }));
        setName.Width = 280;
        var buttons = Row(setName, Button("Сохранить набор", () =>
        {
            string name = setName.Text?.Trim() ?? "";
            if (name.Length == 0) { Message(message, "Введите название набора.", "Error"); return; }
            sets[name] = Read(); RefreshNames(name); Message(message, $"Набор «{name}» сохранён в редакторе.");
        }));
        var pane = new StackPanel { Width = 740, Spacing = 7, Children =
        {
            named, buttons, Row(Field("Метод", method), Field("Статус", status)),
            Row(Button("+ Добавить группу", () => AddGroup(new($"Группа {groups.Children.Count + 1}", false,
                [new("", "URL", "содержит", "", true)]))),
                Button("Сбросить условия", () => ShowSet(new(0, 0, [])))),
            new ScrollViewer { MaxHeight = 380, Content = groups }, message
        }};
        RefreshNames();
        ShowSet(new(MethodFilter.SelectedIndex, StatusFilter.SelectedIndex, filterGroups));
        if (!await Dialog("Фильтры журнала · список наборов", pane, "Применить")) return;
        journalConfig = journalConfig with { FilterSets = sets };
        ApplyFilterSet(Read());
    }
}
