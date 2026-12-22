using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;
using static TraceDesk.Avalonia.JournalFilters;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private event Action<bool, Exchange[], long[]>? PreviewJournalChanged;
    private static JournalCondition BlankCondition() => new("", "URL", "содержит", "", true);

    private static TextBlock FilterHeading(string text) => new()
    {
        Text = text, Classes = { "filterHeading" }, VerticalAlignment = VerticalAlignment.Center
    };

    private static Grid FilterSectionHeader(string title, Control action)
    {
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        Add(grid, FilterHeading(title), 0);
        Add(grid, action, 0, 1);
        return grid;
    }

    public static FuncValueConverter<ISolidColorBrush, IBrush> QuickFilterTint { get; } =
        new(ink => ink is null ? Brushes.Transparent : new SolidColorBrush(ink.Color, 0.13));

    private sealed class QuickFilterChip : ToggleButton
    {
        protected override Type StyleKeyOverride => typeof(ToggleButton);
        protected override void Toggle() => SetCurrentValue(IsCheckedProperty, IsChecked != true);
    }

    private static ContextMenu PausedFilterMenu(Action resume, Action remove) => new()
    {
        Items = { Command("Возобновить", resume, "Eye"), Command("Убрать условие", remove, "Close") }
    };

    private static ToggleButton FilterChip(string label, string ink, string hint)
    {
        var text = Label(label);
        var chip = new QuickFilterChip { Content = text, Tag = label, Classes = { "quickFilter" } };
        IDisposable? foreground = null;
        ContextMenu? pausedMenu = null;
        void UpdateState()
        {
            bool paused = chip.IsChecked == null;
            text.Text = paused ? $"{label} · пауза" : label;
            text.TextDecorations = paused ? TextDecorations.Strikethrough : null;
            AutomationProperties.SetName(chip, paused ? $"{label} · на паузе" : label);
            ToolTip.SetTip(chip, paused ? $"{hint} · на паузе. Нажмите, чтобы возобновить." : hint);
            chip.ContextMenu = paused ? pausedMenu ??= PausedFilterMenu(
                () => chip.IsChecked = true, () => chip.IsChecked = false) : null;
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

    private static Border JoinSegment(ToggleButton all, ToggleButton any)
    {
        var segment = new Border
        {
            Classes = { "filterJoin" },
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { all, any } }
        };
        foreach (var option in new[] { all, any })
        {
            option.IsTabStop = option.IsChecked == true;
            option.IsCheckedChanged += (_, _) => option.IsTabStop = option.IsChecked == true;
        }
        segment.AddHandler(KeyDownEvent, (_, key) =>
        {
            if (key.KeyModifiers != KeyModifiers.None || key.Key is not (Key.Left or Key.Right)) return;
            key.Handled = true;
            var next = key.Key == Key.Left ? all : any;
            next.RaiseEvent(new RoutedEventArgs(ToggleButton.ClickEvent));
            next.Focus(NavigationMethod.Directional);
        }, RoutingStrategies.Tunnel);
        return segment;
    }

    private void EditAdvancedFilters(object? sender, RoutedEventArgs e) => OpenFilterEditor(CurrentFilter());

    private async void OpenFilterEditor(JournalFilterSet initial, (int Group, int Row)? condition = null, string? quick = null)
    {
        if (viewedReproductionStep != null || OwnedWindows.Any(w => w.IsVisible && w.IsDialog)) return;
        var window = new Window
        {
            Title = "Фильтры журнала", Width = Math.Clamp(ClientSize.Width - 36, 640, 920),
            Height = Math.Clamp(ClientSize.Height - 55, 390, 840), MinWidth = 640, MinHeight = 390,
            Classes = { "journalFilterEditor" },
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var method = Choices(FilterMethods, FilterMethods[selectedMethod], "Метод запроса");
        method.MinWidth = 124;
        method.MaxWidth = 166;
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
        var tintedChips = protocols.Values.Concat(statuses.Values).ToArray();
        foreach (var chip in tintedChips) chip.Classes.Add("tinted");
        var quickChips = tintedChips.Concat(resources.Values).ToArray();
        var groups = new StackPanel { Spacing = 8 };
        var groupAll = JoinOption("И", "Должны выполняться все группы", "Группы: все (И)");
        var groupAny = JoinOption("ИЛИ", "Достаточно любой группы", "Группы: любая (ИЛИ)");
        var globalJoin = JoinSegment(groupAll, groupAny);
        globalJoin.Classes.Add("groupConnector");
        var groupSwitch = Row(Note("Между группами"), globalJoin);
        var cards = new List<FilterGroupCard>();
        var labelsIcon = new IconGlyph { Kind = "EyeOff", Width = 14, Height = 14 };
        var labelsText = Label("Метки выкл");
        var labels = new ToggleButton { Content = Row(labelsIcon, labelsText), Classes = { "filterLabels" } };
        AutomationProperties.SetName(labels, "Метки условий");
        ToolTip.SetTip(labels, "Показывать поля для меток условий в журнале");
        var result = Note();
        result.Classes.Add("filterResult");
        result.VerticalAlignment = VerticalAlignment.Center;
        result.TextWrapping = TextWrapping.Wrap;
        var apply = new Button { Classes = { "tool", "primary" }, Content = "Применить к журналу", IsDefault = true };
        var savePreset = Button("Сохранить набор…", null);
        AutomationProperties.SetName(savePreset, "Сохранить набор…");
        savePreset.Content = Row(Label("Сохранить набор…"), new IconGlyph { Kind = "ChevronDown", Width = 12, Height = 12 });
        savePreset.VerticalAlignment = VerticalAlignment.Stretch;
        var presetStatus = Note();
        presetStatus.Classes.Add("filterPresetStatus");
        presetStatus.TextWrapping = TextWrapping.NoWrap;
        presetStatus.TextTrimming = TextTrimming.CharacterEllipsis;
        var resetQuick = Button("Очистить быстрые фильтры", null);
        var resetConditions = Button("Очистить условия", null);
        var resetAll = Button("Очистить все фильтры", null);
        foreach (var reset in new[] { resetQuick, resetConditions, resetAll }) reset.Classes.Add("filterLink");
        ToolTip.SetTip(resetAll, "Очистить быстрые фильтры и все группы условий в этом окне.");
        CancellationTokenSource? counting = null;
        var matchesInPreview = new HashSet<long>();
        var changedEntries = new HashSet<long>();
        bool needsSnapshot = true;
        JournalFilterSet? previewDraft = null;
        bool loading = false;
        bool closed = false;
        bool matchAny = false;
        int pausedMethod = 0;
        string? draftPreset = journalConfig.AppliedFilterSetName;
        Action<JournalFilterSet>? refreshPreset = null;
        JournalFilterSet Read() => new JournalFilterSet(pausedMethod != 0 ? pausedMethod : method.SelectedIndex, 0, cards.Select(card => card.Read())
            .Select(g => g with { Conditions = g.Conditions.Where(c => c.HasValue || c.Name.Length > 0).ToArray() })
            .Where(g => g.Conditions.Length > 0 || g.Name.Length > 0).ToArray(),
            protocols.Where(p => p.Value.IsChecked != false).Select(p => p.Key).ToArray(),
            statuses.Where(s => s.Value.IsChecked != false).Select(s => s.Key).ToArray(), matchAny,
            ResourceTypes: resources.Where(r => r.Value.IsChecked != false).Select(r => r.Key).ToArray())
            .WithDisabledQuickFilters([
                .. (pausedMethod != 0 ? new[] { FilterMethods[pausedMethod] } : []),
                .. protocols.Where(p => p.Value.IsChecked == null).Select(p => p.Key),
                .. statuses.Where(s => s.Value.IsChecked == null).Select(s => FilterStatuses[s.Key]),
                .. resources.Where(r => r.Value.IsChecked == null).Select(r => FilterResourceTypes[r.Key].Caption)]);

        ContextMenu? methodPausedMenu = null;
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
            method.ContextMenu = paused ? methodPausedMenu ??= PausedFilterMenu(
                () => { SetMethod(pausedMethod); Changed(); }, () => { SetMethod(0); Changed(); }) : null;
            loading = wasLoading;
        }

        void Changed()
        {
            if (loading || closed) return;
            var draft = Read();
            apply.IsEnabled = !draft.HasInvalidValue;
            resetQuick.IsEnabled = draft.Method != 0 || quickChips.Any(chip => chip.IsChecked != false);
            resetConditions.IsEnabled = matchAny || cards.Count != 1 || cards.Any(card => card.HasEdits);
            resetAll.IsEnabled = resetQuick.IsEnabled || resetConditions.IsEnabled || draftPreset != null;
            refreshPreset?.Invoke(draft);
            counting?.Cancel();
            counting = null;
            needsSnapshot = true;
            changedEntries.Clear();
            previewDraft = draft;
            _ = UpdateResult(draft);
        }
        async Task UpdateResult(JournalFilterSet draft)
        {
            result.Classes.Remove("noMatches");
            result.Classes.Remove("error");
            ToolTip.SetTip(result, null);
            if (draft.HasInvalidValue)
            {
                result.Classes.Add("error");
                result.Text = "Исправьте отмеченные значения";
                return;
            }
            using var work = new CancellationTokenSource();
            counting = work;
            if (needsSnapshot) result.Text = "Подсчёт…";
            try
            {
                var matches = CreateFilter(draft);
                do
                {
                    await Task.Delay(180, work.Token);
                    bool reset = needsSnapshot;
                    var changed = changedEntries.ToArray();
                    changedEntries.Clear();
                    needsSnapshot = false;
                    var candidates = reset ? entries.Values.ToArray()
                        : changed.Select(id => entries.GetValueOrDefault(id)).OfType<Exchange>().ToArray();
                    int total = entries.Count;
                    var matching = await Task.Run(() => MatchRows(candidates, matches, work.Token), work.Token);
                    work.Token.ThrowIfCancellationRequested();
                    if (reset) matchesInPreview.Clear();
                    else matchesInPreview.ExceptWith(changed);
                    foreach (var row in matching) matchesInPreview.Add(row.Id);
                    result.Text = $"Будет показано {matchesInPreview.Count:N0} из {total:N0}";
                    result.Classes.Set("noMatches", matchesInPreview.Count == 0 && total != 0);
                } while (needsSnapshot || changedEntries.Count > 0);
            }
            catch (OperationCanceledException) when (work.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (work.IsCancellationRequested) return;
                needsSnapshot = true;
                result.Classes.Add("error");
                result.Text = "Не удалось подсчитать";
                ToolTip.SetTip(result, ex.Message);
            }
            finally { if (counting == work) counting = null; }
        }
        void JournalChanged(bool reset, Exchange[] added, long[] removed)
        {
            if (previewDraft is not { HasInvalidValue: false } draft) return;
            needsSnapshot |= reset;
            if (!needsSnapshot)
            {
                foreach (var row in added) changedEntries.Add(row.Id);
                changedEntries.UnionWith(removed);
            }
            if (counting == null) _ = UpdateResult(draft);
        }
        PreviewJournalChanged += JournalChanged;
        window.Closed += (_, _) =>
        {
            closed = true;
            PreviewJournalChanged -= JournalChanged;
            counting?.Cancel();
        };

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
        foreach (var chip in quickChips) chip.IsCheckedChanged += (_, _) => Changed();
        labels.IsCheckedChanged += (_, _) =>
        {
            bool visible = labels.IsChecked == true;
            labelsIcon.Kind = visible ? "Eye" : "EyeOff";
            labelsText.Text = visible ? "Метки вкл" : "Метки выкл";
            foreach (var card in cards) card.ShowLabels(visible);
        };
        static Grid QuickRow(string title, Control field)
        {
            var row = new Grid { ColumnDefinitions = new("65,*"), ColumnSpacing = 4 };
            Add(row, Note(title), 0);
            Add(row, field, 0, 1);
            return row;
        }
        static WrapPanel QuickChips(string name, IEnumerable<ToggleButton> chips)
        {
            var panel = new WrapPanel { ItemSpacing = 4, LineSpacing = 4, VerticalAlignment = VerticalAlignment.Center };
            panel.Children.AddRange(chips);
            AutomationProperties.SetName(panel, name);
            return panel;
        }
        var quickRows = new[]
        {
            QuickRow("Метод", method),
            QuickRow("Статус", QuickChips("Статус ответа", statuses.Values)),
            QuickRow("Протокол", QuickChips("Протокол", protocols.Values)),
            QuickRow("Ресурс", QuickChips("Тип ресурса", resources.Values))
        };
        method.HorizontalAlignment = HorizontalAlignment.Left;
        var basic = new Grid { ColumnDefinitions = new("*,1.25*"), RowDefinitions = new("Auto,Auto,Auto,Auto"),
            ColumnSpacing = 12, RowSpacing = 5, Classes = { "filterQuickGrid" } };
        for (int i = 0; i < quickRows.Length; i++) Add(basic, quickRows[i], i / 2, i % 2);
        void ArrangeQuickRows(double width)
        {
            bool wide = width >= 500;
            basic.ColumnDefinitions[1].Width = wide ? new GridLength(1.25, GridUnitType.Star) : new GridLength(0);
            for (int i = 0; i < quickRows.Length; i++)
            {
                Grid.SetRow(quickRows[i], wide ? i / 2 : i);
                Grid.SetColumn(quickRows[i], wide ? i % 2 : 0);
            }
        }
        basic.SizeChanged += (_, e) => ArrangeQuickRows(e.NewSize.Width);
        resetQuick.Click += (_, _) =>
        {
            loading = true;
            SetMethod(0);
            foreach (var chip in quickChips) chip.IsChecked = false;
            loading = false;
            Changed();
        };
        var source = Note("Без набора");
        var detach = Button("Оставить условия без набора", null);
        detach.Classes.Add("filterLink");
        ToolTip.SetTip(detach, "Продолжить с текущими фильтрами без привязки к сохранённому набору.");
        var presetActions = IconButton("More", "Действия с набором", () => { });
        var presets = FilterPresets(window, Read, () => draftPreset, name => draftPreset = name, Load, Changed, savePreset, presetStatus,
            source, detach, presetActions, out var presetPicker, out var clearPreset, out var refreshSavedPreset);
        refreshPreset = refreshSavedPreset;
        var groupActions = Button("Добавить группу условий", () => AddGroup(new("", false, [BlankCondition()])), icon: "Add");
        groupActions.Classes.Add("filterAdd");
        groupActions.Classes.Add("filterAddGroup");
        resetConditions.Click += (_, _) =>
        {
            loading = true;
            cards.Clear();
            matchAny = false;
            AddGroup(new("", false, [BlankCondition()]));
            loading = false;
            Changed();
            cards[0].FocusFirstValue();
        };
        resetAll.Click += (_, _) =>
        {
            draftPreset = null;
            clearPreset();
            Load(new(0, 0, []));
            cards[0].FocusFirstValue();
        };
        var conditionsHeading = FilterSectionHeader("Условия фильтрации", Row(labels, resetConditions));
        conditionsHeading.Classes.Add("filterConditionsHeader");
        var conditions = new StackPanel { Spacing = 10, Children = { conditionsHeading, groupSwitch, groups, groupActions } };
        var origin = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 6 };
        source.TextWrapping = TextWrapping.NoWrap;
        source.TextTrimming = TextTrimming.CharacterEllipsis;
        Add(origin, source, 0);
        Add(origin, Row(detach, presetActions), 0, 1);
        var body = new StackPanel { Spacing = 10, Margin = new Thickness(14, 12), Children =
        {
            FilterSectionHeader("Текущие условия", resetAll),
            origin,
            FilterSectionHeader("Быстрые фильтры", resetQuick),
            basic,
            new Separator { Margin = new Thickness(0, 2) },
            conditions
        }};
        void Apply()
        {
            if (apply.IsEnabled) window.Close(true);
        }
        apply.Click += (_, _) => Apply();
        var cancel = new Button { Classes = { "tool" }, Content = "Отмена", IsCancel = true };
        cancel.Click += (_, _) => window.Close(false);
        var layout = new Grid { RowDefinitions = new("*,Auto") };
        var content = new Grid { ColumnDefinitions = new("166,*"), RowDefinitions = new("Auto,*") };
        Add(content, presets, 1);
        var editor = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Add(content, editor, 1, 1);
        Add(layout, content, 0);
        var actions = new Grid { ColumnDefinitions = new("*,Auto,Auto,Auto"), RowDefinitions = new("Auto,Auto"),
            ColumnSpacing = 9, RowSpacing = 6 };
        Add(actions, presetStatus, 1);
        Grid.SetColumnSpan(presetStatus, 4);
        Add(actions, result, 0);
        cancel.HorizontalAlignment = HorizontalAlignment.Right;
        Add(actions, cancel, 0, 1);
        Add(actions, savePreset, 0, 2);
        Add(actions, apply, 0, 3);
        Add(layout, new Border { Classes = { "filterEditorFooter" }, Child = actions }, 1);
        window.AddHandler(KeyDownEvent, (_, key) =>
        {
            if (key.Key != Key.Enter || key.KeyModifiers != KeyModifiers.Control) return;
            key.Handled = true;
            Apply();
        }, RoutingStrategies.Tunnel);
        window.Content = layout;
        void ArrangeEditor(double width)
        {
            bool wide = width >= 720;
            presets.Classes.Set("compact", !wide);
            presetPicker(wide);
            content.ColumnDefinitions[0].Width = wide ? new GridLength(166) : new GridLength(0);
            Grid.SetRow(presets, wide ? 1 : 0);
            Grid.SetColumnSpan(presets, wide ? 1 : 2);
        }
        content.SizeChanged += (_, e) => ArrangeEditor(e.NewSize.Width);
        ArrangeEditor(window.Width);
        Load(initial);
        Control? target = null;
        if (condition is { } location) target = cards[location.Group].ValueAt(location.Row);
        else if (quick != null)
            target = quick == FilterMethods[initial.Method] ? method : quickChips.FirstOrDefault(chip => Equals(chip.Tag, quick));
        if (target != null)
            window.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (!window.IsVisible || !target.IsEffectivelyVisible) return;
                target.Focus(NavigationMethod.Tab);
                if (target is TextBox value)
                    value.SelectionStart = value.SelectionEnd = value.CaretIndex = value.Text?.Length ?? 0;
                target.BringIntoView();
            }, DispatcherPriority.Loaded);
        try
        {
            if (await WindowChrome.ShowDialog<bool>(window, this, "Filter"))
            {
                var draft = Read();
                string? appliedPreset = draftPreset != null && journalConfig.FilterSets.TryGetValue(draftPreset, out var saved) &&
                    SameFilterSet(draft, saved) ? draftPreset : null;
                ApplyFilterSet(draft, appliedPreset);
                Feedback.Text = "Фильтр применён";
            }
        }
        finally
        {
            FilterButton.Focus(NavigationMethod.Tab);
        }
    }

    private sealed class FilterGroupCard : Border
    {
        private readonly TextBox name;
        private readonly ToggleButton all;
        private readonly ToggleButton any;
        private readonly Button clear;
        private readonly Button add;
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
        private bool HasConditionEdits => conditions.Count != 1 || conditions[0].Read() != BlankCondition();
        internal bool HasEdits => groupName.Length > 0 || all.IsChecked == true || HasConditionEdits;
        internal TextBox ValueAt(int index) => conditions[index].Value;
        internal void FocusFirstValue()
        {
            if (conditions.Count > 0) conditions[0].Value.Focus();
        }
        internal void SetGroupPosition(int index, int count)
        {
            defaultName = count == 1 ? "Совпадение" : $"Группа {index + 1}";
            UpdateGroupName();
            Up.IsVisible = index > 0;
            Remove.IsVisible = count > 1;
            clear.IsVisible = count > 1;
        }

        private static Grid NewRow() => new()
        {
            ColumnDefinitions = new("25,1.05*,1.1*,2*,0,Auto"), ColumnSpacing = 8, Background = Brushes.Transparent
        };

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
            clear = Button("Очистить группу", () =>
            {
                conditions.Clear();
                rows.Children.Clear();
                AddCondition(BlankCondition(), 0, focus: true);
            });
            clear.Classes.Add("filterLink");
            this.changed = () =>
            {
                clear.IsEnabled = HasConditionEdits;
                changed();
            };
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
            Add(header, Row(clear, Up, Remove), 0, 3);
            foreach (var action in new[] { editName, Up, Remove }) action.Classes.Add("filterIconAction");
            add = Button("Добавить условие", () => AddCondition(BlankCondition(), conditions.Count, focus: true), icon: "Add");
            add.Classes.Add("filterAdd");
            foreach (var c in group.Conditions) AddCondition(c, conditions.Count);
            clear.IsEnabled = HasConditionEdits;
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
        }

        private void AddCondition(JournalCondition c, int index, bool focus = false)
        {
            var enabled = new CheckBox { IsChecked = c.Enabled, Classes = { "filterEnabled" } };
            AutomationProperties.SetName(enabled, "Учитывать условие");
            var field = Choices(FilterFields, c.Field, "Поле");
            string[] Operators() => field.SelectedItem switch
            {
                DurationFilterField => DurationFilterOperators,
                TimeFilterField or RequestNumberField => EqualityFirstOperators,
                RequestSizeField or ResponseSizeField => SizeFilterOperators,
                _ => FilterOperators
            };
            var op = Choices(c.LegacyTextSearch ? [.. Operators(), c.Operator] : Operators(), c.OperatorLabel, "Сравнение");
            field.HorizontalAlignment = op.HorizontalAlignment = HorizontalAlignment.Stretch;
            var value = Input(c.Value, "Значение условия");
            var end = Input(c.EndValue ?? "");
            var fromLabel = Note("с");
            fromLabel.Margin = new Thickness(0, 0, 6, 0);
            var toLabel = Note("по");
            toLabel.Margin = new Thickness(8, 0, 6, 0);
            var firstUnit = Note("Б");
            firstUnit.Margin = new Thickness(5, 0, 0, 0);
            var unit = Note();
            unit.Margin = new Thickness(6, 0, 0, 0);
            var inputs = new Grid { ColumnDefinitions = new("Auto,*,Auto,Auto,0,Auto") };
            Add(inputs, fromLabel, 0);
            Add(inputs, value, 0, 1);
            Add(inputs, firstUnit, 0, 2);
            Add(inputs, toLabel, 0, 3);
            Add(inputs, end, 0, 4);
            Add(inputs, unit, 0, 5);
            bool IsRange() => Equals(op.SelectedItem, RangeOperator);
            void UpdateInputs()
            {
                bool range = IsRange();
                fromLabel.IsVisible = toLabel.IsVisible = end.IsVisible = range;
                inputs.ColumnDefinitions[4].Width = range ? GridLength.Star : new GridLength(0);
                string fieldName = Equals(field.SelectedItem, RequestNumberField) ? "Номер запроса" : (string)field.SelectedItem!;
                AutomationProperties.SetName(value, range ? $"{fieldName} с" : "Значение условия");
                AutomationProperties.SetName(end, $"{fieldName} по");
                end.Watermark = field.SelectedItem switch
                {
                    DurationFilterField => "1500",
                    RequestNumberField => "200",
                    RequestSizeField or ResponseSizeField => "2 МБ",
                    _ => "12:30"
                };
                value.Watermark = field.SelectedItem switch
                {
                    "URL" or "Путь" => "Например, /orders", "Хост" => "Например, api.test",
                    "Статус" => "Например, 404", "Метод" => "Например, POST",
                    DurationFilterField => range ? "500" : "Например, 500 мс",
                    RequestNumberField => range ? "100" : "Например, 100",
                    TimeFilterField => range ? "12:15" : "12:15, 12:15:30 или 12:15:30.123",
                    RequestSizeField or ResponseSizeField => range ? "500 Б" : "500 Б, 1,5 кБ или 2 МБ",
                    _ => "Введите значение"
                };
            }
            UpdateInputs();
            var label = Input(c.Name, "Метка условия в журнале");
            label.Watermark = "Метка";
            label.IsVisible = showLabels;
            ToolTip.SetTip(label, "Краткое название условия для панели журнала.");
            ToolTip.SetTip(enabled, "Учитывать это условие при фильтрации.");
            var row = NewRow();
            SizeLabelColumn(row);
            JournalCondition ReadRow()
            {
                string selectedField = (string)field.SelectedItem!;
                string selectedOperator = (string)op.SelectedItem!;
                if (selectedField is DurationFilterField or TimeFilterField or RequestNumberField || IsSizeField(selectedField))
                    selectedOperator = ComparisonOperator(selectedField, selectedOperator);
                return new(label.Text ?? "", selectedField, selectedOperator, value.Text ?? "", enabled.IsChecked == true,
                    IsRange() ? end.Text ?? "" : null);
            }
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
                else add.Focus(NavigationMethod.Tab);
                changed();
            });
            remove.Classes.Add("filterIconAction");
            var up = Command("Переместить выше", () => Move(-1), "ArrowUp");
            var down = Command("Переместить ниже", () => Move(1), "ArrowDown");
            var rowMenu = new ContextMenu { Items = { Command("Дублировать условие", Duplicate, "Copy"), up, down } };
            rowMenu.Opening += (_, _) =>
            {
                int current = Position();
                up.IsEnabled = current > 0;
                down.IsEnabled = current >= 0 && current < conditions.Count - 1;
            };
            row.ContextMenu = rowMenu;
            row.AddHandler(KeyDownEvent, (_, key) =>
            {
                if (key.KeyModifiers == KeyModifiers.Alt && key.Key is Key.Up or Key.Down)
                    Move(key.Key == Key.Up ? -1 : 1);
                else if (key.KeyModifiers == KeyModifiers.Control && key.Key == Key.D) Duplicate();
                else return;
                key.Handled = true;
            }, RoutingStrategies.Tunnel);
            Control[] editors = [enabled, field, op, inputs, label, remove];
            foreach (var editor in new Control[] { field, op, value, end, label }) editor.Classes.Add("filterField");
            for (int i = 0; i < editors.Length; i++) Add(row, editors[i], 0, i);
            rows.Children.Insert(index, row);
            conditions.Insert(index, (row, label, value, ReadRow));
            var error = Note();
            error.Classes.Add("filterFieldError");
            row.RowDefinitions = new("Auto,Auto");
            Add(row, error, 1, 3);
            Grid.SetColumnSpan(error, 3);
            void Validate()
            {
                var condition = ReadRow();
                static bool BareNumber(string? text) => text?.TrimEnd() is { Length: > 0 } number && char.IsDigit(number[^1]);
                firstUnit.IsVisible = condition.IsSizeComparison && BareNumber(condition.Value);
                unit.Text = condition.IsSizeComparison ? "Б" : "мс";
                unit.IsVisible = condition.IsRange && (condition.IsSizeComparison ? BareNumber(condition.EndValue) :
                    condition.Field == DurationFilterField &&
                    condition.EndValue?.TrimEnd().EndsWith("мс", StringComparison.OrdinalIgnoreCase) != true);
                error.Text = condition.Field switch
                {
                    _ when condition.IsRange &&
                        (string.IsNullOrWhiteSpace(condition.Value) || string.IsNullOrWhiteSpace(condition.EndValue))
                        => "Укажите начало и конец диапазона",
                    _ when condition.ReversedRange => "Значение «по» должно быть не меньше значения «с»",
                    RequestNumberField => "Введите целый номер запроса от 1",
                    RequestSizeField or ResponseSizeField => "Введите размер в целых байтах, например 500 Б, 1,5 кБ или 2 МБ",
                    TimeFilterField => "Введите время в формате ЧЧ:ММ, ЧЧ:ММ:СС или ЧЧ:ММ:СС.ммм",
                    _ => "Введите целое число миллисекунд ≥ 0"
                };
                error.IsVisible = condition.HasInvalidValue;
                value.Classes.Set("invalid", condition.InvalidStart);
                end.Classes.Set("invalid", condition.InvalidEnd);
                string? hint = condition.Field switch
                {
                    DurationFilterField when condition.IsRange => "Длительность в миллисекундах. Обе границы включены.",
                    RequestNumberField when condition.IsRange => "Номера запросов из столбца «№». Обе границы включены.",
                    RequestNumberField when !condition.LegacyTextSearch => "Номер запроса из столбца «№».",
                    _ when condition.IsSizeComparison =>
                        "Число без единицы означает байты. 1 кБ = 1000 Б, 1 МБ = 1 000 000 Б." +
                        (condition.IsRange ? " Обе границы включены." : ""),
                    TimeFilterField when condition.IsRange =>
                        "Обе границы включены. «По 12:30» включает всю минуту. Если конец раньше начала, диапазон проходит через полночь.",
                    TimeFilterField when condition.IsTimeComparison =>
                        "Местное время начала запроса. Условие «= 12:15» включает всю минуту с 12:15:00 до 12:15:59.999.",
                    _ => null
                };
                ToolTip.SetTip(value, hint);
                ToolTip.SetTip(end, hint);
                AutomationProperties.SetHelpText(value, condition.InvalidStart ? error.Text : hint);
                AutomationProperties.SetHelpText(end, condition.InvalidEnd ? error.Text : hint);
            }
            Validate();
            enabled.IsCheckedChanged += (_, _) => { Validate(); changed(); };
            value.TextChanged += (_, _) => { Validate(); changed(); };
            end.TextChanged += (_, _) => { Validate(); changed(); };
            label.TextChanged += (_, _) => changed();
            field.SelectionChanged += (_, _) =>
            {
                var operators = Operators();
                if (!ReferenceEquals(op.ItemsSource, operators))
                {
                    op.ItemsSource = operators;
                    op.SelectedIndex = 0;
                }
                UpdateInputs();
                Validate();
                changed();
            };
            op.SelectionChanged += (_, _) =>
            {
                if (op.SelectedItem == null) return;
                UpdateInputs();
                Validate();
                changed();
            };
            if (focus)
            {
                value.Focus();
                changed();
            }
        }
    }

    private Border FilterPresets(Window window, Func<JournalFilterSet> read, Func<string?> draftName, Action<string?> setDraftName,
        Action<JournalFilterSet> load, Action changed, Button saveMenu, TextBlock status, TextBlock source, Button detach, Button more,
        out Action<bool> useList, out Action clearSelection, out Action<JournalFilterSet> refreshDraft)
    {
        var sets = new Dictionary<string, JournalFilterSet>(journalConfig.FilterSets, StringComparer.OrdinalIgnoreCase);
        var names = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "Выбрать набор…",
            Classes = { "filterField" },
            ItemTemplate = new FuncDataTemplate<string>((name, _) => new TextBlock
            {
                Text = name, TextTrimming = TextTrimming.CharacterEllipsis
            })
        };
        AutomationProperties.SetName(names, "Сохранённый набор");
        var list = new ListBox
        {
            Classes = { "filterPresetList" },
            ItemTemplate = new FuncDataTemplate<string>((name, _) =>
            {
                var nameText = Label(name ?? "");
                nameText.TextWrapping = TextWrapping.NoWrap;
                nameText.TextTrimming = TextTrimming.CharacterEllipsis;
                var item = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 7 };
                var icon = new IconGlyph { Kind = "Filter", Width = 14, Height = 14 };
                Add(item, icon, 0);
                Add(item, nameText, 0, 1);
                ToolTip.SetTip(item, name);
                return item;
            })
        };
        AutomationProperties.SetName(list, "Сохранённые наборы");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var empty = Note("Нет сохранённых наборов");
        useList = wide =>
        {
            names.IsVisible = !wide;
            list.IsVisible = wide;
        };
        var create = new MenuItem { Header = "Сохранить как новый…" };
        var save = new MenuItem { Header = "Обновить набор…", IsVisible = false };
        saveMenu.Flyout = new MenuFlyout { Items = { create, save } };
        var restore = new MenuItem { Header = "Восстановить условия набора" };
        var rename = new MenuItem { Header = "Переименовать набор…" };
        var remove = new MenuItem { Header = "Удалить набор…" };
        more.Flyout = new MenuFlyout { Items = { restore, rename, remove } };
        JournalFilterSet? baseline = null;
        bool settingSelection = false;

        void SetStatus(string? message, bool error = false)
        {
            status.Text = message;
            status.IsVisible = message != null;
            status.Classes.Set("error", error);
            ToolTip.SetTip(status, message);
        }
        void RefreshDraft(JournalFilterSet draft)
        {
            baseline ??= draft;
            var name = draftName();
            var saved = name != null ? sets.GetValueOrDefault(name) : null;
            bool modified = saved != null && !SameFilterSet(draft, saved);
            saveMenu.IsEnabled = !draft.HasInvalidValue;
            save.IsVisible = saved != null;
            save.IsEnabled = modified && !draft.HasInvalidValue;
            detach.IsVisible = saved != null;
            more.IsVisible = saved != null;
            restore.IsVisible = modified;
            source.Text = saved != null ? $"На основе «{name}»" : "Без набора";
            ToolTip.SetTip(source, source.Text);
            ToolTip.SetTip(more, saved != null ? $"Действия с набором «{name}»" : null);
            SetStatus(modified ? "Есть несохранённые изменения" : null);
        }
        refreshDraft = RefreshDraft;
        void SelectDraft(bool refreshItems = false)
        {
            settingSelection = true;
            try
            {
                if (refreshItems)
                {
                    var sorted = sets.Keys.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray();
                    names.ItemsSource = list.ItemsSource = sorted;
                    names.IsEnabled = sets.Count > 0;
                    empty.IsVisible = sets.Count == 0;
                }
                names.SelectedItem = list.SelectedItem = draftName();
                ToolTip.SetTip(names, draftName() ?? (sets.Count == 0 ? "Нет сохранённых наборов" : null));
            }
            finally { settingSelection = false; }
        }
        clearSelection = () =>
        {
            baseline = null;
            SelectDraft();
        };
        detach.Click += (_, _) =>
        {
            if (draftName() == null) return;
            setDraftName(null);
            SelectDraft();
            changed();
            if (names.IsVisible) names.Focus(NavigationMethod.Tab);
            else list.Focus(NavigationMethod.Tab);
        };
        bool PersistSets(Dictionary<string, JournalFilterSet> updated, string? oldName = null, string? newName = null)
        {
            var next = journalConfig with { FilterSets = updated };
            if (oldName != null && sets.Comparer.Equals(next.AppliedFilterSetName, oldName))
                next = next with { AppliedFilterSetName = newName };
            try { WriteJournalConfiguration(next); }
            catch (Exception ex)
            {
                SetStatus($"Не удалось сохранить набор. {ex.Message}", error: true);
                return false;
            }
            journalConfig = next;
            sets = updated;
            UpdateFilterSetsButtonHint();
            return true;
        }
        void CompleteSave(string? selected, string message, bool savedDraft = false)
        {
            setDraftName(selected);
            if (savedDraft) baseline = read();
            SelectDraft(refreshItems: true);
            RefreshDraft(read());
            SetStatus(status.Text is { } pending ? $"{pending}. {message}" : message);
        }
        async Task NameSet(bool rename)
        {
            string? old = draftName();
            if (rename && old == null) return;
            string label = rename ? "Новое название набора" : "Название набора";
            var input = Input(rename ? old! : "", label);
            input.Watermark = "Например, ошибки API";
            var error = Note();
            var form = new StackPanel { Spacing = 6 };
            if (rename) form.Children.Add(Note($"Текущее название — «{old}»"));
            form.Children.Add(Field(label, input));
            form.Children.Add(error);
            bool Valid()
            {
                string key = input.Text?.Trim() ?? "";
                if (key.Length > 0 && (!sets.ContainsKey(key) || rename && sets.Comparer.Equals(key, old))) return true;
                Message(error, key.Length == 0 ? "Введите название." : "Набор с таким названием уже есть.", "Error");
                return false;
            }
            if (!await Dialog(rename ? "Переименовать набор" : "Сохранить новый набор", form,
                rename ? "Переименовать набор" : "Сохранить", window, Valid,
                draft: () => input.Text?.Trim() ?? "")) return;
            string name = input.Text!.Trim();
            var updated = new Dictionary<string, JournalFilterSet>(sets, sets.Comparer);
            if (rename) updated.Remove(old!);
            updated[name] = rename ? sets[old!] : read();
            if (PersistSets(updated, rename ? old : null, name))
                CompleteSave(name, rename ? $"Набор «{name}» переименован." : $"Набор «{name}» сохранён.", savedDraft: !rename);
        }
        create.Click += async (_, _) => { if (saveMenu.IsEnabled) await NameSet(false); };
        save.Click += async (_, _) =>
        {
            if (!save.IsEnabled || draftName() is not string key) return;
            if (!await Dialog($"Обновить «{key}»?", Note("Текущие условия заменят сохранённые в наборе."),
                "Обновить набор", window)) return;
            var updated = new Dictionary<string, JournalFilterSet>(sets, sets.Comparer) { [key] = read() };
            if (PersistSets(updated)) CompleteSave(key, $"Набор «{key}» сохранён.", savedDraft: true);
        };
        rename.Click += async (_, _) => await NameSet(true);
        remove.Click += async (_, _) =>
        {
            if (draftName() is not string key || !await Dialog("Удалить набор", Note($"Удалить сохранённый набор «{key}»?"), "Удалить набор", window)) return;
            var updated = new Dictionary<string, JournalFilterSet>(sets, sets.Comparer);
            updated.Remove(key);
            if (PersistSets(updated, key)) CompleteSave(null, $"Набор «{key}» удалён.");
        };
        async Task OpenPreset(string key, bool confirm)
        {
            if (confirm)
            {
                names.IsDropDownOpen = false;
                SelectDraft();
                if (!await Dialog("Заменить текущие условия?", Note("Условия в редакторе будут заменены сохранёнными."), "Загрузить набор", window))
                    return;
            }
            setDraftName(key);
            SelectDraft();
            baseline = null;
            load(sets[key]);
        }
        restore.Click += async (_, _) =>
        {
            if (restore.IsVisible && draftName() is string key) await OpenPreset(key, confirm: true);
        };
        async Task Pick(object? item)
        {
            if (settingSelection || item is not string key || sets.Comparer.Equals(draftName(), key)) return;
            await OpenPreset(key, confirm: baseline != null && !SameFilterSet(read(), baseline));
        }
        names.SelectionChanged += async (_, _) => await Pick(names.SelectedItem);
        list.SelectionChanged += async (_, _) => await Pick(list.SelectedItem);
        SelectDraft(refreshItems: true);
        var controls = new Grid { RowDefinitions = new("Auto,Auto,Auto,*"), RowSpacing = 5 };
        Add(controls, FilterHeading("Сохранённые наборы"), 0);
        Add(controls, names, 1);
        Add(controls, empty, 2);
        Add(controls, list, 3);
        return new Border { Classes = { "filterPresetSidebar" }, Child = controls };
    }
}
