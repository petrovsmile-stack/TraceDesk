using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Text.Json.Serialization;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private static readonly string[] filterFields = ["URL", "Хост", "Путь", "Метод", "Статус", "Алиас", "Тело запроса", "Тело ответа", "Заголовки запроса", "Заголовки ответа", "Всё"];
    private static readonly string[] quickMethods = ["Все методы","GET","POST","PUT","PATCH","DELETE","HEAD","OPTIONS","CONNECT","WSS"];
    private sealed record JournalCondition(string Field, string Operator, string Value, bool Enabled, string Name="")
    {
        [JsonIgnore]
        public bool IsActive => Enabled && !string.IsNullOrWhiteSpace(Value);

        public bool Matches(Exchange e)
        {
            string Read(string field) => field switch
            {
                "Метод" => e.Request.Method, "Статус" => e.Response.Status.ToString(),
                "Хост" => e.Host, "Путь" => e.Path, "Алиас" => e.Alias,
                "Тело запроса" => e.Request.Text, "Тело ответа" => e.Response.Text,
                "Заголовки запроса" => HeaderText(e.Request), "Заголовки ответа" => HeaderText(e.Response),
                _ => e.Request.Url
            };
            bool exact = Operator is "равно" or "не равно";
            bool Test(string candidate) => exact
                ? candidate.Equals(Value,StringComparison.OrdinalIgnoreCase)
                : candidate.Contains(Value,StringComparison.OrdinalIgnoreCase);
            bool TestField(string field) => field == "URL" && !exact ? e.UrlContains(Value) : Test(Read(field));
            bool match = Field == "Всё"
                ? filterFields.Where(f => f != "Всё").Any(TestField) || Test(e.Comment) || Test(e.Note)
                : TestField(Field);
            return Operator is "не равно" or "не содержит" ? !match : match;
        }
    }
    private sealed record FilterGroup(string Name, bool RequireAll, JournalCondition[] Conditions)
    {
        public bool Matches(Exchange entry)
        {
            var active = Conditions.Where(c => c.IsActive);
            return RequireAll ? active.All(c => c.Matches(entry)) : !active.Any() || active.Any(c => c.Matches(entry));
        }
    }
    private FilterGroup[] filterGroups = [];
    private sealed record JournalFilterSet(string? Method, int Status, FilterGroup[] Groups, bool MethodPaused = false, bool StatusPaused = false)
    {
        public bool MatchesSettings(JournalFilterSet other) => Method == other.Method && Status == other.Status
            && MethodPaused == other.MethodPaused && StatusPaused == other.StatusPaused
            && Groups.Length == other.Groups.Length && Groups.Zip(other.Groups).All(pair =>
                pair.First.Name == pair.Second.Name && pair.First.RequireAll == pair.Second.RequireAll
                && pair.First.Conditions.SequenceEqual(pair.Second.Conditions));
    }
    private Dictionary<string, JournalFilterSet> filterSets = new(StringComparer.OrdinalIgnoreCase);
    private string? journalMethod;
    private int journalStatusClass;
    private bool methodPaused, statusPaused;
    private int JournalFilterCount => filterGroups.Sum(g => g.Conditions.Count(c => c.IsActive)) + (journalMethod is null || methodPaused ? 0 : 1) + (journalStatusClass == 0 || statusPaused ? 0 : 1);
    private bool MatchJournalFilters(Exchange entry) => (methodPaused || journalMethod is null || entry.Request.Method == journalMethod || journalMethod == "WSS" && entry.Socket != null)
        && (statusPaused || journalStatusClass == 0 || entry.StatusClass == journalStatusClass) && filterGroups.All(g => g.Matches(entry));
    private sealed record FilterTag(string Label, string Hint, bool Enabled, Action Toggle, Action Remove);
    private void UpdateJournalFilterButton()
    {
        JournalFiltersButton.Content = JournalFilterCount == 0 ? "Фильтры…" : $"Фильтры · {JournalFilterCount}";
        var tags = new List<FilterTag>();
        if (journalMethod is string method)
            tags.Add(new(method, "Метод · " + method, !methodPaused, () => methodPaused = !methodPaused, () => { journalMethod = null; methodPaused = false; }));
        if (journalStatusClass != 0)
            tags.Add(new($"{journalStatusClass}xx", $"Статус · {journalStatusClass}xx", !statusPaused, () => statusPaused = !statusPaused, () => { journalStatusClass = 0; statusPaused = false; }));
        foreach (var (group, gi) in filterGroups.Select((g, i) => (g, i)))
        foreach (var (condition, ci) in group.Conditions.Select((c, i) => (c, i)))
        {
            if (string.IsNullOrWhiteSpace(condition.Value)) continue;
            var description = $"{condition.Field} {condition.Operator} {condition.Value}";
            var label = string.IsNullOrWhiteSpace(condition.Name) ? description : condition.Name;
            tags.Add(new(label, $"{group.Name} · {description}", condition.Enabled,
                () => group.Conditions[ci] = condition with { Enabled = !condition.Enabled },
                () => filterGroups[gi] = group with { Conditions = group.Conditions.Where((_, i) => i != ci).ToArray() }));
        }
        FilterTags.ItemsSource = tags;
        FilterTagStrip.Visibility = tags.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
    private void ToggleFilterTag(object sender, RoutedEventArgs e) => ChangeFilterTag(((FilterTag)((Button)sender).DataContext).Toggle);
    private void DeleteFilterTag(object sender, RoutedEventArgs e) => ChangeFilterTag(((FilterTag)((Button)sender).DataContext).Remove);
    private void ChangeFilterTag(Action change)
    {
        change();
        RefreshJournalFilters();
    }
    private void RefreshJournalFilters()
    {
        UpdateJournalFilterButton();
        SavePreferences();
        view.Refresh();
        UpdateJournalView();
    }
    private void ClearJournalConditions()
    {
        filterGroups = []; journalMethod = null; journalStatusClass = 0;
        methodPaused = statusPaused = false;
        UpdateJournalFilterButton();
    }

    private static T FilterControl<T>(T control, string id) where T : FrameworkElement
    {
        AutomationProperties.SetAutomationId(control,"JournalFilter" + id);
        return control;
    }
    private JournalFilterSet CurrentFilterSet() => new(journalMethod, journalStatusClass, filterGroups, methodPaused, statusPaused);

    private void ApplyJournalFilterSet(JournalFilterSet set)
    {
        // Tags edit groups and their condition arrays in place. Keep the saved preset independent.
        var groups = set.Groups.Select(group => group with { Conditions = [.. group.Conditions] }).ToArray();
        (journalMethod, journalStatusClass, filterGroups, methodPaused, statusPaused) =
            (set.Method, set.Status, groups, set.MethodPaused, set.StatusPaused);
        RefreshJournalFilters();
    }

    private void OpenFilterSetsMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = FilterSetsButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var current = CurrentFilterSet();
        bool cleared = current.Method == null && current.Status == 0 &&
            !current.Groups.Any(g => g.Conditions.Any(c => !string.IsNullOrWhiteSpace(c.Value)));
        var clear = new MenuItem { Header = "Без набора", IsCheckable = true, IsChecked = cleared };
        clear.Click += (_, _) => ApplyJournalFilterSet(new(null, 0, []));
        menu.Items.Add(clear);
        if (filterSets.Count > 0) menu.Items.Add(new Separator());
        foreach (var (name, set) in filterSets.OrderBy(pair => pair.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            var item = new MenuItem { Header = name, IsChecked = !cleared && set.MatchesSettings(current), IsCheckable = true };
            item.Click += (_, _) => ApplyJournalFilterSet(set);
            menu.Items.Add(item);
        }
        FilterSetsButton.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void EditJournalFilters(object sender, RoutedEventArgs e) => ShowFilterEditor(this, CurrentFilterSet());

    private bool ShowFilterEditor(Window owner, JournalFilterSet initial, string? editingName = null)
    {
        var layout = Ui.Shell(owner, editingName == null ? "Фильтры журнала" : "Изменить набор", out var dialog, 875, 560);
        static TextBlock Caption(string label) => new() { Text = label, Foreground = Ui.Muted,
            Margin = new Thickness(4, 3, 4, 2), VerticalAlignment = VerticalAlignment.Center };
        static Grid ConditionGrid()
        {
            var grid = new Grid();
            foreach (var width in new[] { new GridLength(34), new GridLength(1,GridUnitType.Star),
                new GridLength(138), new GridLength(116), new GridLength(1.6,GridUnitType.Star), new GridLength(38) })
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            return grid;
        }
        static void Cell(Grid grid, int column, UIElement child) { Grid.SetColumn(child, column); grid.Children.Add(child); }
        static Button CompactButton(Button button, string hint)
        {
            IconGlyph.SetIconOnly(button, true);
            button.Padding = new Thickness(4); button.ToolTip = hint;
            AutomationProperties.SetName(button, hint);
            return button;
        }
        var setsBar = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        Ui.Dock(layout, setsBar, Dock.Top);
        var quick = new WrapPanel();
        Ui.Dock(layout, quick, Dock.Top);
        var method = FilterControl(Ui.Choices(quickMethods, journalMethod ?? quickMethods[0]), "QuickMethod");
        var status = FilterControl(Ui.Choices(["Все статусы","1xx","2xx","3xx","4xx","5xx"], journalStatusClass == 0 ? "Все статусы" : $"{journalStatusClass}xx"), "QuickStatus");
        CheckBox QuickChoice(string title, ComboBox choice)
        {
            var enabled = new CheckBox { Content = title, Margin = new Thickness(4), VerticalAlignment = VerticalAlignment.Center };
            void Sync() { enabled.IsEnabled = choice.SelectedIndex > 0; enabled.IsChecked = enabled.IsEnabled; }
            choice.SelectionChanged += (_, _) => Sync();
            Sync();
            quick.Children.Add(enabled); quick.Children.Add(choice);
            return enabled;
        }
        var methodEnabled = QuickChoice("Метод", method);
        var statusEnabled = QuickChoice("Статус", status);
        var groupsPanel = new StackPanel();
        var drafts = new List<Func<FilterGroup>>();
        void AddGroup(FilterGroup group)
        {
            var panel = new StackPanel();
            var card = new Border { Child=panel, CornerRadius=new CornerRadius(8), BorderThickness=new Thickness(1),
                Padding=new Thickness(10), Margin=new Thickness(1, 4, 4, 7), MinWidth=610 };
            card.SetResourceReference(Border.BackgroundProperty,"Surface");
            card.SetResourceReference(Border.BorderBrushProperty,"Line");
            groupsPanel.Children.Add(card);
            var head = new DockPanel();
            panel.Children.Add(head);
            var name = Ui.Text(group.Name);
            AutomationProperties.SetName(name,"Название группы");
            var mode = FilterControl(Ui.Choices(["Все условия","Любое условие"],group.RequireAll ? "Все условия" : "Любое условие"), "Mode");
            var lines = new List<Func<JournalCondition>>();
            Func<FilterGroup> read = () => new(name.Text.Trim(), mode.SelectedIndex == 0, lines.Select(f=>f()).Where(c=>c.Value.Length>0).ToArray());
            drafts.Add(read);
            Ui.Dock(head, CompactButton(Ui.Button(IconKind.Clear,"Убрать группу", () => {drafts.Remove(read); groupsPanel.Children.Remove(card);}),"Убрать группу"), Dock.Right);
            Ui.Dock(head,mode,Dock.Right);
            Ui.Dock(head, Caption("Совпадение"),Dock.Right);
            Ui.Dock(head, Caption("Группа"),Dock.Left);
            head.Children.Add(name);
            var labels = ConditionGrid();
            labels.Margin = new Thickness(0, 8, 0, 0);
            foreach (var (label, index) in new[] {"Вкл.", "Название", "Поле", "Сравнение", "Значение"}.Select((label,index)=>(label,index)))
                Cell(labels, index, Caption(label));
            panel.Children.Add(labels);
            var rows = new StackPanel(); panel.Children.Add(rows);
            void AddRow(JournalCondition condition, bool focus = false)
            {
                var row = ConditionGrid();
                var title = FilterControl(Ui.Text(condition.Name),"Name"); title.ToolTip="Название фильтра (необязательно)";AutomationProperties.SetName(title,"Название фильтра");
                var enabled = FilterControl(new CheckBox { IsChecked=condition.Enabled, VerticalAlignment=VerticalAlignment.Center, ToolTip="Включить условие", Margin=new Thickness(4) }, "Enabled");
                var field = FilterControl(Ui.Choices(filterFields,condition.Field),"Field");
                var op = FilterControl(Ui.Choices(["равно","содержит","не равно","не содержит"],condition.Operator),"Operator");
                var value = FilterControl(Ui.Text(condition.Value),"Value");
                AutomationProperties.SetName(value,"Значение условия");
                bool enableWhenFilled = condition.Enabled;
                void UpdateEnabledState()
                {
                    bool filled = !string.IsNullOrWhiteSpace(value.Text);
                    if (enabled.IsEnabled == filled) return;
                    if (!filled) enableWhenFilled = enabled.IsChecked == true;
                    enabled.IsEnabled = filled;
                    enabled.IsChecked = filled && enableWhenFilled;
                }
                value.TextChanged += (_, _) => UpdateEnabledState();
                UpdateEnabledState();
                Func<JournalCondition> get = () => new((string)field.SelectedItem,(string)op.SelectedItem,value.Text.Trim(),enabled.IsChecked == true,title.Text.Trim());
                lines.Add(get);
                Cell(row,0,enabled); Cell(row,1,title); Cell(row,2,field); Cell(row,3,op); Cell(row,4,value);
                Cell(row,5,CompactButton(Ui.Button(IconKind.Clear,"Удалить",()=>{lines.Remove(get); rows.Children.Remove(row);}),"Удалить условие"));
                rows.Children.Add(row);
                if (focus) value.Focus();
            }
            var blank = new JournalCondition("URL","содержит","",true);
            if(group.Conditions.Length == 0) AddRow(blank);
            else foreach(var c in group.Conditions) AddRow(c);
            var add = Ui.Button(IconKind.Add,"Добавить условие",()=>AddRow(blank,true));
            add.HorizontalAlignment=HorizontalAlignment.Left; panel.Children.Add(add);
            var fold = new Button { Padding=new Thickness(3), Margin=new Thickness(2) };
            IconGlyph.SetIconOnly(fold,true);
            void Expand(bool expanded)
            {
                labels.Visibility = rows.Visibility = add.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
                fold.Content = fold.ToolTip = expanded ? "Свернуть условия" : $"Развернуть условия ({lines.Count})";
                AutomationProperties.SetName(fold, (string)fold.Content);
                IconGlyph.SetKind(fold, expanded ? IconKind.ArrowUp : IconKind.ArrowDown);
            }
            fold.Click += (_,_) => Expand(rows.Visibility != Visibility.Visible);
            DockPanel.SetDock(fold, Dock.Left); head.Children.Insert(0, fold);
            Expand(true);
        }
        void NewGroup() => AddGroup(new($"Группа {drafts.Count+1}",true,[]));
        JournalFilterSet ReadDraft() => new(method.SelectedIndex > 0 ? (string)method.SelectedItem : null,
            Math.Max(0, status.SelectedIndex), drafts.Select(get => get()).ToArray(),
            method.SelectedIndex > 0 && methodEnabled.IsChecked != true, status.SelectedIndex > 0 && statusEnabled.IsChecked != true);
        void LoadDraft(JournalFilterSet set)
        {
            method.SelectedItem = set.Method ?? quickMethods[0];
            status.SelectedIndex = set.Status;
            methodEnabled.IsChecked = method.SelectedIndex > 0 && !set.MethodPaused;
            statusEnabled.IsChecked = status.SelectedIndex > 0 && !set.StatusPaused;
            drafts.Clear();
            groupsPanel.Children.Clear();
            foreach (var group in set.Groups) AddGroup(group);
            if (drafts.Count == 0) NewGroup();
        }
        LoadDraft(initial);
        var nameBox = Ui.Text(editingName ?? "");
        if (editingName == null) SetupFilterSets(setsBar, dialog, ReadDraft, LoadDraft);
        else
        {
            Ui.Dock(setsBar, new Label { Content = "Название набора", Target = nameBox }, Dock.Left);
            setsBar.Children.Add(nameBox);
        }
        var footer = new DockPanel {LastChildFill=false};
        var apply = Ui.Primary(Ui.Button(IconKind.Check, editingName == null ? "Применить" : "Сохранить",() => {
            var draft = ReadDraft();
            if (editingName != null)
            {
                string name = nameBox.Text.Trim();
                if (name.Length == 0) { Ui.Error(dialog, "Введите название набора."); return; }
                if (!filterSets.Comparer.Equals(name, editingName) && filterSets.ContainsKey(name))
                { Ui.Error(dialog, "Набор с таким названием уже существует."); return; }
                var updated = new Dictionary<string, JournalFilterSet>(filterSets, filterSets.Comparer);
                updated.Remove(editingName);
                updated[name] = draft;
                if (SavePreferences(updated)) dialog.DialogResult = true;
                else Ui.Error(dialog, Feedback.Text);
                return;
            }
            ApplyJournalFilterSet(draft);
            dialog.DialogResult = true;
        }));
        apply.IsDefault=true;
        apply.ToolTip=editingName == null ? "Применить и сохранить фильтры между сеансами" : "Сохранить название и условия набора";
        Ui.Dock(footer,apply,Dock.Right);
        var cancel = Ui.Button("Отмена",()=>dialog.DialogResult=false); cancel.IsCancel=true;
        Ui.Dock(footer,cancel,Dock.Right);
        Ui.Dock(footer,Ui.Button("Сбросить",()=>{
            if (editingName != null) LoadDraft(new(null, 0, []));
            else { ApplyJournalFilterSet(new(null, 0, [])); dialog.DialogResult = true; }
        }),Dock.Right);
        Ui.Dock(layout,footer,Dock.Bottom);
        var groupBar = new DockPanel { Margin = new Thickness(2, 11, 2, 2) };
        Ui.Dock(groupBar, Ui.Button(IconKind.Add,"Добавить группу",NewGroup), Dock.Right);
        groupBar.Children.Add(new TextBlock { Text="Группы условий", FontWeight=FontWeights.SemiBold, FontSize=16,
            VerticalAlignment=VerticalAlignment.Center, ToolTip="Запись должна соответствовать каждой группе." });
        Ui.Dock(layout,groupBar,Dock.Top);
        layout.Children.Add(new ScrollViewer {Content=groupsPanel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Auto});
        return dialog.ShowDialog() == true;
    }

    private void SetupFilterSets(DockPanel bar, Window dialog, Func<JournalFilterSet> read, Action<JournalFilterSet> load)
    {
        var picker = FilterControl(new ComboBox { Margin = new Thickness(2), MinWidth = 90 }, "Preset");
        var label = new Label { Content = "Сохранённый набор", Target = picker, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetLabeledBy(picker, label);
        Ui.Dock(bar, label, Dock.Left);

        void OpenList()
        {
            var root = Ui.Shell(dialog, "Список наборов", out var manager, 540, 380);
            var list = new ListBox { Margin = new Thickness(2) };
            var empty = Ui.HelpText("Сохранённых наборов пока нет. Создайте первый в окне фильтров кнопкой «Сохранить как…».");
            var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            void Choose()
            {
                if (list.SelectedItem is not string name) return;
                RefreshNames(name);
                manager.DialogResult = true;
            }
            void Reload(string? selected)
            {
                var names = filterSets.Keys.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
                list.ItemsSource = names;
                list.SelectedItem = names.FirstOrDefault(n => filterSets.Comparer.Equals(n, selected)) ?? names.FirstOrDefault();
                empty.Visibility = names.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            var choose = Ui.Primary(Ui.Button(IconKind.Check, "Выбрать", Choose));
            var edit = Ui.Button(IconKind.Edit, "Изменить", () =>
            {
                if (list.SelectedItem is not string name) return;
                var previousNames = filterSets.Keys.ToHashSet(filterSets.Comparer);
                if (!ShowFilterEditor(manager, filterSets[name], name)) return;
                string? renamed = filterSets.Keys.FirstOrDefault(n => !previousNames.Contains(n));
                RefreshNames(picker.SelectedItem as string, false);
                Reload(renamed ?? name);
            });
            var delete = Ui.Button(IconKind.Clear, "Удалить", () =>
            {
                if (list.SelectedItem is not string name) return;
                if (MessageBox.Show(manager, $"Удалить набор «{name}»?", "Удалить набор",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                var updated = new Dictionary<string, JournalFilterSet>(filterSets, filterSets.Comparer);
                updated.Remove(name);
                if (!SavePreferences(updated)) { Ui.Error(manager, Feedback.Text); return; }
                RefreshNames(picker.SelectedItem as string, false);
                Reload(null);
            });
            foreach (var button in new[] { choose, edit, delete })
            {
                button.IsEnabled = false;
                list.SelectionChanged += (_, _) => button.IsEnabled = list.SelectedItem is string;
                actions.Children.Add(button);
            }
            list.MouseDoubleClick += (_, _) => Choose();
            choose.IsDefault = true;
            Ui.Dock(root, actions, Dock.Bottom);
            Ui.Dock(root, empty, Dock.Top);
            root.Children.Add(list);
            Reload(picker.SelectedItem as string);
            manager.ShowDialog();
        }
        var save = Ui.Button(IconKind.Save, "Сохранить как…", () =>
        {
            var name = Ui.Ask(dialog, "Название набора фильтров", picker.SelectedItem as string ?? "")?.Trim();
            if (name == null) return;
            if (name.Length == 0) { Ui.Error(dialog, "Введите название набора."); return; }
            if (filterSets.ContainsKey(name) && MessageBox.Show(dialog, $"Заменить сохранённый набор «{name}»?",
                "Фильтры журнала", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            var updated = new Dictionary<string, JournalFilterSet>(filterSets, filterSets.Comparer) { [name] = read() };
            Save(updated, name);
        });
        void Save(Dictionary<string, JournalFilterSet> updated, string? selection)
        {
            if (!SavePreferences(updated)) { Ui.Error(dialog, Feedback.Text); return; }
            RefreshNames(selection);
        }
        bool refreshing = false;
        void RefreshNames(string? selection, bool loadSelected = true)
        {
            refreshing = true;
            var names = filterSets.Keys.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
            picker.ItemsSource = names;
            picker.SelectedItem = names.FirstOrDefault(n => filterSets.Comparer.Equals(n, selection));
            picker.IsEnabled = names.Length > 0;
            refreshing = false;
            if (loadSelected && picker.SelectedItem is string selected) load(filterSets[selected]);
        }
        picker.SelectionChanged += (_, _) =>
        {
            if (!refreshing && picker.SelectedItem is string name) load(filterSets[name]);
        };
        Ui.Dock(bar, Ui.Button(IconKind.Folder, "Список наборов", OpenList), Dock.Right);
        Ui.Dock(bar, save, Dock.Right);
        bar.Children.Add(picker);
        var current = read();
        RefreshNames(filterSets.FirstOrDefault(pair => pair.Value.MatchesSettings(current)).Key);
    }
}
