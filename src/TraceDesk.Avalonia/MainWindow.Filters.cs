using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Text.Json;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;
using static TraceDesk.Avalonia.JournalFilters;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private static readonly TextDecorationCollection pausedFilterStrikethrough =
    [
        new TextDecoration
        {
            Location = TextDecorationLocation.Strikethrough,
            StrokeThickness = 2,
            StrokeThicknessUnit = TextDecorationUnit.Pixel
        }
    ];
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

    private void AddJournalCondition(JournalCondition condition)
    {
        if (viewedReproductionStep != null) return;
        for (int i = 0; i < filterGroups.Length; i++)
        {
            var group = filterGroups[i];
            int index = Array.FindIndex(group.Conditions, item => item.Field == condition.Field &&
                item.Operator == condition.Operator && item.Value.Equals(condition.Value, StringComparison.OrdinalIgnoreCase));
            if (index < 0) continue;
            if (!group.Conditions[index].Enabled) ChangeCondition(i, index, remove: false);
            return;
        }

        // Keep existing OR groups intact and never mutate a saved set shared with the editor.
        if (!matchAnyFilterGroup && filterGroups.LastOrDefault() is { RequireAll: true } last)
            filterGroups = [.. filterGroups[..^1], last with { Conditions = [.. last.Conditions, condition] }];
        else
            filterGroups = [.. filterGroups, new("", true, [condition])];
        FinishFilterChange();
        Dispatcher.UIThread.Post(() => FilterTags.Children.LastOrDefault()?.BringIntoView(), DispatcherPriority.Loaded);
    }

    private void UpdateFilterLabel()
    {
        UpdateFilterSetsButtonHint();
        int count = filterGroups.Sum(group => group.Conditions.Count(condition => condition.Active)) +
            (selectedMethod > 0 ? 1 : 0) + selectedStatuses.Length + selectedProtocols.Length +
            selectedResourceTypes.Length - disabledQuickFilters.Length;
        FilterBadge.IsVisible = count > 0;
        FilterBadgeCount.Text = count.ToString();
        FilterButton.Classes.Set("active", count != 0);
        FlyoutBase.GetAttachedFlyout(HiddenFiltersButton)?.Hide();
        filterTagEntries.Clear();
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
                    () => ChangeCondition(group, index, remove: true), () => ChangeCondition(group, index, remove: false),
                    (group, index));
            }
        }
        FilterTagStrip.IsVisible = FilterTags.Children.Count != 0;
        if (FilterTagStrip.IsVisible)
            Dispatcher.UIThread.Post(UpdateFilterOverflow, DispatcherPriority.Loaded);
        else UpdateFilterOverflow();
        UpdateSearchCommands();
    }

    private void UpdateFilterSetsButtonHint()
    {
        string? name = journalConfig.AppliedFilterSetName;
        bool modified = name != null && journalConfig.FilterSets.TryGetValue(name, out var saved) &&
            !SameFilterSet(CurrentFilter(), saved);
        string action = name == null ? "Применить набор…" : $"Применить набор… · Набор: {name}" + (modified ? " · изменён" : "");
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

    private IPointer? filterTagPointer;
    private double filterTagPressX;
    private double filterTagPressOffset;

    private double FilterTagScrollRange => Math.Max(0, FilterTagStrip.Extent.Width - FilterTagStrip.Viewport.Width);

    private void StartFilterTagScrolling()
    {
        FilterTags.SizeChanged += (_, _) => UpdateFilterOverflow();
        HiddenFiltersButton.SizeChanged += (_, _) => UpdateFilterOverflow();
        FilterTagStrip.ScrollChanged += (_, _) =>
        {
            UpdateFilterOverflow();
            UpdateFilterTagFade();
        };
        FilterTagStrip.SizeChanged += (_, _) => UpdateFilterTagFade();
        FilterTagStrip.AddHandler(PointerWheelChangedEvent, ScrollFilterTags, RoutingStrategies.Tunnel);
        FilterTagStrip.AddHandler(PointerPressedEvent, BeginFilterTagDrag, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, MoveFilterTagDrag, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, EndFilterTagDrag, RoutingStrategies.Tunnel);
        FilterTagStrip.PointerCaptureLost += (_, e) =>
        {
            if (e.Source == FilterTagStrip && filterTagPointer == e.Pointer) filterTagPointer = null;
        };
        Deactivated += (_, _) =>
        {
            var pointer = filterTagPointer;
            filterTagPointer = null;
            if (pointer?.Captured == FilterTagStrip) pointer.Capture(null);
        };
    }

    private void UpdateFilterTagFade()
    {
        double width = FilterTagStrip.Viewport.Width;
        double offset = FilterTagStrip.Offset.X;
        bool fadeLeft = offset > 0.5;
        bool fadeRight = FilterTagScrollRange - offset > 0.5;
        if (width <= 0 || (!fadeLeft && !fadeRight))
        {
            FilterTagStrip.OpacityMask = null;
            return;
        }

        double edge = Math.Min(6 / width, 0.5);
        Color left = fadeLeft ? Colors.Transparent : Colors.White;
        Color right = fadeRight ? Colors.Transparent : Colors.White;
        if (FilterTagStrip.OpacityMask is LinearGradientBrush current &&
            current.GradientStops[0].Color == left && current.GradientStops[1].Offset == edge &&
            current.GradientStops[^1].Color == right) return;

        FilterTagStrip.OpacityMask = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft,
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops =
            [
                new(left, 0),
                new(Colors.White, edge),
                new(Colors.White, 1 - edge),
                new(right, 1)
            ]
        };
    }

    private void BeginFilterTagDrag(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse ||
            e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            FilterTagScrollRange <= 0) return;

        filterTagPointer = e.Pointer;
        filterTagPressX = e.GetPosition(this).X;
        filterTagPressOffset = FilterTagStrip.Offset.X;
    }

    private void MoveFilterTagDrag(object? sender, PointerEventArgs e)
    {
        if (filterTagPointer != e.Pointer) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            filterTagPointer = null;
            if (e.Pointer.Captured == FilterTagStrip) e.Pointer.Capture(null);
            return;
        }

        double delta = e.GetPosition(this).X - filterTagPressX;
        if (e.Pointer.Captured != FilterTagStrip)
        {
            if (Math.Abs(delta) < 4) return;
            e.Pointer.Capture(FilterTagStrip);
        }
        SetFilterTagOffset(filterTagPressOffset - delta);
        e.Handled = true;
    }

    private void EndFilterTagDrag(object? sender, PointerReleasedEventArgs e)
    {
        if (filterTagPointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
        filterTagPointer = null;
        if (e.Pointer.Captured != FilterTagStrip) return;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void SetFilterTagOffset(double offset) =>
        FilterTagStrip.Offset = new Vector(Math.Clamp(offset, 0, FilterTagScrollRange), 0);

    private void ScrollFilterTags(object? sender, PointerWheelEventArgs e)
    {
        double delta = e.Delta.X != 0 ? e.Delta.X : e.Delta.Y;
        if (delta == 0 || FilterTagScrollRange <= 0) return;

        const double wheelStep = 50;
        SetFilterTagOffset(FilterTagStrip.Offset.X - delta * wheelStep);
        e.Handled = true;
    }

    private void AddFilterTag(string caption, bool enabled, string hint, Action remove, Action toggle,
        (int Group, int Row)? condition = null)
    {
        const double actionWidth = 22;
        TextBlock Caption(double maxWidth)
        {
            var label = new TextBlock { Text = caption, MaxWidth = maxWidth,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextDecorations = enabled ? null : pausedFilterStrikethrough };
            label.Bind(TextBlock.FontSizeProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SecondaryFontSize"));
            ToolTip.SetTip(label, hint);
            return label;
        }
        var text = Caption(140);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(-4, 0),
            VerticalAlignment = VerticalAlignment.Center, Classes = { "filterTagActions" } };
        var chip = new Border { Child = new Grid { Children = { text, actions } }, Classes = { "appliedFilter" } };
        chip.Classes.Set("active", enabled);
        void Edit() => OpenFilterEditor(CurrentFilter(), condition, condition == null ? caption : null);
        chip.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual source && source.GetSelfAndVisualAncestors().OfType<Button>().Any()) return;
            e.Handled = true;
            Edit();
        };
        AutomationProperties.SetName(chip, $"{caption} · {hint}" + (enabled ? "" : " · на паузе"));
        actions.Bind(StackPanel.BackgroundProperty, chip.GetObservable(Border.BackgroundProperty));
        actions.Children.Add(TagAction(enabled ? "Eye" : "EyeOff",
            enabled ? "Приостановить условие" : "Возобновить", toggle, toggles: true));
        // Even a short chip needs a double-click target between the two hover actions.
        double targetWidth = condition == null ? 21 : 32;
        var middle = Caption(targetWidth);
        middle.MinWidth = targetWidth;
        middle.TextAlignment = TextAlignment.Center;
        // Fit the hover layer into the idle label instead of reserving two icon widths per tag.
        text.SizeChanged += (_, e) => middle.MaxWidth = Math.Max(targetWidth,
            e.NewSize.Width - actions.Margin.Left - actions.Margin.Right - 2 * actionWidth);
        actions.Children.Add(middle);
        actions.Children.Add(TagAction("Close", "Убрать условие", remove, toggles: false));
        filterTagEntries.Add(new(chip, caption, hint, enabled, toggle, remove, Edit));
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
                    neighbourActions.Children[toggles ? 0 : 2] is Button actionButton)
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
            button.Width = button.MinWidth = actionWidth;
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
        var groups = filterGroups.Select((item, index) => index == groupIndex ? group with { Conditions = updated } : item).ToArray();
        if (!remove && updated[conditionIndex].HasInvalidDuration)
        {
            OpenFilterEditor(CurrentFilter() with { Groups = groups }, (groupIndex, conditionIndex));
            return;
        }
        filterGroups = remove && updated.Length == 0 && string.IsNullOrWhiteSpace(group.Name)
            ? groups.Where((_, index) => index != groupIndex).ToArray() : groups;
        FinishFilterChange();
    }

    private void UpdateSearchCommands()
    {
        if (ClearUrlSearchButton == null || ClearFiltersButton == null) return;
        ClearUrlSearchButton.IsVisible = !string.IsNullOrEmpty(UrlSearch.Text);
        ClearFiltersButton.IsEnabled = viewedReproductionStep == null && HasJournalConditions;
        UpdateUrlSearchLayout();
    }

    private void UpdateUrlSearchLayout()
    {
        if (CompactSearchButton == null || UrlHistoryButton == null) return;

        bool compact = IsJournalToolbarCompact;
        bool showField = !compact || !string.IsNullOrEmpty(UrlSearch.Text) || UrlSearch.IsKeyboardFocusWithin ||
            FlyoutBase.GetAttachedFlyout(UrlHistoryButton)?.IsOpen == true;
        UrlSearch.Width = JournalToolbar.Bounds.Width switch
        {
            _ when compact => 120,
            _ when CurrentToolbarSettings.SeparateRow => 270,
            > 0 and < 1080 => 160,
            >= 1080 and < 1220 => 190,
            _ => 270
        };
        UrlSearch.Watermark = UrlSearch.Width < 270 ? "Поиск" : "Поиск по URL, методу, статусу…";
        UrlSearchIcon.IsVisible = !compact;
        ClearUrlSearchButton.Classes.Set("compactSearchAction", compact);
        UrlHistoryButton.Classes.Set("compactSearchAction", compact);
        UrlSearch.IsVisible = showField;
        CompactSearchButton.IsVisible = !showField;
    }

    private void FocusUrlSearch(object? sender, RoutedEventArgs e)
    {
        UrlSearch.IsVisible = true;
        UrlSearch.Focus();
        UpdateUrlSearchLayout();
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
        menu.Closed += (_, _) => UpdateUrlSearchLayout();
        FlyoutBase.SetAttachedFlyout(UrlHistoryButton, menu);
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
