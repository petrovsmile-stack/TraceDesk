using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private static JournalCondition BlankCondition() => new("", "URL", "содержит", "", true);

    private static TextBlock FilterHeading(string text) => new()
    {
        Text = text, Classes = { "filterHeading" }, VerticalAlignment = VerticalAlignment.Center
    };

    private static Grid FilterSectionHeader(string title, string icon, Control? action = null)
    {
        var glyph = new IconGlyph { Kind = icon };
        glyph.Bind(IconGlyph.ForegroundProperty, new DynamicResourceExtension("Accent"));
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        Add(grid, Row(glyph, FilterHeading(title)), 0);
        if (action != null) Add(grid, action, 0, 1);
        return grid;
    }

    private static Border FilterSection(string title, string icon, Control content, Control? action = null)
    {
        var panel = Panel(new StackPanel { Spacing = 10, Children = { FilterSectionHeader(title, icon, action), content } });
        panel.Classes.Add("filterSection");
        return panel;
    }

    private sealed class QuickFilterChip : ToggleButton
    {
        protected override Type StyleKeyOverride => typeof(ToggleButton);
        protected override void Toggle() => SetCurrentValue(IsCheckedProperty, IsChecked != true);
    }

    private static ToggleButton FilterChip(string label, string ink, string hint)
    {
        var text = Label(label);
        var chip = new QuickFilterChip { Content = text, Classes = { "quickFilter" } };
        IDisposable? foreground = null;
        void UpdateState()
        {
            bool paused = chip.IsChecked == null;
            text.Text = paused ? $"{label} · пауза" : label;
            text.TextDecorations = paused ? TextDecorations.Strikethrough : null;
            AutomationProperties.SetName(chip, paused ? $"{label} · на паузе" : label);
            ToolTip.SetTip(chip, paused ? $"{hint} · на паузе. Нажмите, чтобы возобновить." : hint);
            foreground?.Dispose();
            foreground = ChangeChipInk();
        }
        IDisposable ChangeChipInk() => chip.Bind(TemplatedControl.ForegroundProperty,
            new DynamicResourceExtension(chip.IsChecked == true ? ink : "Muted"));
        chip.IsCheckedChanged += (_, _) => UpdateState();
        UpdateState();
        return chip;
    }

    private static ToggleButton JoinOption(string text, string hint, string? name = null)
    {
        var button = new ToggleButton { Content = text, Classes = { "filterJoinOption" } };
        AutomationProperties.SetName(button, name ?? text);
        ToolTip.SetTip(button, hint);
        return button;
    }

    private static Border JoinSegment(ToggleButton all, ToggleButton any) => new()
    {
        Classes = { "filterJoin" },
        Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { all, any } }
    };

    private async void EditAdvancedFilters(object? sender, RoutedEventArgs e)
    {
        if (viewedReproductionStep != null || FilterScrim.IsVisible) return;
        var window = new Window
        {
            Title = "Фильтры журнала", Width = Math.Clamp(ClientSize.Width - 36, 640, 920),
            Height = Math.Clamp(ClientSize.Height - 55, 390, 840), MinWidth = 640, MinHeight = 390,
            Classes = { "journalFilterEditor" },
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var method = Choices(FilterMethods, FilterMethods[selectedMethod], "Метод запроса");
        method.MinWidth = 160;
        method.HorizontalAlignment = HorizontalAlignment.Stretch;
        method.Classes.Add("filterField");
        string[] protocolInks = ["JsonNumber", "Accent", "JsonNull"];
        var protocols = FilterProtocols.Select((p, index) => (p, Chip: FilterChip(p, protocolInks[index],
            p == "WS" ? "WebSocket: ws:// и wss://" : p))).ToDictionary(item => item.p, item => item.Chip);
        string[] inks = ["FilterStatus1", "Live", "FilterStatus3", "JsonNumber", "Error"];
        string[] meanings = ["Информационные", "Успешные", "Перенаправления", "Ошибки клиента", "Ошибки сервера"];
        var statuses = Enumerable.Range(1, 5).ToDictionary(s => s, s => FilterChip(FilterStatuses[s], inks[s - 1],
            $"{meanings[s - 1]} · {s}00–{s}99"));
        var resources = FilterResourceTypes.ToDictionary(pair => pair.Key,
            pair => FilterChip(pair.Value.Caption, "Accent", pair.Value.Hint));
        var quickChips = protocols.Values.Concat(statuses.Values).Concat(resources.Values).ToArray();
        var groups = new StackPanel { Spacing = 8 };
        var groupAll = JoinOption("Все (И)", "Должны выполняться все группы", "Группы: все (И)");
        var groupAny = JoinOption("Любая (ИЛИ)", "Достаточно любой группы", "Группы: любая (ИЛИ)");
        var globalJoin = JoinSegment(groupAll, groupAny);
        globalJoin.Classes.Add("groupConnector");
        var groupSwitch = Row(FilterHeading("Группы:"), globalJoin);
        var pausedActions = new WrapPanel { ItemSpacing = 6, LineSpacing = 4 };
        var cards = new List<FilterGroupCard>();
        var labelsIcon = new IconGlyph { Kind = "EyeOff", Width = 14, Height = 14 };
        var labelsText = Label("Метки выкл");
        var labels = new ToggleButton { Content = Row(labelsIcon, labelsText), Classes = { "filterLabels" } };
        AutomationProperties.SetName(labels, "Метки условий");
        ToolTip.SetTip(labels, "Показывать поля для меток условий в журнале");
        var expression = Note();
        expression.Classes.Add("filterExpression");
        expression.MaxLines = 3;
        expression.TextTrimming = TextTrimming.CharacterEllipsis;
        var result = Note();
        result.Classes.Add("filterResult");
        result.MaxWidth = 205;
        result.VerticalAlignment = VerticalAlignment.Center;
        result.TextWrapping = TextWrapping.Wrap;
        var resultHint = Note();
        var meter = new ProgressBar { Height = 5, Minimum = 0, Maximum = 1 };
        var check = new Button { Content = "Пересчитать", Classes = { "tool" } };
        ToolTip.SetTip(check, "Посчитать совпадения с учётом поиска по URL и выбора хостов и приложений.");
        CancellationTokenSource? counting = null;
        bool loading = false;
        bool closed = false;
        bool matchAny = false;
        int pausedMethod = 0;
        string? draftPreset = journalConfig.AppliedFilterSetName;
        Action? refreshPreset = null;
        JournalFilterSet Read() => new JournalFilterSet(pausedMethod != 0 ? pausedMethod : method.SelectedIndex, 0, cards.Select(card => card.Read())
            .Select(g => g with { Conditions = g.Conditions.Where(c => !string.IsNullOrWhiteSpace(c.Value) || c.Name.Length > 0).ToArray() })
            .Where(g => g.Conditions.Length > 0 || g.Name.Length > 0).ToArray(),
            protocols.Where(p => p.Value.IsChecked != false).Select(p => p.Key).ToArray(),
            statuses.Where(s => s.Value.IsChecked != false).Select(s => s.Key).ToArray(), matchAny,
            ResourceTypes: resources.Where(r => r.Value.IsChecked != false).Select(r => r.Key).ToArray())
            .WithDisabledQuickFilters([
                .. (pausedMethod != 0 ? new[] { FilterMethods[pausedMethod] } : []),
                .. protocols.Where(p => p.Value.IsChecked == null).Select(p => p.Key),
                .. statuses.Where(s => s.Value.IsChecked == null).Select(s => FilterStatuses[s.Key]),
                .. resources.Where(r => r.Value.IsChecked == null).Select(r => FilterResourceTypes[r.Key].Caption)]);

        void SetMethod(int index, bool paused = false)
        {
            var wasLoading = loading;
            loading = true;
            pausedMethod = paused ? index : 0;
            string[] choices = paused ? [.. FilterMethods, $"{FilterMethods[index]} · на паузе"] : FilterMethods;
            method.ItemsSource = choices;
            method.SelectedIndex = paused ? FilterMethods.Length : index;
            AutomationProperties.SetName(method, paused ? $"Метод запроса · {FilterMethods[index]} на паузе" : "Метод запроса");
            ToolTip.SetTip(method, paused ? "Выберите метод ещё раз, чтобы возобновить условие." : null);
            loading = wasLoading;
        }

        void RefreshPausedActions()
        {
            pausedActions.Children.Clear();
            if (pausedMethod != 0)
            {
                int index = pausedMethod;
                Add($"Метод {FilterMethods[index]}", method, () => { SetMethod(index); Changed(); },
                    () => { SetMethod(0); Changed(); });
            }
            foreach (var (protocol, chip) in protocols.Where(pair => pair.Value.IsChecked == null))
                Add($"Протокол {protocol}", chip, () => chip.IsChecked = true, () => chip.IsChecked = false);
            foreach (var (status, chip) in statuses.Where(pair => pair.Value.IsChecked == null))
                Add($"Статус {FilterStatuses[status]}", chip, () => chip.IsChecked = true, () => chip.IsChecked = false);
            foreach (var (type, chip) in resources.Where(pair => pair.Value.IsChecked == null))
                Add($"Тип ресурса {FilterResourceTypes[type].Caption}", chip, () => chip.IsChecked = true, () => chip.IsChecked = false);
            pausedActions.IsVisible = pausedActions.Children.Count > 0;

            void Add(string caption, Control target, Action resume, Action remove)
            {
                var button = Button($"{caption} · на паузе…", null);
                button.Classes.Add("filterLink");
                AutomationProperties.SetName(button, $"Действия: {caption} на паузе");
                button.Flyout = new MenuFlyout { Items =
                {
                    Command("Возобновить", () => Act(resume), "Eye"),
                    Command("Убрать условие", () => Act(remove), "Close")
                }};
                pausedActions.Children.Add(button);

                void Act(Action update)
                {
                    update();
                    target.Focus(NavigationMethod.Tab);
                }
            }
        }
        void Changed()
        {
            if (loading || closed) return;
            string description = DescribeFilter(Read());
            expression.Text = description.Length == 0 ? "Любой метод, протокол, статус и тип ресурса." : description;
            ToolTip.SetTip(expression, expression.Text);
            RefreshPausedActions();
            refreshPreset?.Invoke();
            _ = Preview(deferred: true);
        }
        async Task Preview(bool deferred = false)
        {
            if (closed) return;
            counting?.Cancel();
            using var work = new CancellationTokenSource();
            counting = work;
            result.Classes.Remove("noMatches");
            result.Classes.Remove("error");
            result.Text = "Подсчёт…";
            meter.IsIndeterminate = true;
            resultHint.IsVisible = false;
            try
            {
                if (deferred) await Task.Delay(180, work.Token);
                var matches = CreateFilter(Read());
                var snapshot = entries.Values.ToArray();
                int count = await Task.Run(() => snapshot.Count(row =>
                {
                    work.Token.ThrowIfCancellationRequested();
                    return matches(row);
                }), work.Token);
                if (work.IsCancellationRequested) return;
                result.Text = $"Будет показано {count:N0} из {snapshot.Length:N0}";
                result.Classes.Set("noMatches", count == 0 && snapshot.Length != 0);
                meter.IsIndeterminate = false;
                meter.Maximum = Math.Max(1, snapshot.Length);
                meter.Value = count;
                resultHint.IsVisible = count == 0;
                resultHint.Text = snapshot.Length == 0 ? "В журнале пока нет записей." : "Нет совпадений. Ослабьте условия или проверьте значения.";
            }
            catch (OperationCanceledException) when (work.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (work.IsCancellationRequested) return;
                result.Classes.Add("error");
                result.Text = "Не удалось подсчитать";
                meter.IsIndeterminate = false;
                meter.Value = 0;
                resultHint.Text = ex.Message;
                resultHint.IsVisible = true;
            }
            finally { if (counting == work) counting = null; }
        }
        check.Click += async (_, _) => await Preview();
        window.Closed += (_, _) => { closed = true; counting?.Cancel(); };

        void SyncGroupJoin()
        {
            groupAll.IsChecked = !matchAny;
            groupAny.IsChecked = matchAny;
            groupSwitch.IsVisible = cards.Count > 1;
        }
        void SetGroupJoin(bool useAny)
        {
            matchAny = useAny;
            SyncGroupJoin();
            Changed();
        }
        void RebuildGroups()
        {
            groups.Children.Clear();
            for (int i = 0; i < cards.Count; i++)
            {
                var card = cards[i];
                card.SetGroupPosition(i, cards.Count);
                groups.Children.Add(card);
            }
            SyncGroupJoin();
        }
        void AddGroup(FilterGroup group)
        {
            var card = new FilterGroupCard(group, Changed);
            card.ShowLabels(labels.IsChecked == true);
            card.Remove.Click += (_, _) =>
            {
                cards.Remove(card);
                if (cards.Count == 1) matchAny = false;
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
            set = NormalizeFilterSet(set);
            loading = true;
            matchAny = set.MatchAnyGroup;
            bool Paused(string option) => set.DisabledQuickFilters?.Contains(option, StringComparer.Ordinal) == true;
            SetMethod(set.Method, set.Method != 0 && Paused(FilterMethods[set.Method]));
            foreach (var (protocol, chip) in protocols)
                chip.IsChecked = Paused(protocol) ? null : set.Protocols!.Contains(protocol);
            foreach (var (code, chip) in statuses)
                chip.IsChecked = Paused(FilterStatuses[code]) ? null : set.StatusClasses!.Contains(code);
            foreach (var (type, chip) in resources)
                chip.IsChecked = Paused(FilterResourceTypes[type].Caption) ? null : set.ResourceTypes!.Contains(type);
            cards.Clear();
            groups.Children.Clear();
            foreach (var group in set.Groups) AddGroup(group);
            if (cards.Count == 0) AddGroup(new("", false, [BlankCondition()]));
            if (set.Groups.Any(group => group.Conditions.Any(c => c.Name.Length != 0))) labels.IsChecked = true;
            loading = false;
            Changed();
        }
        groupAll.Click += (_, _) => SetGroupJoin(false);
        groupAny.Click += (_, _) => SetGroupJoin(true);
        method.SelectionChanged += (_, _) =>
        {
            if (!loading && pausedMethod != 0 && method.SelectedIndex is >= 0 && method.SelectedIndex < FilterMethods.Length)
                SetMethod(method.SelectedIndex);
            Changed();
        };
        foreach (var chip in quickChips)
        {
            chip.Bind(HeightProperty, new Binding("Bounds.Height") { Source = method, Mode = BindingMode.OneWay });
            chip.IsCheckedChanged += (_, _) => Changed();
        }
        labels.IsCheckedChanged += (_, _) =>
        {
            bool visible = labels.IsChecked == true;
            labelsIcon.Kind = visible ? "Eye" : "EyeOff";
            labelsText.Text = visible ? "Метки вкл" : "Метки выкл";
            foreach (var card in cards) card.ShowLabels(visible);
        };
        var protocolChips = Row(protocols.Values.ToArray());
        var statusChips = Row(statuses.Values.ToArray());
        var resourceChips = Row(resources.Values.ToArray());
        AutomationProperties.SetName(protocolChips, "Протокол");
        AutomationProperties.SetName(statusChips, "Статус ответа");
        AutomationProperties.SetName(resourceChips, "Тип ресурса");
        var basic = new WrapPanel
        {
            ItemSpacing = 16, LineSpacing = 8, Children = { method, protocolChips, statusChips, resourceChips }
        };
        var resetQuick = Button("Сбросить быстрые", () =>
        {
            loading = true;
            SetMethod(0);
            foreach (var chip in quickChips) chip.IsChecked = false;
            loading = false;
            Changed();
        });
        resetQuick.Classes.Add("filterLink");
        var presets = FilterPresets(window, Read, () => draftPreset, (set, name) => { draftPreset = name; Load(set); },
            (old, name) => { if (StringComparer.OrdinalIgnoreCase.Equals(draftPreset, old)) draftPreset = name; },
            out var clearPreset, out var refreshSavedPreset);
        refreshPreset = refreshSavedPreset;
        var groupActions = Button("Добавить группу условий", () => AddGroup(new("", false, [BlankCondition()])), icon: "Add");
        groupActions.Classes.Add("filterAdd");
        groupActions.Classes.Add("filterAddGroup");
        var conditionsHeading = FilterSectionHeader("Условия фильтрации", "Filter", labels);
        conditionsHeading.Classes.Add("filterConditionsHeader");
        var conditions = new StackPanel { Spacing = 10, Children = { conditionsHeading, groupSwitch, groups, groupActions } };
        var preview = new StackPanel { Spacing = 7, Children = { Footer(expression, check), meter, resultHint } };
        var body = new StackPanel { Spacing = 12, Margin = new Thickness(18, 14), Children =
        {
            FilterSection("Быстрые фильтры", "Play", new StackPanel { Spacing = 5, Children = { basic, pausedActions } }, resetQuick),
            conditions,
            presets,
            FilterSection("Предпросмотр результата", "Eye", preview)
        }};
        var apply = new Button { Classes = { "tool", "primary" }, Content = "Применить к журналу", IsDefault = true };
        apply.Click += (_, _) => window.Close(true);
        var cancel = new Button { Classes = { "tool" }, Content = "Отмена", IsCancel = true };
        cancel.Click += (_, _) => window.Close(false);
        var reset = Button("Сбросить условия", () => { draftPreset = null; clearPreset(); Load(new(0, 0, [])); });
        reset.Classes.Add("filterDanger");
        var layout = new Grid { RowDefinitions = new("Auto,*,Auto") };
        var close = IconButton("Close", "Закрыть фильтры", () => window.Close(false));
        Add(layout, new Border
        {
            Classes = { "filterEditorHeader" },
            Child = FilterSectionHeader("Фильтры журнала", "Filter", close)
        }, 0);
        Add(layout, new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, 1);
        var actions = new Grid { ColumnDefinitions = new("Auto,*,Auto,Auto"), ColumnSpacing = 9 };
        Add(actions, reset, 0);
        cancel.HorizontalAlignment = HorizontalAlignment.Right;
        Add(actions, cancel, 0, 1);
        Add(actions, result, 0, 2);
        Add(actions, apply, 0, 3);
        Add(layout, new Border { Classes = { "filterEditorFooter" }, Child = actions }, 2);
        window.AddHandler(KeyDownEvent, (_, key) =>
        {
            if (key.Key != Key.Enter || key.KeyModifiers != KeyModifiers.Control) return;
            key.Handled = true;
            window.Close(true);
        }, RoutingStrategies.Tunnel);
        window.Content = layout;
        Load(CurrentFilter());
        FilterScrim.IsVisible = true;
        try
        {
            if (await window.ShowDialog<bool>(this))
            {
                ApplyFilterSet(Read(), draftPreset);
                Feedback.Text = "Фильтр применён";
            }
        }
        finally
        {
            FilterScrim.IsVisible = false;
            FilterButton.Focus(NavigationMethod.Tab);
        }
    }

    private sealed class FilterGroupCard : Border
    {
        private readonly TextBox name;
        private readonly ToggleButton all;
        private readonly ToggleButton any;
        private readonly TextBlock joinHint = Note();
        private readonly TextBlock nameHeading = FilterHeading("");
        private readonly StackPanel rows = new() { Spacing = 12 };
        private readonly List<(Grid View, TextBox Label, TextBox Value, Func<JournalCondition> Read)> conditions = [];
        private readonly Action changed;
        private string groupName;
        private string defaultName = "";
        private bool showLabels;
        internal Button Remove { get; } = IconButton("Clear", "Удалить группу", () => { });
        internal Button Up { get; } = IconButton("ArrowUp", "Переместить группу выше", () => { });
        internal FilterGroup Read() => new(name.IsVisible ? (name.Text ?? "").Trim() : groupName,
            all.IsChecked == true, conditions.Select(row => row.Read()).ToArray());
        internal void SetGroupPosition(int index, int count)
        {
            defaultName = index == 0 ? "Условия" : $"Группа {index + 1}";
            UpdateGroupName();
            Up.IsVisible = index > 0;
            Remove.IsVisible = count > 1;
        }

        private static Grid NewRow() => new() { ColumnDefinitions = new("25,1.05*,1.1*,2*,0,Auto"), ColumnSpacing = 8 };

        private void SizeLabelColumn(Grid row) =>
            row.ColumnDefinitions[4].Width = showLabels ? new GridLength(0.9, GridUnitType.Star) : new GridLength(0);

        internal void ShowLabels(bool visible)
        {
            showLabels = visible;
            foreach (var row in conditions)
            {
                row.Label.IsVisible = visible;
                SizeLabelColumn(row.View);
            }
        }

        internal FilterGroupCard(FilterGroup group, Action changed)
        {
            this.changed = changed;
            groupName = group.Name.Trim();
            Classes.Add("filterGroupCard");
            name = Input(group.Name, "Название группы");
            name.Classes.Add("filterField");
            name.Classes.Add("filterGroupName");
            name.Width = 150;
            name.Watermark = "Название группы";
            name.IsVisible = false;
            nameHeading.MaxWidth = 160;
            nameHeading.TextTrimming = TextTrimming.CharacterEllipsis;
            var editName = IconButton("Edit", "Изменить название группы", () =>
            {
                name.Text = groupName;
                nameHeading.IsVisible = false;
                name.IsVisible = true;
                name.Focus();
                name.SelectAll();
            });
            editName.Classes.Add("filterNameEdit");
            editName.Content = new IconGlyph { Kind = "Edit", Width = 12, Height = 12 };
            void FinishNameEdit(bool save)
            {
                if (!name.IsVisible) return;
                if (save) groupName = (name.Text ?? "").Trim();
                name.IsVisible = false;
                nameHeading.IsVisible = true;
                UpdateGroupName();
                if (save) changed();
            }
            name.LostFocus += (_, _) => FinishNameEdit(save: true);
            name.AddHandler(KeyDownEvent, (_, key) =>
            {
                if (key.Key is not (Key.Enter or Key.Escape) || key.KeyModifiers != KeyModifiers.None) return;
                key.Handled = true;
                FinishNameEdit(save: key.Key == Key.Enter);
                editName.Focus(NavigationMethod.Tab);
            }, RoutingStrategies.Tunnel);
            all = JoinOption("И", "Выполняются все условия");
            any = JoinOption("ИЛИ", "Выполняется любое условие");
            joinHint.Classes.Add("filterJoinHint");
            joinHint.TextWrapping = TextWrapping.NoWrap;
            joinHint.TextTrimming = TextTrimming.CharacterEllipsis;
            SetJoin(group.RequireAll);
            all.Click += (_, _) => { SetJoin(true); changed(); };
            any.Click += (_, _) => { SetJoin(false); changed(); };
            var header = new Grid { ColumnDefinitions = new("Auto,Auto,*,Auto"), ColumnSpacing = 9 };
            var title = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 3,
                Children = { nameHeading, name, editName }
            };
            Add(header, title, 0);
            Add(header, JoinSegment(all, any), 0, 1);
            Add(header, joinHint, 0, 2);
            Add(header, Row(Up, Remove), 0, 3);
            foreach (var action in new[] { editName, Up, Remove }) action.Classes.Add("filterIconAction");
            foreach (var c in group.Conditions) AddCondition(c, conditions.Count);
            var add = Button("Добавить условие", () => AddCondition(BlankCondition(), conditions.Count, focus: true), icon: "Add");
            add.Classes.Add("filterAdd");
            Child = new StackPanel { Spacing = 10, Children = { header, rows, add } };
        }

        private void UpdateGroupName()
        {
            nameHeading.Text = groupName.Length > 0 ? groupName : defaultName;
            ToolTip.SetTip(nameHeading, groupName.Length > 0 ? groupName : null);
        }

        private void SetJoin(bool requireAll)
        {
            all.IsChecked = requireAll;
            any.IsChecked = !requireAll;
            joinHint.Text = requireAll ? "Выполняются все условия" : "Выполняется любое условие";
        }

        private void AddCondition(JournalCondition c, int index, bool focus = false)
        {
            var enabled = new CheckBox { IsChecked = c.Enabled, Classes = { "filterEnabled" } };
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
            label.Watermark = "Метка";
            label.IsVisible = showLabels;
            ToolTip.SetTip(label, "Краткое название условия для панели журнала.");
            ToolTip.SetTip(enabled, "Учитывать это условие при фильтрации.");
            var row = NewRow();
            SizeLabelColumn(row);
            JournalCondition ReadRow() => new(label.Text ?? "", (string)field.SelectedItem!, (string)op.SelectedItem!,
                value.Text ?? "", enabled.IsChecked == true);
            int Position() => conditions.FindIndex(item => item.View == row);
            void Move(int offset)
            {
                int from = Position();
                int to = from + offset;
                if (from < 0 || to < 0 || to >= conditions.Count) return;
                var item = conditions[from];
                conditions.RemoveAt(from);
                conditions.Insert(to, item);
                rows.Children.Move(from, to);
                value.Focus();
                changed();
            }
            void Duplicate() => AddCondition(ReadRow(), Position() + 1, focus: true);
            var remove = IconButton("Close", "Удалить условие", () =>
            {
                int current = Position();
                conditions.RemoveAt(current);
                rows.Children.RemoveAt(current);
                if (conditions.Count != 0) conditions[Math.Min(current, conditions.Count - 1)].Value.Focus();
                changed();
            });
            remove.Classes.Add("filterIconAction");
            var more = new Button { Content = "⋮", Classes = { "tool", "iconOnly", "filterIconAction" } };
            AutomationProperties.SetName(more, "Действия с условием");
            ToolTip.SetTip(more, "Действия с условием");
            more.Click += (_, _) =>
            {
                int current = Position();
                var up = Command("Переместить выше", () => Move(-1), "ArrowUp");
                up.IsEnabled = current > 0;
                var down = Command("Переместить ниже", () => Move(1), "ArrowDown");
                down.IsEnabled = current < conditions.Count - 1;
                new MenuFlyout { Items =
                {
                    Command("Дублировать", Duplicate, "Copy"), up, down
                }}.ShowAt(more);
            };
            row.AddHandler(KeyDownEvent, (_, key) =>
            {
                if (key.KeyModifiers == KeyModifiers.Alt && key.Key is Key.Up or Key.Down)
                    Move(key.Key == Key.Up ? -1 : 1);
                else if (key.KeyModifiers == KeyModifiers.Control && key.Key == Key.D) Duplicate();
                else return;
                key.Handled = true;
            }, RoutingStrategies.Tunnel);
            Control[] editors = [enabled, field, op, value, label, Row(more, remove)];
            foreach (var editor in new Control[] { field, op, value, label }) editor.Classes.Add("filterField");
            for (int i = 0; i < editors.Length; i++) Add(row, editors[i], 0, i);
            rows.Children.Insert(index, row);
            conditions.Insert(index, (row, label, value, ReadRow));
            enabled.IsCheckedChanged += (_, _) => changed();
            value.TextChanged += (_, _) => changed();
            label.TextChanged += (_, _) => changed();
            field.SelectionChanged += (_, _) => { Hint(); changed(); };
            op.SelectionChanged += (_, _) => changed();
            if (focus)
            {
                value.Focus();
                changed();
            }
        }
    }

    private Expander FilterPresets(Window window, Func<JournalFilterSet> read, Func<string?> draftName,
        Action<JournalFilterSet, string> load, Action<string, string?> changeDraftName, out Action clearSelection, out Action refreshDraft)
    {
        var sets = new Dictionary<string, JournalFilterSet>(journalConfig.FilterSets, StringComparer.OrdinalIgnoreCase);
        var names = new ComboBox { PlaceholderText = "Выберите набор", HorizontalAlignment = HorizontalAlignment.Stretch };
        clearSelection = () => names.SelectedItem = null;
        AutomationProperties.SetName(names, "Сохранённый набор");
        var note = Note("Загрузите набор в черновик. Для изменения журнала нажмите «Применить к журналу».");
        var expander = new Expander { HorizontalAlignment = HorizontalAlignment.Stretch, IsExpanded = true };
        var loadDraft = Button("Загрузить в черновик", null);
        var update = Button("Обновить набор", null);
        void RefreshDraft()
        {
            loadDraft.IsEnabled = names.SelectedItem is string;
            update.IsEnabled = names.SelectedItem is string key && StringComparer.OrdinalIgnoreCase.Equals(draftName(), key) &&
                sets.TryGetValue(key, out var saved) && !SameFilterSet(read(), saved);
        }
        refreshDraft = RefreshDraft;
        void Refresh(string? selected)
        {
            names.ItemsSource = sets.Keys.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray();
            names.SelectedItem = selected;
            names.IsVisible = sets.Count > 0;
            expander.Header = $"Сохранённые наборы ({sets.Count})";
        }
        void Save(string? selected, string message)
        {
            journalConfig = journalConfig with { FilterSets = new(sets, StringComparer.OrdinalIgnoreCase) };
            SaveJournalConfiguration();
            UpdateAppliedFilterSetLabel();
            Refresh(selected);
            RefreshDraft();
            note.Text = message;
        }
        void ChangeName(string old, string? name)
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(journalConfig.AppliedFilterSetName, old))
                journalConfig = journalConfig with { AppliedFilterSetName = name };
            changeDraftName(old, name);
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
            if (rename)
            {
                sets.Remove(old!);
                ChangeName(old!, name);
            }
            sets[name] = value;
            Save(name, $"Набор «{name}» сохранён.");
        }
        var create = new Button { Content = "Сохранить как новый набор…", Classes = { "tool" } };
        create.Click += async (_, _) => await NameSet(false);
        loadDraft.Click += (_, _) =>
        {
            if (names.SelectedItem is not string key) return;
            load(sets[key], key);
            note.Text = $"Условия набора «{key}» загружены в черновик.";
        };
        update.Click += (_, _) =>
        {
            if (!update.IsEnabled || names.SelectedItem is not string key) return;
            sets[key] = read();
            Save(key, $"Условия набора «{key}» обновлены.");
        };
        var rename = new Button { Content = "Переименовать…", Classes = { "tool" } };
        rename.Click += async (_, _) => await NameSet(true);
        var remove = new Button { Content = "Удалить…", Classes = { "tool" } };
        remove.Click += async (_, _) =>
        {
            if (names.SelectedItem is not string key || !await Dialog("Удалить набор", Note($"Удалить сохранённый набор «{key}»?"), "Удалить", window)) return;
            sets.Remove(key);
            ChangeName(key, null);
            Save(null, $"Набор «{key}» удалён.");
        };
        var manage = new WrapPanel { ItemSpacing = 6, LineSpacing = 5, Children = { loadDraft, update, rename, remove } };
        manage.IsVisible = false;
        names.SelectionChanged += (_, _) =>
        {
            manage.IsVisible = names.SelectedItem is string;
            RefreshDraft();
        };
        Refresh(draftName());
        RefreshDraft();
        expander.Content = new StackPanel { Spacing = 6, Children = { names, manage, create, note } };
        return expander;
    }
}
