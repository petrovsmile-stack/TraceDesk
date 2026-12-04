using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using System.Text.Json;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private sealed record JournalColumn(string Title, bool Visible, double Width);
    private sealed record JournalConfiguration
    {
        public JournalFilterSet Filter { get; init; } = new(0, 0, []);
        public Dictionary<string, JournalFilterSet> FilterSets { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public string[] UrlHistory { get; init; } = [];
        public string[] PinnedHosts { get; init; } = [];
        public string[] IncludeHosts { get; init; } = [];
        public string[] ExcludeHosts { get; init; } = [];
        public Dictionary<string, string> LocalAliases { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> GlobalAliases { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> EndpointColors { get; init; } = new(StringComparer.Ordinal);
        public AliasRule[] AliasRules { get; init; } = [];
        public Dictionary<string, string> Shortcuts { get; init; } = new(StringComparer.Ordinal);
        public JournalColumn[] Columns { get; init; } = [];
        public JournalDurationPalette.Settings Duration { get; init; } = JournalDurationPalette.Defaults;
        public AppearanceSettings Appearance { get; init; } = new();
        public bool TourSeen { get; init; }
    }
    private JournalConfiguration journalConfig = new();
    private readonly Dictionary<string, KeyGesture> gestures = [];
    private static readonly (string Key, string Label, string Default)[] ShortcutOptions =
    [
        ("wrap", "Перенос строк", "Alt+Z"), ("filters", "Фильтры журнала", OperatingSystem.IsMacOS() ? "Meta+Shift+F" : "Ctrl+Shift+F"),
        ("compare", "Добавить в сравнение", "D"), ("delete", "Удалить из журнала", "Delete"),
        ("comment", "Добавить комментарий", "C"), ("replay", "Изменить и повторить", "R"),
        ("alias", "Переименовать алиас", "F2"), ("previous", "Предыдущее отличие", "S"), ("next", "Следующее отличие", "J")
    ];
    private string JournalConfigPath => Path.Combine(directory, "journal-ui.json");

    private void StartJournalConfiguration()
    {
        Run(() =>
        {
            if (File.Exists(JournalConfigPath))
                journalConfig = JsonSerializer.Deserialize<JournalConfiguration>(File.ReadAllText(JournalConfigPath)) ?? new();
        });
        if (global::Avalonia.Application.Current is App app) app.ApplyAppearance(journalConfig.Appearance);
        ApplyFilterSet(journalConfig.Filter);
        SetJournalHostPolicy();
        ApplyColumns();
        Journal.ColumnReordered += (_, _) =>
        {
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

    private void SaveJournalConfiguration() => Run(() =>
    {
        string temp = JournalConfigPath + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(journalConfig));
            File.Move(temp, JournalConfigPath, true);
        }
        finally { File.Delete(temp); }
    });

    private void ApplyShortcuts()
    {
        foreach (var (key, _, fallback) in ShortcutOptions)
        {
            var value = journalConfig.Shortcuts.GetValueOrDefault(key, fallback);
            try { gestures[key] = KeyGesture.Parse(value); }
            catch (Exception ex) when (ex is ArgumentException or FormatException) { gestures[key] = KeyGesture.Parse(fallback); }
        }
    }

    internal bool Shortcut(KeyEventArgs e, string key) => gestures.TryGetValue(key, out var gesture) && gesture.Matches(e);

    private void WindowShortcuts(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        if (e.Key == Key.F1 && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            ShowFullHelp(null, new RoutedEventArgs());
        }
        else if (activeWorkspace == null && (Shortcut(e, "filters") || Shortcut(e, "wrap")) &&
            (e.KeyModifiers != KeyModifiers.None ||
                e.Source is not TextBox && !RequestInspector.IsKeyboardFocusWithin && !ResponseInspector.IsKeyboardFocusWithin))
        {
            e.Handled = true;
            if (Shortcut(e, "filters")) EditAdvancedFilters(null, new RoutedEventArgs());
            else ToggleWrap(null, new RoutedEventArgs());
        }
        else if (activeWorkspace == null && e.Key == Key.F &&
            e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) &&
            !RequestInspector.IsKeyboardFocusWithin && !ResponseInspector.IsKeyboardFocusWithin)
        {
            UrlSearch.Focus();
            UrlSearch.SelectAll();
            e.Handled = true;
        }
    }

    private async void EditShortcuts(object? sender, RoutedEventArgs e)
    {
        var drafts = ShortcutOptions.Select(option => (option.Key, option.Label, option.Default,
            Input(journalConfig.Shortcuts.GetValueOrDefault(option.Key, option.Default)))).ToArray();
        var note = Note("Укажите клавишу или сочетание, например R, F2, Ctrl+Shift+F или Meta+R.");
        var pane = new StackPanel { Width = 420, Spacing = 5, Children = { note } };
        foreach (var item in drafts) pane.Children.Add(Field(item.Label, item.Item4));
        pane.Children.Add(Button("По умолчанию", () => { foreach (var item in drafts) item.Item4.Text = item.Default; }));
        var next = new Dictionary<string, string>();
        if (!await Dialog("Горячие клавиши", pane, "Сохранить", validate: () =>
        {
            try
            {
                next.Clear();
                var used = new HashSet<(Key, KeyModifiers)>();
                foreach (var item in drafts)
                {
                    var value = (item.Item4.Text ?? "").Trim();
                    var gesture = KeyGesture.Parse(value);
                    if (gesture.Key == Key.None || !used.Add((gesture.Key, gesture.KeyModifiers)) ||
                        (gesture.KeyModifiers == KeyModifiers.None && gesture.Key is Key.F1 or Key.F3) ||
                        ((gesture.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta) &&
                            gesture.Key is Key.C or Key.F or Key.A or Key.V or Key.X or Key.Z or Key.Y or Key.S))
                        throw new FormatException($"Сочетание для «{item.Label}» уже занято.");
                    next.Add(item.Key, value);
                }
                return true;
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            { Message(note, ex.Message, "Error"); return false; }
        })) return;
        journalConfig = journalConfig with { Shortcuts = next };
        SaveJournalConfiguration();
        ApplyShortcuts();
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
    }

    private async void EditJournalColumns(object? sender, RoutedEventArgs e)
    {
        var rows = new StackPanel { Spacing = 4 };
        foreach (var column in Journal.Columns.OrderBy(column => column.DisplayIndex))
        {
            var enabled = new CheckBox { Content = Equals(column.Header, "◷") ? "Длительность" : column.Header,
                IsChecked = column.IsVisible, Width = 210, Tag = column };
            var width = new NumericUpDown { Minimum = 0, Maximum = 1800, Value = column.Width.IsStar ? 0 : (decimal)column.Width.Value,
                FormatString = "0", Width = 130 };
            var row = Row(enabled, width);
            void Move(int offset)
            {
                int index = rows.Children.IndexOf(row);
                int target = index + offset;
                if (target < 0 || target >= rows.Children.Count) return;
                rows.Children.RemoveAt(index); rows.Children.Insert(target, row);
            }
            row.Children.Add(Button("↑", () => Move(-1)));
            row.Children.Add(Button("↓", () => Move(1)));
            rows.Children.Add(row);
        }
        var pane = new StackPanel { Spacing = 6, Children = { Note("Выберите видимые столбцы, порядок и ширину. 0 — по ширине журнала."), rows } };
        if (!await Dialog("Столбцы журнала", pane, "Сохранить", validate: () =>
            rows.Children.OfType<StackPanel>().Any(row => ((CheckBox)row.Children[0]).IsChecked == true))) return;
        journalConfig = journalConfig with { Columns = rows.Children.OfType<StackPanel>().Select(row =>
        {
            var check = (CheckBox)row.Children[0];
            var column = (DataGridColumn)check.Tag!;
            var width = (double)(((NumericUpDown)row.Children[1]).Value ?? 0);
            return new JournalColumn(column.Header?.ToString() ?? "", check.IsChecked == true, width);
        }).ToArray() };
        ApplyColumns();
        SaveJournalConfiguration();
    }

    private async void EditDurationSettings(object? sender, RoutedEventArgs e)
    {
        var settings = journalConfig.Duration;
        var intervals = new HeaderEditor(settings.Intervals.Select(item => new Header(item.BelowMs.ToString(), item.Color)), "интервала");
        var overflow = Input(settings.Overflow);
        var timeout = Input(settings.Timeout);
        var message = Note("Введите границы в миллисекундах по возрастанию и цвета в формате #RRGGBB.");
        var pane = new StackPanel { Width = 460, Spacing = 6, Children =
        {
            message, new Border { Height = 245, Child = intervals },
            Field("Все остальные значения", overflow), Field("Таймаут 408 / 504", timeout),
            Button("По умолчанию", () =>
            {
                var defaults = JournalDurationPalette.Defaults;
                intervals.Reset(defaults.Intervals.Select(item => new Header(item.BelowMs.ToString(), item.Color)));
                overflow.Text = defaults.Overflow; timeout.Text = defaults.Timeout;
            })
        }};
        if (!await Dialog("Цвета длительности", pane, "Сохранить", validate: () =>
        {
            try
            {
                settings = new(intervals.Read().Select(row => new JournalDurationPalette.Interval(long.Parse(row.Name), row.Value.Trim())).ToArray(),
                    overflow.Text?.Trim() ?? "", timeout.Text?.Trim() ?? "");
                JournalFormat.DurationPalette = new(settings);
                return true;
            }
            catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
            { Message(message, ex.Message, "Error"); return false; }
        })) return;
        journalConfig = journalConfig with { Duration = settings };
        SaveJournalConfiguration();
        ApplyFilters();
        comparisonPage?.UpdatePalette(refreshCandidates: true);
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
        var panel = new StackPanel
        {
            Width = 330, Spacing = 9,
            Children = { Field("Шрифт интерфейса", font), Field("Шрифт текста запросов", codeFont),
                Field("Размер шрифта", size), Field("Масштаб интерфейса", scale) }
        };
        if (!await Dialog("Шрифт и масштаб", panel, "Применить")) return;
        var appearance = new AppearanceSettings((string)font.SelectedItem!, (string)codeFont.SelectedItem!,
            sizes[size.SelectedIndex], scales[scale.SelectedIndex]);
        journalConfig = journalConfig with { Appearance = appearance };
        SaveJournalConfiguration();
        if (global::Avalonia.Application.Current is App app) app.ApplyAppearance(appearance);
    }

    private async void EditGeneralSettings(object? sender, RoutedEventArgs e)
    {
        var port = Number(settings.Port, 65535);
        var limits = session.JournalLimits;
        var requests = Number(limits.Requests, int.MaxValue);
        var megabytes = Number(limits.Megabytes, int.MaxValue);
        var resource = Note(directory);
        string? pendingFolder = null;
        var browse = Button("Выбрать папку…", async () =>
        {
            try
            {
                var result = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Папка ресурсов" });
                if (result.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
                pendingFolder = path;
                resource.Text = path + Environment.NewLine + "Будет использована после перезапуска.";
            }
            catch (Exception ex) { Message(resource, ex.Message, "Error"); }
        });
        browse.IsVisible = productionProfile;
        var pane = new StackPanel { Width = 430, Spacing = 6, Children =
        {
            Field("Порт прослушивания", port), Field("Лимит запросов", requests), Field("Размер журнала, МБ", megabytes),
            Note("Папка ресурсов"), resource, browse
        }};
        if (!await Dialog("Общие настройки", pane, "Сохранить", validate: () =>
        {
            if (port.Value == null || requests.Value == null || megabytes.Value == null) return false;
            try
            {
                if (pendingFolder != null) AvaloniaResourceLocation.Select(App.ProfileDirectory, directory, pendingFolder);
                var changed = new JournalLimits((int)requests.Value, (int)megabytes.Value);
                session.ConfigureJournal(changed);
                File.WriteAllText(Path.Combine(directory, "journal-limits.json"), JsonSerializer.Serialize(changed));
                return true;
            }
            catch (Exception ex) when (IsEditableError(ex)) { Message(resource, ex.Message, "Error"); return false; }
        })) return;
        settings = settings with { Port = (int)port.Value!.Value };
        SavePreferences();
        RefreshJournal();
        UpdateCounts();
        UpdateCaptureStatus();
        if (pendingFolder != null) Feedback.Text = "Папка ресурсов изменится после перезапуска.";
        else if (session.Running) Feedback.Text = "Новый порт будет использован при следующем запуске захвата.";
        static NumericUpDown Number(int value, int max) => new()
        {
            Classes = { "settingsNumber" }, Minimum = 1, Maximum = max, Value = value, FormatString = "0"
        };
    }
}
