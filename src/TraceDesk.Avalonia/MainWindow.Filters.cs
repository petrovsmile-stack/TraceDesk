using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System.Globalization;
using System.Text.Json;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private static readonly string[] FilterFields = ["URL", "Хост", "Путь", "Метод", "Статус", "Алиас",
        "Тело запроса", "Тело ответа", "Заголовки запроса", "Заголовки ответа", DurationFilterField, "Всё"];
    private static readonly string[] FilterOperators = ["содержит", "не содержит", "равно", "не равно"];
    private const string DurationFilterField = "Длительность";
    private static readonly (string Symbol, string Operator)[] DurationComparisons =
        [(">", "больше"), ("≥", "не меньше"), ("<", "меньше"), ("≤", "не больше"), ("=", "равно")];
    private static readonly string[] DurationFilterOperators = DurationComparisons.Select(option => option.Symbol).ToArray();
    private static readonly string[] FilterMethods = ["Все методы", "GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "CONNECT", "WSS"];
    private static readonly string[] FilterStatuses = ["Все статусы", "1xx", "2xx", "3xx", "4xx", "5xx"];
    private static readonly Dictionary<JournalResourceType, (string Caption, string Hint)> FilterResourceTypes = new()
    {
        [JournalResourceType.FetchXhr] = ("Fetch/XHR", "Запросы fetch и XMLHttpRequest"),
        [JournalResourceType.JavaScript] = ("JS", "Скрипты JavaScript"),
        [JournalResourceType.Image] = ("Img", "Изображения")
    };
    private static readonly TextDecorationCollection pausedFilterStrikethrough =
    [
        new TextDecoration
        {
            Location = TextDecorationLocation.Strikethrough,
            StrokeThickness = 2,
            StrokeThicknessUnit = TextDecorationUnit.Pixel
        }
    ];
    private static readonly string[] FilterProtocols = ["HTTP", "HTTPS", "WS"];
    private static string ProtocolOf(Exchange entry)
    {
        string url = entry.Request.Url;
        if (entry.Socket != null || url.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)) return "WS";
        if (entry.IsTunnel || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return "HTTPS";
        return url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "HTTP" : "";
    }
    private sealed record JournalCondition(string Name, string Field, string Operator, string Value, bool Enabled)
    {
        private readonly long durationThreshold = Field == DurationFilterField &&
            long.TryParse(Value.AsSpan().Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long ms) ? ms : -1;

        internal bool Active => Enabled && !string.IsNullOrWhiteSpace(Value);
        internal bool HasInvalidDuration => Field == DurationFilterField && !string.IsNullOrWhiteSpace(Value) && durationThreshold < 0;
        private string ConditionValue => Field == DurationFilterField ? $"{Value.Trim()} мс" : $"«{Value}»";
        private string DurationTagValue => durationThreshold > 1000
            ? (durationThreshold / 1000m).ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")) + "с"
            : ConditionValue;
        internal string OperatorLabel => Field == DurationFilterField
            ? DurationComparisons.FirstOrDefault(option => option.Operator == Operator).Symbol ?? Operator
            : Operator;
        internal string Description => $"{Field} {OperatorLabel} {ConditionValue}";
        internal string TagCaption => !string.IsNullOrWhiteSpace(Name) ? Name :
            Field == DurationFilterField ? $"{OperatorLabel} {DurationTagValue}" : Value;
        internal bool ReadsPayload => Active && Field is "Тело запроса" or "Тело ответа" or
            "Заголовки запроса" or "Заголовки ответа" or "Всё";
        internal bool Matches(Exchange row)
        {
            if (Field == DurationFilterField)
            {
                long duration = row.DurationMs;
                // HAR entries without a time are stored as zero milliseconds.
                if (durationThreshold < 0 || duration < 0 || (duration == 0 && row.ImportedFileName != null)) return false;
                return Operator switch
                {
                    "больше" => duration > durationThreshold,
                    "не меньше" => duration >= durationThreshold,
                    "меньше" => duration < durationThreshold,
                    "не больше" => duration <= durationThreshold,
                    "равно" => duration == durationThreshold,
                    _ => false
                };
            }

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
    private sealed record JournalFilterSet(int Method, int Status, FilterGroup[] Groups, string[]? Protocols = null,
        int[]? StatusClasses = null, bool MatchAnyGroup = false, string[]? DisabledQuickFilters = null,
        JournalResourceType[]? ResourceTypes = null)
    {
        internal bool HasInvalidDuration => Groups.Any(group => group.Conditions.Any(condition => condition.HasInvalidDuration));
        internal int[] ReadStatuses() => (StatusClasses ?? [Status]).Where(s => s is >= 1 and <= 5).Distinct().Order().ToArray();
        internal int ActiveMethod => Method > 0 && Method < FilterMethods.Length && QuickEnabled(FilterMethods[Method]) ? Method : 0;
        internal int[] ReadActiveStatuses() => ReadStatuses().Where(status => QuickEnabled(FilterStatuses[status])).ToArray();
        internal string[] ReadActiveProtocols() => (Protocols ?? []).Where(QuickEnabled).ToArray();
        internal JournalResourceType[] ReadActiveResourceTypes() => (ResourceTypes ?? [])
            .Where(type => QuickEnabled(FilterResourceTypes[type].Caption)).ToArray();

        private bool QuickEnabled(string caption) => DisabledQuickFilters?.Contains(caption, StringComparer.Ordinal) != true;

        internal JournalFilterSet WithDisabledQuickFilters(string[]? disabled)
        {
            if (disabled is not { Length: > 0 }) return this with { DisabledQuickFilters = null };
            var captions = (Protocols ?? []).Concat(ReadStatuses().Select(status => FilterStatuses[status]))
                .Concat((ResourceTypes ?? []).Select(type => FilterResourceTypes[type].Caption));
            if (Method > 0 && Method < FilterMethods.Length) captions = captions.Append(FilterMethods[Method]);
            var valid = disabled.Intersect(captions, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            return this with { DisabledQuickFilters = valid.Length == 0 ? null : valid };
        }
    }
    private FilterGroup[] filterGroups = [];
    private bool matchAnyFilterGroup;
    private bool FilterReadsDetails => viewedReproductionStep == null &&
        (selectedResourceTypes.Any(type => !disabledQuickFilters.Contains(FilterResourceTypes[type].Caption, StringComparer.Ordinal)) ||
         filterGroups.Any(group => group.Conditions.Any(condition => condition.ReadsPayload)));
    private readonly DispatcherTimer urlDebounce = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private int selectedMethod;
    private string[] selectedProtocols = [];
    private int[] selectedStatuses = [];
    private JournalResourceType[] selectedResourceTypes = [];
    private string[] disabledQuickFilters = [];
    private bool HasJournalConditions => selectedMethod > 0 || selectedStatuses.Length > 0 || selectedProtocols.Length > 0 ||
        selectedResourceTypes.Length > 0 ||
        filterGroups.Length != 0 || journalConfig.AppliedFilterSetName != null;
    private JournalFilterSet CurrentFilter() => new(selectedMethod, selectedStatuses.Length == 1 ? selectedStatuses[0] : 0,
        filterGroups, selectedProtocols, selectedStatuses, matchAnyFilterGroup,
        disabledQuickFilters.Length == 0 ? null : disabledQuickFilters, selectedResourceTypes);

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
        if (!ready) return;
        journalConfig = journalConfig with { Filter = CurrentFilter() };
        SaveJournalConfiguration();
    }

    private void UpdateFilterLabel()
    {
        UpdateAppliedFilterSetLabel();
        int count = filterGroups.Sum(group => group.Conditions.Count(condition => condition.Active)) +
            (selectedMethod > 0 ? 1 : 0) + selectedStatuses.Length + selectedProtocols.Length +
            selectedResourceTypes.Length - disabledQuickFilters.Length;
        FilterBadge.IsVisible = count > 0;
        FilterBadgeCount.Text = count.ToString();
        FilterButton.Classes.Set("active", count != 0);
        FilterTags.Children.Clear();
        if (selectedMethod > 0) AddQuickFilterTag(FilterMethods[selectedMethod], "Метод", () => selectedMethod = 0);
        foreach (var protocol in selectedProtocols) AddQuickFilterTag(protocol, "Протокол",
            () => selectedProtocols = selectedProtocols.Where(p => p != protocol).ToArray());
        foreach (int status in selectedStatuses) AddQuickFilterTag(FilterStatuses[status], "Статус ответа",
            () => selectedStatuses = selectedStatuses.Where(s => s != status).ToArray());
        foreach (var type in selectedResourceTypes) AddQuickFilterTag(FilterResourceTypes[type].Caption, "Тип ресурса",
            () => selectedResourceTypes = selectedResourceTypes.Where(selected => selected != type).ToArray());
        for (int groupIndex = 0; groupIndex < filterGroups.Length; groupIndex++)
        {
            int group = groupIndex;
            var filterGroup = filterGroups[group];
            var conditions = filterGroup.Conditions;
            string groupCaption = string.IsNullOrWhiteSpace(filterGroup.Name) ? $"Группа {group + 1}" :
                $"Группа {group + 1} «{filterGroup.Name}»";
            for (int conditionIndex = 0; conditionIndex < conditions.Length; conditionIndex++)
            {
                int index = conditionIndex;
                var condition = conditions[index];
                if (string.IsNullOrWhiteSpace(condition.Value)) continue;
                AddFilterTag(condition.TagCaption, condition.Enabled, $"{groupCaption}: {condition.Description}",
                    () => ChangeCondition(group, index, remove: true), () => ChangeCondition(group, index, remove: false));
            }
        }
        FilterTagStrip.IsVisible = FilterTags.Children.Count != 0;
        UpdateSearchCommands();
    }

    private void UpdateAppliedFilterSetLabel()
    {
        string? name = journalConfig.AppliedFilterSetName;
        bool modified = name != null && journalConfig.FilterSets.TryGetValue(name, out var saved) &&
            !SameFilterSet(CurrentFilter(), saved);
        string? label = name == null ? null : $"Набор: {name}";
        AppliedFilterSetLabel.Text = label;
        AppliedFilterSetLabelPanel.IsVisible = label != null;
        AppliedFilterSetChanged.IsVisible = modified;
        string action = label == null ? "Применить набор…" : $"Применить набор… · {label}" + (modified ? " · изменён" : "");
        AutomationProperties.SetName(FilterSetsButton, action);
        ToolTip.SetTip(FilterSetsButton, action);
    }

    private void AddQuickFilterTag(string caption, string hint, Action remove)
    {
        bool enabled = !disabledQuickFilters.Contains(caption, StringComparer.Ordinal);
        AddFilterTag(caption, enabled, hint, () =>
        {
            remove();
            disabledQuickFilters = disabledQuickFilters.Where(item => item != caption).ToArray();
            FinishFilterChange();
        }, () =>
        {
            disabledQuickFilters = enabled ? [.. disabledQuickFilters, caption]
                : disabledQuickFilters.Where(item => item != caption).ToArray();
            FinishFilterChange();
        });
    }

    private void ScrollFilterTags(object? sender, PointerWheelEventArgs e)
    {
        double scrollableWidth = FilterTagStrip.Extent.Width - FilterTagStrip.Viewport.Width;
        if (e.Delta.Y == 0 || e.Delta.X != 0 || scrollableWidth <= 0) return;

        const double wheelStep = 50;
        var offset = FilterTagStrip.Offset;
        FilterTagStrip.Offset = new Vector(Math.Clamp(offset.X - e.Delta.Y * wheelStep, 0, scrollableWidth), offset.Y);
        e.Handled = true;
    }

    private void AddFilterTag(string caption, bool enabled, string hint, Action remove, Action toggle)
    {
        var text = new TextBlock { Text = caption, MaxWidth = 140,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextDecorations = enabled ? null : pausedFilterStrikethrough };
        text.Bind(TextBlock.FontSizeProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SecondaryFontSize"));
        ToolTip.SetTip(text, hint);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, Classes = { "filterTagActions" } };
        var chip = new Border { Child = new Grid { Children = { text, actions } }, Classes = { "appliedFilter" } };
        chip.Classes.Set("active", enabled);
        AutomationProperties.SetName(chip, $"{caption} · {hint}" + (enabled ? "" : " · на паузе"));
        actions.Bind(StackPanel.BackgroundProperty, chip.GetObservable(Border.BackgroundProperty));
        actions.Children.Add(TagAction(enabled ? "Eye" : "EyeOff",
            enabled ? "Приостановить условие" : "Возобновить", toggle, toggles: true));
        actions.Children.Add(TagAction("Close", "Убрать условие", remove, toggles: false));
        FilterTags.Children.Add(chip);

        Button TagAction(string kind, string action, Action update, bool toggles)
        {
            var focusMethod = NavigationMethod.Tab;
            var button = Button("", () =>
            {
                int index = chip.IsKeyboardFocusWithin ? FilterTags.Children.IndexOf(chip) : -1;
                update();
                if (index < 0) return;

                var target = FilterButton;
                if (FilterTags.Children.Count > 0 &&
                    FilterTags.Children[Math.Min(index, FilterTags.Children.Count - 1)] is Border { Child: Grid neighbour } &&
                    neighbour.Children[1] is StackPanel neighbourActions &&
                    neighbourActions.Children[toggles ? 0 : 1] is Button actionButton)
                    target = actionButton;
                target.Focus(focusMethod);
            });
            button.GotFocus += (_, e) =>
            {
                bool keyboard = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
                chip.Classes.Set("keyboardFocus", keyboard);
                if (keyboard)
                    Dispatcher.UIThread.Post(() => { if (button.IsFocused) button.BringIntoView(); }, DispatcherPriority.Loaded);
            };
            button.LostFocus += (_, _) => chip.Classes.Remove("keyboardFocus");
            button.AddHandler(PointerReleasedEvent, (_, e) =>
            {
                if (e.InitialPressMouseButton == MouseButton.Left) focusMethod = NavigationMethod.Pointer;
            }, RoutingStrategies.Tunnel);
            button.AddHandler(KeyDownEvent, (_, _) => focusMethod = NavigationMethod.Tab, RoutingStrategies.Tunnel);
            button.Content = new IconGlyph { Kind = kind, Width = 13, Height = 13 };
            button.Classes.Add("filterTag");
            AutomationProperties.SetName(button, $"{action} «{caption}» · {hint}");
            ToolTip.SetTip(button, $"{action} · {hint}");
            return button;
        }
    }

    private void ChangeCondition(int groupIndex, int conditionIndex, bool remove)
    {
        var group = filterGroups[groupIndex];
        var condition = group.Conditions[conditionIndex];
        var updated = remove ? group.Conditions.Where((_, index) => index != conditionIndex).ToArray()
            : group.Conditions.Select((item, index) => index == conditionIndex ? condition with { Enabled = !condition.Enabled } : item).ToArray();
        filterGroups = filterGroups.Select((item, index) => index == groupIndex ? group with { Conditions = updated } : item).ToArray();
        FinishFilterChange();
    }

    private void UpdateSearchCommands()
    {
        if (ClearUrlSearchButton == null || ClearFiltersButton == null) return;
        ClearUrlSearchButton.IsVisible = !string.IsNullOrEmpty(UrlSearch.Text);
        ClearFiltersButton.IsEnabled = viewedReproductionStep == null && HasJournalConditions;
    }

    private static JournalFilterSet NormalizeFilterSet(JournalFilterSet set)
    {
        var statuses = set.ReadStatuses();
        return (set with
        {
            Method = Math.Clamp(set.Method, 0, FilterMethods.Length - 1),
            Status = statuses.Length == 1 ? statuses[0] : 0,
            StatusClasses = statuses,
            Protocols = FilterProtocols.Intersect(set.Protocols ?? [], StringComparer.OrdinalIgnoreCase).ToArray(),
            ResourceTypes = FilterResourceTypes.Keys.Intersect(set.ResourceTypes ?? []).ToArray()
        }).WithDisabledQuickFilters(set.DisabledQuickFilters);
    }

    private static bool SameFilterSet(JournalFilterSet first, JournalFilterSet second) =>
        JsonSerializer.Serialize(NormalizeFilterSet(first)) == JsonSerializer.Serialize(NormalizeFilterSet(second));

    private void ApplyFilterSet(JournalFilterSet set, string? name = null)
    {
        set = NormalizeFilterSet(set);
        selectedMethod = set.Method;
        selectedStatuses = set.StatusClasses!;
        selectedProtocols = set.Protocols!;
        selectedResourceTypes = set.ResourceTypes!;
        disabledQuickFilters = set.DisabledQuickFilters ?? [];
        filterGroups = set.Groups;
        matchAnyFilterGroup = set.MatchAnyGroup;
        journalConfig = journalConfig with { AppliedFilterSetName = name != null && journalConfig.FilterSets.ContainsKey(name) ? name : null };
        FinishFilterChange();
    }

    private static string DescribeFilter(JournalFilterSet set)
    {
        var parts = new List<string>();
        if (set.ActiveMethod > 0) parts.Add(FilterMethods[set.ActiveMethod]);
        if (set.ReadActiveProtocols() is { Length: > 0 } selected) parts.Add("Протокол: " + string.Join(" или ", selected));
        if (set.ReadActiveStatuses() is { Length: > 0 } codes) parts.Add("Статус: " + string.Join(" или ", codes.Select(s => FilterStatuses[s])));
        if (set.ReadActiveResourceTypes() is { Length: > 0 } types)
            parts.Add("Тип ресурса: " + string.Join(" или ", types.Select(type => FilterResourceTypes[type].Caption)));
        var groups = new List<string>();
        foreach (var group in set.Groups)
        {
            var active = group.Conditions.Where(c => c.Active).Select(c => c.Description).ToArray();
            if (active.Length > 0) groups.Add(active.Length == 1 ? active[0] :
                "(" + string.Join(group.RequireAll ? " И " : " ИЛИ ", active) + ")");
        }
        if (set.MatchAnyGroup && groups.Count > 1) parts.Add("(" + string.Join(" ИЛИ ", groups) + ")");
        else parts.AddRange(groups);
        return string.Join(" И ", parts);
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
        global::Avalonia.Controls.Primitives.FlyoutBase.SetAttachedFlyout(UrlHistoryButton, menu);
        menu.ShowAt(UrlHistoryButton);
    }

    private void OpenFilterSets(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        var reset = Command("Сбросить условия", () => ApplyFilterSet(new(0, 0, [])), "ClearFilter");
        reset.IsEnabled = HasJournalConditions;
        menu.Items.Add(reset);
        foreach (var (name, value) in journalConfig.FilterSets.OrderBy(pair => pair.Key, StringComparer.CurrentCultureIgnoreCase))
            menu.Items.Add(Command(name, () => ApplyFilterSet(value, name), ""));
        global::Avalonia.Controls.Primitives.FlyoutBase.SetAttachedFlyout(FilterSetsButton, menu);
        menu.ShowAt(FilterSetsButton);
    }
}
