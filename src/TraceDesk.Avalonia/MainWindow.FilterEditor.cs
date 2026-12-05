using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using System.Text.Json;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private static JournalCondition BlankCondition() => new("", "URL", "содержит", "", true);

    private static TextBlock FilterHeading(string text) => new()
    {
        Text = text, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center
    };

    private static ToggleButton FilterChip(string label, string ink, string hint)
    {
        var text = Label(label);
        text.Bind(TextBlock.ForegroundProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(ink));
        var chip = new ToggleButton { Content = text, Classes = { "quickFilter" } };
        AutomationProperties.SetName(chip, label);
        ToolTip.SetTip(chip, hint);
        return chip;
    }

    private async void EditAdvancedFilters(object? sender, RoutedEventArgs e)
    {
        var window = new Window
        {
            Title = "Фильтры журнала", Width = 780, Height = 595, MinWidth = 640, MinHeight = 390,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var method = Choices(FilterMethods, FilterMethods[selectedMethod], "Метод");
        method.MinWidth = 160;
        var protocols = FilterProtocols.ToDictionary(p => p, p => FilterChip(p, "Ink", p == "WS" ? "WebSocket: ws:// и wss://" : p));
        string[] inks = ["JsonLiteral", "Live", "Accent", "JsonNumber", "Error"];
        string[] meanings = ["Информационные", "Успешные", "Перенаправления", "Ошибки клиента", "Ошибки сервера"];
        var statuses = Enumerable.Range(1, 5).ToDictionary(s => s, s => FilterChip(FilterStatuses[s], inks[s - 1],
            $"{meanings[s - 1]} · {s}00–{s}99"));
        var groups = new StackPanel { Spacing = 6 };
        var cards = new List<FilterGroupCard>();
        var expression = Note();
        expression.MaxLines = 3;
        expression.TextTrimming = TextTrimming.CharacterEllipsis;
        var result = Note();
        var check = new Button { Content = "Проверить", Classes = { "tool" } };
        ToolTip.SetTip(check, "Посчитать совпадения с учётом поиска по URL и выбора хостов и приложений.");
        CancellationTokenSource? counting = null;
        bool loading = false;
        Action? refreshPreset = null;
        JournalFilterSet Read() => new(method.SelectedIndex, 0, cards.Select(card => card.Read())
            .Select(g => g with { Conditions = g.Conditions.Where(c => !string.IsNullOrWhiteSpace(c.Value) || c.Name.Length > 0).ToArray() })
            .Where(g => g.Conditions.Length > 0 || g.Name.Length > 0).ToArray(),
            protocols.Where(p => p.Value.IsChecked == true).Select(p => p.Key).ToArray(),
            statuses.Where(s => s.Value.IsChecked == true).Select(s => s.Key).ToArray());
        void Changed()
        {
            if (loading) return;
            counting?.Cancel();
            check.IsEnabled = true;
            result.Text = "";
            var set = Read();
            var parts = new List<string>();
            if (set.Method > 0) parts.Add(FilterMethods[set.Method]);
            if (set.Protocols is { Length: > 0 } selected) parts.Add("Протокол: " + string.Join(" или ", selected));
            if (set.StatusClasses is { Length: > 0 } codes) parts.Add("Статус: " + string.Join(" или ", codes.Select(s => FilterStatuses[s])));
            foreach (var group in set.Groups)
            {
                var active = group.Conditions.Where(c => c.Active).Select(c => $"{c.Field} {c.Operator} «{c.Value}»").ToArray();
                if (active.Length > 0) parts.Add(active.Length == 1 ? active[0] :
                    "(" + string.Join(group.RequireAll ? " И " : " ИЛИ ", active) + ")");
            }
            expression.Text = parts.Count == 0 ? "Любой метод, протокол и статус." : string.Join(" И ", parts);
            ToolTip.SetTip(expression, expression.Text);
            refreshPreset?.Invoke();
        }
        check.Click += async (_, _) =>
        {
            using var work = new CancellationTokenSource();
            counting = work;
            check.IsEnabled = false;
            result.Text = "Подсчёт…";
            try
            {
                var matches = CreateFilter(Read());
                var snapshot = entries.Values.ToArray();
                int count = await Task.Run(() => snapshot.Count(row =>
                {
                    work.Token.ThrowIfCancellationRequested();
                    return matches(row);
                }), work.Token);
                if (!work.IsCancellationRequested) result.Text = $"Совпадений: {count:N0} из {snapshot.Length:N0}";
            }
            catch (OperationCanceledException) when (work.IsCancellationRequested) { }
            catch (Exception ex) { if (!work.IsCancellationRequested) result.Text = ex.Message; }
            finally { if (counting == work) { counting = null; check.IsEnabled = true; } }
        };
        window.Closed += (_, _) => counting?.Cancel();
        void RebuildGroups()
        {
            groups.Children.Clear();
            for (int i = 0; i < cards.Count; i++)
            {
                var card = cards[i];
                if (i > 0) groups.Children.Add(Note("И"));
                card.SetGroupPosition(i, cards.Count);
                groups.Children.Add(card);
            }
        }
        void AddGroup(FilterGroup group)
        {
            var card = new FilterGroupCard(group, Changed);
            card.Remove.Click += (_, _) =>
            {
                cards.Remove(card);
                RebuildGroups();
                Changed();
            };
            card.Up.Click += (_, _) =>
            {
                int i = cards.IndexOf(card);
                if (i <= 0) return;
                (cards[i], cards[i - 1]) = (cards[i - 1], cards[i]);
                RebuildGroups();
                Changed();
            };
            cards.Add(card);
            RebuildGroups();
            Changed();
        }
        void Load(JournalFilterSet set)
        {
            loading = true;
            method.SelectedIndex = Math.Clamp(set.Method, 0, FilterMethods.Length - 1);
            foreach (var (protocol, chip) in protocols) chip.IsChecked = set.Protocols?.Contains(protocol, StringComparer.OrdinalIgnoreCase) == true;
            var savedStatuses = set.ReadStatuses();
            foreach (var (code, chip) in statuses) chip.IsChecked = savedStatuses.Contains(code);
            cards.Clear();
            groups.Children.Clear();
            foreach (var group in set.Groups) AddGroup(group);
            if (cards.Count == 0) AddGroup(new("", false, [BlankCondition()]));
            loading = false;
            Changed();
        }
        method.SelectionChanged += (_, _) => Changed();
        foreach (var chip in protocols.Values.Concat(statuses.Values)) chip.IsCheckedChanged += (_, _) => Changed();
        var basic = new WrapPanel
        {
            ItemSpacing = 16, LineSpacing = 8, Children =
            {
                Field("Метод запроса", method),
                Field("Протокол", Row(protocols.Values.ToArray())),
                Field("Статус ответа", Row(statuses.Values.ToArray()))
            }
        };
        var presets = FilterPresets(window, Read, Load, out var clearPreset, out var refreshSavedPreset);
        refreshPreset = refreshSavedPreset;
        var body = new StackPanel { Spacing = 10, Children =
        {
            basic, FilterHeading("Условия"), groups,
            Button("Добавить группу условий", () => AddGroup(new("", false, [BlankCondition()]))),
            presets
        }};
        var apply = new Button { Classes = { "tool", "primary" }, Content = "Применить к журналу", IsDefault = true };
        apply.Click += (_, _) => window.Close(true);
        var cancel = new Button { Classes = { "tool" }, Content = "Отмена", IsCancel = true };
        cancel.Click += (_, _) => window.Close(false);
        var reset = Button("Сбросить фильтр", () => { clearPreset(); Load(new(0, 0, [])); });
        var layout = new Grid { Margin = new Thickness(16), RowDefinitions = new("*,Auto,Auto"), RowSpacing = 12 };
        Add(layout, new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, 0);
        var preview = new StackPanel { Spacing = 4, Children = { FilterHeading("Правило отбора"), expression, Footer(result, check) } };
        Add(layout, Panel(preview), 1);
        var actions = new Grid { ColumnDefinitions = new("Auto,*,Auto,Auto"), ColumnSpacing = 6 };
        Add(actions, reset, 0); Add(actions, cancel, 0, 2); Add(actions, apply, 0, 3);
        Add(layout, actions, 2);
        window.Content = layout;
        Load(CurrentFilter());
        if (await window.ShowDialog<bool>(this)) ApplyFilterSet(Read());
    }

    private sealed class FilterGroupCard : Border
    {
        private readonly TextBox name;
        private readonly ComboBox match;
        private readonly Grid options = new() { ColumnDefinitions = new("*,Auto,Auto,Auto"), ColumnSpacing = 6, IsVisible = false };
        private readonly Button showOptions;
        private readonly List<Func<JournalCondition>> conditions = [];
        internal Button Remove { get; } = IconButton("Clear", "Удалить группу", () => { });
        internal Button Up { get; } = IconButton("ArrowUp", "Переместить группу выше", () => { });
        internal FilterGroup Read() => new(name.Text?.Trim() ?? "", match.SelectedIndex == 0, conditions.Select(f => f()).ToArray());
        internal void SetGroupPosition(int index, int count)
        {
            name.Watermark = $"Группа {index + 1}";
            Up.IsEnabled = index > 0;
            if (count > 1 || conditions.Count > 1 || !string.IsNullOrEmpty(name.Text)) ShowOptions();
        }
        private void ShowOptions() { options.IsVisible = true; showOptions.IsVisible = false; }

        internal FilterGroupCard(FilterGroup group, Action changed)
        {
            name = Input(group.Name, "Название группы");
            match = Choices(["Все условия (И)", "Любое условие (ИЛИ)"], group.RequireAll ? "Все условия (И)" : "Любое условие (ИЛИ)", "Как объединять условия");
            showOptions = Button("Параметры группы", ShowOptions);
            Add(options, name, 0); Add(options, match, 0, 1); Add(options, Up, 0, 2); Add(options, Remove, 0, 3);
            name.TextChanged += (_, _) => changed();
            match.SelectionChanged += (_, _) => changed();
            var rows = new StackPanel { Spacing = 4 };
            const string widths = "30,1.05*,1.05*,1.65*,0.95*,28";
            var labels = new Grid { ColumnDefinitions = new(widths), ColumnSpacing = 5 };
            string[] headings = ["Вкл.", "Поле", "Сравнение", "Значение", "Метка"];
            for (int i = 0; i < headings.Length; i++) Add(labels, Note(headings[i]), 0, i);
            void AddCondition(JournalCondition c, bool focus = false)
            {
                var enabled = new CheckBox { IsChecked = c.Enabled };
                AutomationProperties.SetName(enabled, "Учитывать условие");
                var field = Choices(FilterFields, c.Field, "Поле");
                var op = Choices(FilterOperators, c.Operator, "Сравнение");
                field.HorizontalAlignment = op.HorizontalAlignment = HorizontalAlignment.Stretch;
                var value = Input(c.Value, "Значение условия");
                void Hint() => value.Watermark = field.SelectedItem switch
                {
                    "URL" or "Путь" => "Например, /orders", "Хост" => "Например, api.test",
                    "Статус" => "Например, 404", "Метод" => "Например, POST", _ => "Введите значение"
                };
                Hint();
                var label = Input(c.Name, "Метка условия в журнале");
                label.Watermark = "Необязательно";
                ToolTip.SetTip(label, "Краткое название условия для панели журнала.");
                ToolTip.SetTip(enabled, "Учитывать это условие при фильтрации.");
                var row = new Grid { ColumnDefinitions = new(widths), ColumnSpacing = 5 };
                JournalCondition ReadRow() => new(label.Text ?? "", (string)field.SelectedItem!, (string)op.SelectedItem!, value.Text ?? "", enabled.IsChecked == true);
                var remove = IconButton("Close", "Удалить условие", () => { conditions.Remove(ReadRow); rows.Children.Remove(row); changed(); });
                Control[] editors = [enabled, field, op, value, label, remove];
                for (int i = 0; i < editors.Length; i++) Add(row, editors[i], 0, i);
                rows.Children.Add(row);
                conditions.Add(ReadRow);
                enabled.IsCheckedChanged += (_, _) => changed();
                value.TextChanged += (_, _) => changed();
                label.TextChanged += (_, _) => changed();
                field.SelectionChanged += (_, _) => { Hint(); changed(); };
                op.SelectionChanged += (_, _) => changed();
                if (focus)
                {
                    if (conditions.Count > 1) ShowOptions();
                    value.Focus();
                    changed();
                }
            }
            foreach (var c in group.Conditions) AddCondition(c);
            Child = Panel(new StackPanel { Spacing = 7, Children =
            {
                options, labels, rows, Row(Button("Добавить условие", () => AddCondition(BlankCondition(), true)), showOptions)
            }});
        }
    }

    private Expander FilterPresets(Window window, Func<JournalFilterSet> read, Action<JournalFilterSet> load,
        out Action clearSelection, out Action refreshDraft)
    {
        var sets = new Dictionary<string, JournalFilterSet>(journalConfig.FilterSets, StringComparer.OrdinalIgnoreCase);
        var names = new ComboBox { PlaceholderText = "Выберите набор", HorizontalAlignment = HorizontalAlignment.Stretch };
        clearSelection = () => names.SelectedItem = null;
        AutomationProperties.SetName(names, "Загрузить сохранённый набор");
        var note = Note("Выбор набора заполняет форму. Для изменения журнала нажмите «Применить к журналу».");
        var expander = new Expander { HorizontalAlignment = HorizontalAlignment.Stretch };
        var update = Button("Обновить набор", null);
        bool refreshing = false;
        string? savedDraft = null;
        void RefreshDraft() => update.IsEnabled = names.SelectedItem is string && savedDraft != JsonSerializer.Serialize(read());
        refreshDraft = RefreshDraft;
        void Refresh(string? selected)
        {
            refreshing = true;
            names.ItemsSource = sets.Keys.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray();
            names.SelectedItem = selected;
            names.IsVisible = sets.Count > 0;
            refreshing = false;
            expander.Header = $"Сохранённые наборы ({sets.Count})";
        }
        void Save(string? selected, string message)
        {
            journalConfig = journalConfig with { FilterSets = new(sets, StringComparer.OrdinalIgnoreCase) };
            SaveJournalConfiguration();
            Refresh(selected);
            RefreshDraft();
            note.Text = message;
        }
        async Task NameSet(bool rename)
        {
            string? old = names.SelectedItem as string;
            if (rename && old == null) return;
            var input = Input(rename ? old! : "", "Название набора");
            input.Watermark = "Например, ошибки API";
            var error = Note();
            var form = new StackPanel { Spacing = 6, Children = { Field("Название набора", input), error } };
            bool Valid()
            {
                string key = input.Text?.Trim() ?? "";
                if (key.Length > 0 && (!sets.ContainsKey(key) || rename && sets.Comparer.Equals(key, old))) return true;
                Message(error, key.Length == 0 ? "Введите название." : "Набор с таким названием уже есть.", "Error");
                return false;
            }
            if (!await Dialog(rename ? "Переименовать набор" : "Сохранить новый набор", form, "Сохранить", window, Valid,
                draft: () => input.Text?.Trim() ?? "")) return;
            string name = input.Text!.Trim();
            var value = rename ? sets[old!] : read();
            if (rename) sets.Remove(old!);
            sets[name] = value;
            if (!rename) savedDraft = JsonSerializer.Serialize(value);
            Save(name, $"Набор «{name}» сохранён.");
        }
        var create = new Button { Content = "Сохранить как новый набор…", Classes = { "tool" } };
        create.Click += async (_, _) => await NameSet(false);
        update.Click += (_, _) =>
        {
            if (names.SelectedItem is not string key) return;
            var value = read();
            string draft = JsonSerializer.Serialize(value);
            if (draft == savedDraft) return;
            sets[key] = value;
            savedDraft = draft;
            Save(key, $"Условия набора «{key}» обновлены.");
        };
        var rename = new Button { Content = "Переименовать…", Classes = { "tool" } };
        rename.Click += async (_, _) => await NameSet(true);
        var remove = new Button { Content = "Удалить…", Classes = { "tool" } };
        remove.Click += async (_, _) =>
        {
            if (names.SelectedItem is not string key || !await Dialog("Удалить набор", Note($"Удалить сохранённый набор «{key}»?"), "Удалить", window)) return;
            sets.Remove(key);
            Save(null, $"Набор «{key}» удалён.");
        };
        var manage = Row(update, rename, remove);
        manage.IsVisible = false;
        names.SelectionChanged += (_, _) =>
        {
            manage.IsVisible = names.SelectedItem is string;
            if (!refreshing && names.SelectedItem is string key)
            {
                load(sets[key]);
                savedDraft = JsonSerializer.Serialize(read());
                note.Text = $"Условия из набора «{key}» загружены в форму.";
            }
            RefreshDraft();
        };
        Refresh(null);
        RefreshDraft();
        expander.Content = new StackPanel { Spacing = 6, Children = { names, manage, create, note } };
        return expander;
    }
}
