using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System.Globalization;
using System.Text.Json;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;
using static TraceDesk.Avalonia.JournalFilters;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private const int DefaultRepeatDepthMinutes = 60;
    private sealed record JournalColumn(string Title, bool Visible, double Width);
    private sealed record JournalColumnDraft(DataGridColumn Column, CheckBox Visible, TextBox Width);
    private sealed record JournalConfiguration
    {
        public JournalToolbarSettings Toolbar { get; init; } = new();
        public JournalFilterSet Filter { get; init; } = new(0, 0, []);
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? AppliedFilterSetName { get; init; }
        public Dictionary<string, JournalFilterSet> FilterSets { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public string[] UrlHistory { get; init; } = [];
        public Dictionary<string, string> DeviceNames { get; init; } = [];
        public string[] PinnedHosts { get; init; } = [];
        public bool ShowHostCounts { get; init; } = true;
        public JournalPresentation Presentation { get; init; }
        public bool FeedInspectorOnRight { get; init; } = true;
        public bool TimelineInspectorOnRight { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool ShowRepeatIntervals { get; init; }
        public int RepeatDepthMinutes { get; init; } = DefaultRepeatDepthMinutes;
        public Dictionary<string, bool> RequestInspectorTabs { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, bool> ResponseInspectorTabs { get; init; } = new(StringComparer.Ordinal);
        public string[] IncludeHosts { get; init; } = [];
        public string[] ExcludeHosts { get; init; } = [];
        public bool IncludeHostsEnabled { get; init; } = true;
        public bool ExcludeHostsEnabled { get; init; } = true;
        public Dictionary<string, string> LocalAliases { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> GlobalAliases { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> EndpointColors { get; init; } = new(StringComparer.Ordinal);
        public AliasRule[] AliasRules { get; init; } = [];
        public JournalColorSettings RowColors { get; init; } = new();
        public Dictionary<string, string> Shortcuts { get; init; } = new(StringComparer.Ordinal);
        public JournalColumn[] Columns { get; init; } = [];
        public JournalDurationPalette.Settings Duration { get; init; } = JournalDurationPalette.Defaults;
        public AppearanceSettings Appearance { get; init; } = new();
        public bool TourSeen { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool ApiHintsEnabled { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool SoftComparisonHighlight { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool InspectComparisonJsonFields { get; init; }
    }
    private JournalConfiguration journalConfig = new();
    private readonly Dictionary<string, KeyGesture> gestures = [];
    private static readonly (string Key, string Label, string Default)[] ShortcutOptions =
    [
        ("wrap", "Перенос строк", "Alt+Z"), ("filters", "Фильтры журнала", OperatingSystem.IsMacOS() ? "Meta+Shift+F" : "Ctrl+Shift+F"),
        ("compare", "Добавить в сравнение", "D"), ("delete", "Удалить из журнала", "Delete"),
        ("comment", "Добавить комментарий", "C"), ("replay", "Изменить и повторить", "R"),
        ("alias", "Переименовать алиас", "F2"), ("previous", "Предыдущее отличие", "S"), ("next", "Следующее отличие", "J"),
        ("settings", "Открыть настройки", new KeyGesture(Key.OemComma,
            OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control).ToString())
    ];
    private string JournalConfigPath => Path.Combine(directory, "journal-ui.json");

    private void StartJournalConfiguration()
    {
        Run(() =>
        {
            if (File.Exists(JournalConfigPath))
                journalConfig = JsonSerializer.Deserialize<JournalConfiguration>(File.ReadAllText(JournalConfigPath)) ?? new();
        });
        if (journalConfig.Toolbar is null)
            journalConfig = journalConfig with { Toolbar = new() };
        if (journalConfig.RepeatDepthMinutes < 1)
            journalConfig = journalConfig with { RepeatDepthMinutes = DefaultRepeatDepthMinutes };
        ComparisonOptions = ComparisonOptions with
        {
            SoftHighlight = journalConfig.SoftComparisonHighlight,
            InspectJsonFields = journalConfig.InspectComparisonJsonFields
        };
        ApplyJournalAppearance();
        RequestInspector.ConfigureTabVisibility(journalConfig.RequestInspectorTabs, tabs =>
        {
            journalConfig = journalConfig with { RequestInspectorTabs = tabs };
            SaveJournalConfiguration();
        });
        ResponseInspector.ConfigureTabVisibility(journalConfig.ResponseInspectorTabs, tabs =>
        {
            journalConfig = journalConfig with { ResponseInspectorTabs = tabs };
            SaveJournalConfiguration();
        });
        UpdateHostCountVisibility();
        ApplyFilterSet(journalConfig.Filter, journalConfig.AppliedFilterSetName);
        SetJournalHostPolicy();
        ApplyColumns();
        Journal.SizeChanged += (_, _) => FitPresentation();
        Journal.PropertyChanged += (_, e) =>
        {
            if (e.Property == FontSizeProperty) FitPresentation();
        };
        SetJournalMode(journalConfig.Presentation, save: false);
        Journal.ColumnReordered += (_, _) =>
        {
            if (presentationColumn != null) return;
            journalConfig = journalConfig with { Columns = Journal.Columns.OrderBy(column => column.DisplayIndex)
                .Select(column => new JournalColumn(column.Header?.ToString() ?? "", column.IsVisible,
                    column.Width.IsStar ? 0 : column.Width.Value)).ToArray() };
            SaveJournalConfiguration();
        };
        ApplyShortcuts();
        Run(() => JournalFormat.DurationPalette = new(journalConfig.Duration));
        urlDebounce.Tick += (_, _) => { urlDebounce.Stop(); ApplyFilters(); };
        UrlSearch.LostFocus += (_, _) => RememberUrl();
        UrlSearch.KeyDown += (_, e) => { if (e.Key == Key.Enter) { RememberUrl(); urlDebounce.Stop(); ApplyFilters(); } };
        AddHandler(KeyDownEvent, WindowShortcuts, RoutingStrategies.Tunnel);
        Opened += (_, _) => { if (productionProfile && !journalConfig.TourSeen) OpenTour(null, new RoutedEventArgs()); };
    }

    private void SaveJournalConfiguration() => Run(() => WriteJournalConfiguration(journalConfig));

    private void WriteJournalConfiguration(JournalConfiguration configuration)
    {
        if (journalPane != null && primaryJournalState is { } primary)
            configuration = configuration with { Filter = primary.Filter, AppliedFilterSetName = primary.SetName };
        string temp = JournalConfigPath + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(configuration));
            File.Move(temp, JournalConfigPath, true);
        }
        finally { File.Delete(temp); }
    }

    private void ApplyShortcuts()
    {
        gestures.Clear();
        foreach (var (key, _, fallback) in ShortcutOptions)
        {
            var value = journalConfig.Shortcuts.GetValueOrDefault(key, fallback);
            if (key == "settings" && string.IsNullOrEmpty(value)) continue;
            try { gestures[key] = KeyGesture.Parse(value); }
            catch (Exception ex) when (ex is ArgumentException or FormatException) { gestures[key] = KeyGesture.Parse(fallback); }
        }
        // Existing profiles may already use the new default for another action.
        if (gestures.TryGetValue("settings", out var settingsGesture) &&
            gestures.Any(pair => pair.Key != "settings" && pair.Value.Equals(settingsGesture)))
            gestures.Remove("settings");
        SettingsMenu.InputGesture = gestures.GetValueOrDefault("settings");
        WrapMenu.InputGesture = WrapShortcut;
    }

    internal bool Shortcut(KeyEventArgs e, string key) => gestures.TryGetValue(key, out var gesture) && gesture.Matches(e);
    internal KeyGesture WrapShortcut => gestures["wrap"];

    private void WindowShortcuts(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        bool commandKey = e.KeyModifiers != KeyModifiers.None ||
            (activeWorkspace == null && e.Source is not TextBox &&
             !RequestInspector.IsKeyboardFocusWithin && !ResponseInspector.IsKeyboardFocusWithin);
        if (e.Key == Key.F1 && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            ShowFullHelp(null, new RoutedEventArgs());
        }
        else if (commandKey && Shortcut(e, "settings"))
        {
            e.Handled = true;
            OpenSettings(null, new RoutedEventArgs());
        }
        else if (activeWorkspace == null && commandKey && (Shortcut(e, "filters") || Shortcut(e, "wrap")))
        {
            e.Handled = true;
            if (Shortcut(e, "filters")) EditAdvancedFilters(null, new RoutedEventArgs());
            else ToggleWrap(null, new RoutedEventArgs());
        }
        else if (activeWorkspace == null && e.Key is Key.F or Key.K &&
            e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) &&
            !RequestInspector.IsKeyboardFocusWithin && !ResponseInspector.IsKeyboardFocusWithin)
        {
            FocusUrlSearch(null, e);
            UrlSearch.SelectAll();
            e.Handled = true;
        }
    }

    private SettingsSection CreateShortcutsSettingsSection(Action changed)
    {
        var drafts = ShortcutOptions.Select(option =>
        {
            var original = option.Key == "settings" && !gestures.ContainsKey(option.Key)
                ? "" : journalConfig.Shortcuts.GetValueOrDefault(option.Key, option.Default);
            return (option.Key, option.Label, option.Default, Original: original, Recorder: new ShortcutRecorder(option.Label, original));
        }).ToArray();
        var pane = new StackPanel { Spacing = 8 };
        pane.Children.Add(Note("Выберите команду и нажмите новое сочетание. Esc отменяет ввод."));
        var error = Note();
        error.IsVisible = false;
        foreach (var item in drafts)
        {
            var row = new Grid { ColumnDefinitions = new("3*,2*"), ColumnSpacing = 10 };
            Add(row, new TextBlock { Text = item.Label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }, 0);
            Add(row, item.Recorder, 0, 1);
            pane.Children.Add(row);
            item.Recorder.GestureChanged += () =>
            {
                error.IsVisible = false;
                changed();
            };
        }
        pane.Children.Add(error);
        pane.Children.Add(Button("По умолчанию", () => { foreach (var item in drafts) item.Recorder.SetGesture(item.Default); }));

        bool Validate()
        {
            var used = new HashSet<(Key, KeyModifiers)>();
            foreach (var item in drafts)
            {
                if (item.Key == "settings" && item.Recorder.Gesture.Length == 0) continue;
                try
                {
                    var gesture = KeyGesture.Parse(item.Recorder.Gesture);
                    if (gesture.Key == Key.None || !used.Add((gesture.Key, gesture.KeyModifiers)) ||
                        (gesture.KeyModifiers == KeyModifiers.None && gesture.Key is Key.F1 or Key.F3) ||
                        ((gesture.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta) &&
                            gesture.Key is Key.C or Key.F or Key.A or Key.V or Key.X or Key.Z or Key.Y or Key.S))
                        throw new FormatException($"Сочетание для «{item.Label}» уже занято.");
                }
                catch (Exception ex) when (ex is FormatException or ArgumentException)
                {
                    Message(error, ex.Message, "Error");
                    error.IsVisible = true;
                    Dispatcher.UIThread.Post(() => item.Recorder.Focus());
                    return false;
                }
            }
            return true;
        }

        void Save()
        {
            var next = journalConfig with { Shortcuts = drafts.ToDictionary(d => d.Key, d => d.Recorder.Gesture) };
            WriteJournalConfiguration(next);
            journalConfig = next;
            ApplyShortcuts();
        }
        return new(pane, () => drafts.Any(d => d.Recorder.Gesture != d.Original),
            Validate, Save, drafts[0].Recorder);
    }

    private void ApplyColumns()
    {
        int position = 0;
        var byHeader = Journal.Columns.ToDictionary(column => column.Header?.ToString() ?? "");
        foreach (var config in journalConfig.Columns)
        {
            if (!byHeader.Remove(config.Title, out var column)) continue;
            column.IsVisible = config.Visible;
            column.DisplayIndex = position++;
            column.Width = config.Width > 0 ? new DataGridLength(config.Width) : new DataGridLength(1, DataGridLengthUnitType.Star);
        }
        ApplyRepeatIntervalVisibility();
    }

    private async void EditJournalColumns(object? sender, RoutedEventArgs e)
    {
        const string layout = "28,*,94";
        var scrollbarSpace = new Thickness(0, 0, 12, 0);
        var rows = new StackPanel { Spacing = 2, Margin = scrollbarSpace };
        var scroll = new ScrollViewer
        {
            Content = rows, MaxHeight = 438, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Action? orderChanged = null;
        var attachHandle = EnableJournalColumnDrag(rows, scroll, () => orderChanged?.Invoke());
        foreach (var column in Journal.Columns.Where(column => column != presentationColumn).OrderBy(column => column.DisplayIndex))
        {
            string title = Equals(column.Header, "◷") ? "Длительность" : column.Header?.ToString() ?? "";
            var enabled = new CheckBox { Content = title, IsChecked = column.IsVisible || visibleTableColumns.Contains(column), VerticalAlignment = VerticalAlignment.Center };
            var width = Input(column.Width.IsStar ? "" : column.Width.Value.ToString("0.##", CultureInfo.CurrentCulture), $"Ширина столбца «{title}» в пикселях");
            width.Watermark = "Авто";
            width.Classes.Add("columnWidth");
            ToolTip.SetTip(width, "Пустое поле — использовать свободное место в журнале");
            Grid.SetColumn(width, 2);
            Grid.SetColumn(enabled, 1);
            var before = new Border { Classes = { "columnDropBefore" }, IsHitTestVisible = false };
            var after = new Border { Classes = { "columnDropAfter" }, IsHitTestVisible = false };
            Grid.SetColumnSpan(before, 3);
            Grid.SetColumnSpan(after, 3);
            var handle = new Border
            {
                Classes = { "columnDragHandle" }, Focusable = true,
                Child = new IconGlyph { Kind = "DragHandle", Width = 17, Height = 18 }
            };
            const string dragHelp = "Перетащить мышью или переместить клавишами ↑ и ↓";
            ToolTip.SetTip(handle, dragHelp);
            AutomationProperties.SetName(handle, $"Порядок столбца «{title}»");
            AutomationProperties.SetHelpText(handle, dragHelp);
            var row = new Grid
            {
                Classes = { "columnSettingsRow" },
                Tag = new JournalColumnDraft(column, enabled, width),
                ColumnDefinitions = new ColumnDefinitions(layout),
                Children = { handle, enabled, width, before, after }
            };
            rows.Children.Add(row);
            attachHandle(row, handle);
        }

        var headings = new Grid { ColumnDefinitions = new ColumnDefinitions(layout), Margin = scrollbarSpace };
        var columnHeader = Label("Столбец");
        var widthHeader = Label("Ширина, px");
        Grid.SetColumn(columnHeader, 1);
        Grid.SetColumn(widthHeader, 2);
        headings.Children.Add(columnHeader);
        headings.Children.Add(widthHeader);
        var error = Note();
        error.IsVisible = false;
        var pane = new StackPanel
        {
            Width = 372, Spacing = 8, Children =
            {
                Note("Перетащите столбец за ручку слева. Пустое поле ширины означает «Авто» — столбец занимает свободное место."),
                headings, scroll, error
            }
        };
        var columns = new List<JournalColumn>();
        if (!await Dialog("Столбцы журнала", pane, "Сохранить", validate: ReadColumns, draft: () =>
            JsonSerializer.Serialize(rows.Children.OfType<Grid>().Select(row =>
            {
                var draft = (JournalColumnDraft)row.Tag!;
                return new { draft.Column.Header, draft.Visible.IsChecked, Width = draft.Width.Text?.Trim() ?? "" };
            })), watch: refresh => orderChanged = refresh)) return;
        if (presentationColumn != null) SetJournalMode(JournalPresentation.Table);
        journalConfig = journalConfig with { Columns = columns.ToArray() };
        ApplyColumns();
        SaveJournalConfiguration();

        bool ReadColumns()
        {
            columns.Clear();
            error.IsVisible = false;
            foreach (var row in rows.Children.OfType<Grid>())
            {
                var draft = (JournalColumnDraft)row.Tag!;
                string text = (draft.Width.Text ?? "").Trim();
                decimal width = 0;
                double limit = draft.Column.Width.IsStar ? 1800 : Math.Max(1800, Math.Ceiling(draft.Column.Width.Value));
                if (text.Length != 0 && (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out width)
                    || width < 0 || (double)width > limit))
                {
                    Message(error, $"Укажите ширину столбца «{draft.Visible.Content}» до {limit:0} px или оставьте поле пустым.", "Error");
                    error.IsVisible = true;
                    draft.Width.Focus();
                    return false;
                }
                columns.Add(new JournalColumn(draft.Column.Header?.ToString() ?? "", draft.Visible.IsChecked == true, (double)width));
            }
            if (columns.Any(column => column.Visible)) return true;
            Message(error, "Оставьте видимым хотя бы один столбец.", "Error");
            error.IsVisible = true;
            return false;
        }
    }

    private static Action<Grid, Border> EnableJournalColumnDrag(StackPanel rows, ScrollViewer scroll, Action changed)
    {
        Grid? moving = null;
        Grid? target = null;
        bool insertAfter = false;
        Point start = default;
        Point position = default;
        var autoScroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        autoScroll.Tick += (_, _) =>
        {
            double step = position.Y < 24 ? -12 : position.Y > scroll.Viewport.Height - 24 ? 12 : 0;
            if (step == 0) return;
            double offset = Math.Clamp(scroll.Offset.Y + step, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
            if (offset == scroll.Offset.Y) return;
            scroll.Offset = new Vector(scroll.Offset.X, offset);
            ShowTarget();
        };

        void ClearTarget()
        {
            target?.Classes.Remove("insertBefore");
            target?.Classes.Remove("insertAfter");
            target = null;
        }

        void ShowTarget()
        {
            ClearTarget();
            if (moving == null || position.X < 0 || position.X > scroll.Bounds.Width ||
                position.Y < 0 || position.Y > scroll.Bounds.Height) return;
            double y = position.Y + scroll.Offset.Y;
            target = rows.Children.OfType<Grid>().FirstOrDefault(row => y < row.Bounds.Bottom)
                ?? rows.Children.OfType<Grid>().LastOrDefault();
            if (target == null || target == moving) return;
            insertAfter = y >= target.Bounds.Y + target.Bounds.Height / 2;
            target.Classes.Add(insertAfter ? "insertAfter" : "insertBefore");
        }

        void Reset()
        {
            autoScroll.Stop();
            moving?.Classes.Remove("dragging");
            moving = null;
            ClearTarget();
        }

        void Move(Grid row, int from, int to)
        {
            if (from == to || to < 0 || to >= rows.Children.Count) return;
            rows.Children.RemoveAt(from);
            rows.Children.Insert(to, row);
            changed();
        }

        rows.PointerMoved += (_, e) =>
        {
            if (moving == null) return;
            position = e.GetPosition(scroll);
            if (!autoScroll.IsEnabled && Math.Abs(position.Y - start.Y) < 4) return;
            moving.Classes.Add("dragging");
            autoScroll.Start();
            ShowTarget();
        };
        rows.PointerReleased += (_, e) =>
        {
            if (moving is not { } row) return;
            if (autoScroll.IsEnabled)
            {
                position = e.GetPosition(scroll);
                ShowTarget();
                if (target is { } destination && destination != row)
                {
                    int from = rows.Children.IndexOf(row);
                    int to = rows.Children.IndexOf(destination) + (insertAfter ? 1 : 0);
                    Move(row, from, from < to ? to - 1 : to);
                }
            }
            Reset();
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        rows.PointerCaptureLost += (_, _) => Reset();
        rows.DetachedFromVisualTree += (_, _) => Reset();
        return (row, handle) =>
        {
            handle.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
                handle.Focus();
                start = position = e.GetPosition(scroll);
                moving = row;
                e.Pointer.Capture(rows);
                e.Handled = true;
            };
            handle.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Up or Key.Down)) return;
                int index = rows.Children.IndexOf(row);
                Move(row, index, index + (e.Key == Key.Up ? -1 : 1));
                handle.Focus();
                handle.BringIntoView();
                e.Handled = true;
            };
        };
    }

    private async void EditDurationSettings(object? sender, RoutedEventArgs e)
    {
        var editor = new DurationPaletteEditor(journalConfig.Duration);
        JournalDurationPalette.Settings? settings = null;
        if (!await Dialog("Цвета в столбце «Длительность»", editor, "Сохранить", validate: () => (settings = editor.Read()) != null,
            draft: editor.Draft)
            || settings == null) return;
        JournalFormat.DurationPalette = new(settings);
        journalConfig = journalConfig with { Duration = settings };
        SaveJournalConfiguration();
        ApplyFilters();
        comparisonPage?.UpdatePalette(refreshCandidates: true);
    }

    private void ApplyJournalAppearance()
    {
        var appearance = journalConfig.Appearance;
        if (global::Avalonia.Application.Current is App app) app.ApplyAppearance(appearance);
        CompactModeMenu.Header = appearance.Compact ? "Выключить компактный режим" : "Включить компактный режим";
        IconGlyph.SetMenuIcon(CompactModeMenu, appearance.Compact ? "RoomyRows" : "CompactRows");
    }

    private void ToggleCompactMode(object? sender, RoutedEventArgs e)
    {
        var appearance = journalConfig.Appearance;
        journalConfig = journalConfig with { Appearance = appearance with { Compact = !appearance.Compact } };
        ApplyJournalAppearance();
        SaveJournalConfiguration();
    }

    private async void EditAppearance(object? sender, RoutedEventArgs e)
    {
        var current = journalConfig.Appearance;
        var font = Choices(AppearanceSettings.Fonts(code: false), current.Font, "Шрифт интерфейса");
        var codeFont = Choices(AppearanceSettings.Fonts(code: true), current.CodeFont, "Шрифт текста запросов");
        var sizes = AppearanceSettings.FontSizes;
        var scales = AppearanceSettings.Scales;
        var size = Choices(sizes.Select(value => value.ToString()).ToArray(), current.FontSize.ToString(), "Размер шрифта");
        var scale = Choices(scales.Select(value => $"{value} %").ToArray(), $"{current.Scale} %", "Масштаб интерфейса");
        var missingFont = Note();
        void UpdateFontNote()
        {
            var missing = new[] { font.SelectedItem, codeFont.SelectedItem }.OfType<string>()
                .Where(name => name != AppearanceSettings.SystemFont && !AppearanceSettings.IsInstalled(name)).Distinct().ToArray();
            missingFont.IsVisible = missing.Length > 0;
            missingFont.Text = $"Установите {string.Join(", ", missing)} в системе. Пока используется шрифт по умолчанию.";
        }
        font.SelectionChanged += (_, _) => UpdateFontNote();
        codeFont.SelectionChanged += (_, _) => UpdateFontNote();
        UpdateFontNote();
        var panel = new StackPanel
        {
            Width = 330, Spacing = 9,
            Children = { Field("Шрифт интерфейса", font), Field("Шрифт текста запросов", codeFont), missingFont,
                Field("Размер шрифта", size), Field("Масштаб интерфейса", scale) }
        };
        if (!await Dialog("Шрифт и масштаб", panel, "Применить", draft: () =>
            (font.SelectedIndex, codeFont.SelectedIndex, size.SelectedIndex, scale.SelectedIndex))) return;
        var appearance = current with
        {
            Font = (string)font.SelectedItem!, CodeFont = (string)codeFont.SelectedItem!,
            FontSize = sizes[size.SelectedIndex], Scale = scales[scale.SelectedIndex]
        };
        journalConfig = journalConfig with { Appearance = appearance };
        SaveJournalConfiguration();
        ApplyJournalAppearance();
    }

    private sealed record NetworkProxyChoice(string? Address, string Label)
    {
        public override string ToString() => Address == null ? Label : $"{Label} · {Address}";
    }

    private enum SettingsPage { Connection, Journal, Storage, Https, Shortcuts, Mcp }

    private async void OpenSettings(object? sender, RoutedEventArgs e) => await ShowSettingsWindow(lastSettingsPage);
    private async void EditJournalSettings(object? sender, RoutedEventArgs e) => await ShowSettingsWindow(SettingsPage.Journal);
}
