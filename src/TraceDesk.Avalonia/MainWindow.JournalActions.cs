using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using System.Collections.ObjectModel;
using System.Text.Json;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private static readonly (string Name, string Value)[] JournalColors =
    [
        ("Синий", "#58BFF3"), ("Зелёный", "#39A766"), ("Фиолетовый", "#B788E9"), ("Розовый", "#E477AD"),
        ("Красный", "#EA5056"), ("Оранжевый", "#F59A35"), ("Жёлтый", "#D2AB22"), ("Бирюзовый", "#29B8B8"),
        ("Лаймовый", "#86A928"), ("Серый", "#9099A4")
    ];

    private bool journalHeaderContext;
    private DataGridColumn? journalContextColumn;

    private static MenuItem Command(string title, Func<Task> action, bool toggle = false, string icon = "")
    {
        var item = new MenuItem { Header = title, ToggleType = toggle ? MenuItemToggleType.CheckBox : MenuItemToggleType.None };
        if (icon.Length != 0) IconGlyph.SetMenuIcon(item, icon);
        item.Click += async (_, _) => await action();
        return item;
    }

    private static MenuItem Command(string title, Action action, string icon) =>
        Command(title, () => { action(); return Task.CompletedTask; }, icon: icon);

    private async Task CopyText(string value)
    {
        if (Clipboard == null) return;
        try { await Clipboard.SetTextAsync(value); }
        catch (Exception ex) { Feedback.Text = ex.Message; }
    }

    private void StartJournalActions()
    {
        Journal.LoadingRow += (_, e) =>
        {
            if (e.Row.DataContext is not Exchange row) return;
            if (row.Color.Length == 7 && Color.TryParse(row.Color, out var color))
                e.Row.Background = new SolidColorBrush(Color.FromArgb(52, color.R, color.G, color.B));
            else e.Row.ClearValue(DataGridRow.BackgroundProperty);
            ToolTip.SetTip(e.Row, row.Comment.Length == 0 ? null : row.Comment);
        };
        Journal.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(Journal).Properties.IsRightButtonPressed || e.Source is not Visual source) return;
            journalHeaderContext = source.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true) != null;
            journalContextColumn = null;
            if (source.FindAncestorOfType<DataGridRow>(includeSelf: true) is not { DataContext: Exchange row } container) return;
            if (!Journal.SelectedItems.Contains(row)) Journal.SelectedItem = row;
            if (source.FindAncestorOfType<DataGridCell>(includeSelf: true) is { } cell)
                journalContextColumn = Journal.Columns.FirstOrDefault(column =>
                    column.GetCellContent(container)?.FindAncestorOfType<DataGridCell>(includeSelf: true) == cell);
        }, RoutingStrategies.Tunnel);
    }

    private ContextMenu CreateJournalMenu()
    {
        var menu = new ContextMenu();
        menu.Opening += (_, e) =>
        {
            var rows = Journal.SelectedItems.OfType<Exchange>().ToArray();
            if (journalHeaderContext)
                menu.ItemsSource = new[] { Command("Настроить столбцы…", () => EditJournalColumns(null, new RoutedEventArgs()), "Columns") };
            else if (rows.Length == 0) e.Cancel = true;
            else menu.ItemsSource = JournalCommands(rows);
            journalHeaderContext = false;
        };
        return menu;
    }

    private Control[] JournalCommands(Exchange[] rows)
    {
        MenuItem Delete() => ShortcutItem("delete", Command("Удалить из журнала", () => RemoveJournalRows(rows), "Clear"));
        MenuItem Export() => Command(rows.Length == 1 ? "Экспортировать запрос в HAR" : "Экспортировать выбранные запросы в HAR",
            () => ExportHarRows(rows), icon: "Export");
        MenuItem Compare() => ShortcutItem("compare", Command(rows.Length == 1 ? "Добавить в сравнение" : $"Сравнить выбранные ({rows.Length})",
            () => CompareJournalSelection(fromShortcut: false), "Compare"));
        if (rows.Length > 1)
        {
            var multi = new List<Control> { Compare() };
            multi.Add(Command("Копировать URL выбранных запросов",
                () => CopyText(string.Join(Environment.NewLine, rows.Select(row => row.Request.Url))), icon: "Copy"));
            multi.Add(Export());
            multi.Add(Delete());
            return multi.ToArray();
        }

        var entry = rows[0];
        var cell = journalContextColumn ?? Journal.CurrentColumn;
        bool http = CanSeedRule(entry) && entry.Socket == null && entry.Request.Method != "WSS";
        bool truncated = http && entry.RequestTruncated;
        bool hasCredentials = http && entry.Request.Headers.Any(header => CaptureTools.IsCredential(header.Name));
        MenuItem CredentialOption() => new()
        {
            Header = "Сохранить исходные Authorization и Cookie", ToggleType = MenuItemToggleType.CheckBox,
            StaysOpenOnClick = true, IsEnabled = hasCredentials
        };
        var curlAuth = CredentialOption();
        var repeatAuth = CredentialOption();
        var curl = Submenu("Копировать как cURL", "Script", curlAuth,
            Command("Скопировать команду PowerShell", () => CopyCurl(CaptureTools.Curl), icon: "Copy"),
            Command("Скопировать команду Bash", () => CopyCurl(CaptureTools.CurlBash), icon: "Copy"));
        curl.IsEnabled = http && !truncated;
        if (truncated)
        {
            ToolTip.SetShowOnDisabled(curl, true);
            ToolTip.SetTip(curl, "Тело усечено. Для команды cURL потребуется полное тело.");
        }
        var repeat = Submenu("Повторить", "Restore", repeatAuth,
            Command("Отправить", () => RepeatRequest(entry, repeatAuth.IsChecked), icon: "Send"));
        repeat.IsEnabled = http;
        var editReplay = ShortcutItem("replay", Command("Изменить и повторить", () => OpenRequestEditor(entry), "Edit"));
        editReplay.IsEnabled = http;
        var tools = CreateJournalRuleMenu(entry);
        tools.IsEnabled = http;

        var items = new List<Control>
        {
            ShortcutItem("alias", Command("Алиас метода…", () => EditEntryAlias(entry), icon: "Edit")),
            Command("Показать полный URL…", async () => await UrlPreview.ShowFull(this, entry.Request.Url), icon: "Eye"),
            Command("Копировать URL", () => CopyText(entry.Request.Url), icon: "Copy"),
            Command("Копировать значение ячейки", () => CopyText(CellValue(entry, cell)), icon: "Copy"),
            ColorMenu("Цвет алиаса, URL и пути", color =>
            {
                SetAlias(journalConfig.EndpointColors, entry.EndpointKey, color);
                SaveJournalConfiguration();
                RefreshAliases();
            }),
            Compare()
        };
        if (comparisonPage?.Left is { } first && first.Id != entry.Id)
            items.Add(Command($"Сравнить с #{first.Id}", () => ComparePair(first, entry), "Compare"));
        items.Add(curl);
        items.Add(new Separator());
        items.AddRange([repeat, editReplay, tools, new Separator(),
            Command(entry.Pinned ? "Открепить запрос" : "Закрепить запрос", () => AnnotateEntry(entry, !entry.Pinned, entry.Comment, entry.Color), "Pin"),
            ShortcutItem("comment", Command("Добавить комментарий", () => EditEntryComment(entry), icon: "Comment")),
            ColorMenu("Выделить цветом", color => AnnotateEntry(entry, entry.Pinned, entry.Comment, color)), Export()]);
        if (entry.Encrypted && entry.Host.Length != 0)
            items.Add(InspectHostCommand(entry.Host));
        items.Add(Command("Удалить записи до этого запроса…", () => ShowJournalCleanup(entry), toggle: false, icon: "Clear"));
        items.Add(Delete());
        return items.ToArray();

        async Task CopyCurl(Func<Exchange, bool, string> format)
        {
            try { await CopyText(format(entry, curlAuth.IsChecked)); }
            catch (Exception ex) { Feedback.Text = ex.Message; }
        }
    }

    private void RemoveJournalRows(IEnumerable<Exchange> rows) => Run(() =>
    {
        session.Remove(rows.Select(row => row.Id).ToArray());
        RefreshJournal();
    });

    private MenuItem ShortcutItem(string name, MenuItem item)
    {
        item.InputGesture = gestures.GetValueOrDefault(name);
        return item;
    }

    private static MenuItem Submenu(string name, string icon, params Control[] children)
    {
        var item = new MenuItem { Header = name, ItemsSource = children };
        IconGlyph.SetMenuIcon(item, icon);
        return item;
    }

    private static MenuItem ColorMenu(string title, Action<string> change)
    {
        var items = JournalColors.Select(color =>
        {
            var item = Command(color.Name, () => change(color.Value), "");
            item.Icon = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Background = Brush.Parse(color.Value) };
            return (Control)item;
        }).Append(new Separator()).Append(Command("Сбросить", () => change(""), "Restore")).ToArray();
        return Submenu(title, "Palette", items);
    }

    private string SelectedCell()
    {
        if (Journal.SelectedItem is not Exchange entry) return "";
        return CellValue(entry, Journal.CurrentColumn);
    }

    private static string CellValue(Exchange entry, DataGridColumn? column) =>
        (column?.Header as string) switch
        {
            "Время" => entry.Started.ToLocalTime().ToString("HH:mm:ss.fff"),
            "Метод" => entry.Request.Method,
            "Статус" => entry.Response.Status.ToString(),
            "Хост" => entry.Host,
            "Алиас" => entry.Alias.Length == 0 ? entry.Path : entry.Alias,
            "Параметры запроса" => entry.RequestParameters,
            "Инструменты" => entry.AppliedTools,
            "◷" => JournalFormat.FormatDuration(entry.DurationMs),
            "Размер ответа" => JournalFormat.FormatBytes(entry.ResponseBytes),
            "Размер запроса" => JournalFormat.FormatBytes(entry.RequestBytes),
            "№" => entry.Id.ToString(),
            "Путь" => entry.Path,
            "TLS" => entry.Encrypted ? "TLS" : "—",
            "Приложение" => entry.Source.DisplayName,
            "Примечание" => entry.Note,
            "Комментарий" => entry.Comment,
            _ => entry.Request.Url
        };

    private void AnnotateEntry(Exchange row, bool pinned, string comment, string color)
    {
        session.Annotate(row, pinned, comment, color);
        RefreshJournal();
        ApplyFilters();
    }

    private async Task EditEntryComment(Exchange row)
    {
        var input = Input(row.Comment, "Комментарий");
        input.AcceptsReturn = true;
        input.MinWidth = 390;
        input.MinHeight = 90;
        if (await Dialog($"Комментарий · #{row.Id}", input, "Сохранить", draft: () => input.Text ?? ""))
            AnnotateEntry(row, row.Pinned, input.Text ?? "", row.Color);
    }

    private async void JournalShortcuts(object? sender, KeyEventArgs e)
    {
        journalHeaderContext = false;
        journalContextColumn = null;
        if (e.Handled || Journal.SelectedItems.Count == 0 || e.Source is TextBox) return;
        if (Shortcut(e, "compare")) { e.Handled = true; CompareJournalSelection(fromShortcut: true); return; }
        if (Shortcut(e, "delete"))
        {
            e.Handled = true;
            RemoveJournalRows(Journal.SelectedItems.OfType<Exchange>());
            return;
        }
        if (Journal.SelectedItems.Count != 1 || Journal.SelectedItem is not Exchange row) return;
        if (e.Key == Key.C && e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control))
        {
            e.Handled = true;
            await CopyText(SelectedCell());
        }
        else if (Shortcut(e, "comment")) { e.Handled = true; await EditEntryComment(row); }
        else if (Shortcut(e, "alias")) { e.Handled = true; await EditEntryAlias(row); }
        else if (Shortcut(e, "replay") && row is { IsTunnel: false, Socket: null }) { e.Handled = true; OpenRequestEditor(row); }
    }

    private static string GlobalAliasKey(Exchange row) => $"{row.Request.Method} {row.Path}";
    private void ApplyAlias(Exchange row)
    {
        row.EndpointColor = journalConfig.EndpointColors.GetValueOrDefault(row.EndpointKey) ?? "";
        if (journalConfig.LocalAliases.TryGetValue(row.EndpointKey, out var name) ||
            journalConfig.GlobalAliases.TryGetValue(GlobalAliasKey(row), out name)) row.Alias = name;
        else row.Alias = journalConfig.AliasRules.Select(rule => rule.Generate(row)).FirstOrDefault(alias => alias != null) ?? "";
    }
    private void RefreshAliases()
    {
        foreach (var row in entries.Values) ApplyAlias(row);
        ApplyFilters();
    }
    private async Task EditEntryAlias(Exchange row)
    {
        string route = GlobalAliasKey(row);
        var local = Input(journalConfig.LocalAliases.GetValueOrDefault(row.EndpointKey) ?? "");
        var global = Input(journalConfig.GlobalAliases.GetValueOrDefault(route) ?? "");
        var title = Note(route);
        var panel = new StackPanel { Width = 440, Spacing = 6, Children =
        {
            title, Button("Копировать путь", async () => await CopyText(row.Path)),
            Field($"Только этот хост · {row.Host}", local), Field("Все хосты", global),
            Note("Алиас хоста имеет приоритет. Пустое поле удаляет алиас.")
        }};
        if (!await Dialog("Алиас метода", panel, "Сохранить", draft: () => (local.Text?.Trim() ?? "", global.Text?.Trim() ?? "")))
            return;
        SetAlias(journalConfig.LocalAliases, row.EndpointKey, local.Text);
        SetAlias(journalConfig.GlobalAliases, route, global.Text);
        SaveJournalConfiguration();
        RefreshAliases();
    }
    private static void SetAlias(Dictionary<string, string> table, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) table.Remove(key);
        else table[key] = value.Trim();
    }

    private async void ShowSavedAliases(object? sender, RoutedEventArgs e)
    {
        var local = new HeaderEditor(journalConfig.LocalAliases.Select(pair => new Header(pair.Key, pair.Value)), "маршрута");
        var global = new HeaderEditor(journalConfig.GlobalAliases.Select(pair => new Header(pair.Key, pair.Value)), "маршрута");
        var status = Note();
        var tabs = new TabControl { Height = 350, Width = 640, Items = { Tab("Все хосты", global), Tab("Отдельные хосты", local) } };
        var pane = new StackPanel { Spacing = 5, Children = { tabs, status } };
        Dictionary<string, string>? all = null, origin = null;
        if (!await Dialog("Заданные алиасы", pane, "Сохранить", validate: () =>
        {
            try
            {
                all = global.Read().Where(row => row.Value.Trim().Length != 0).ToDictionary(row => row.Name, row => row.Value.Trim());
                origin = local.Read().Where(row => row.Value.Trim().Length != 0).ToDictionary(row => row.Name, row => row.Value.Trim());
                return true;
            }
            catch (ArgumentException ex) { Message(status, ex.Message, "Error"); return false; }
        }, draft: () => (AliasDraft(global), AliasDraft(local)), watch: refresh =>
        {
            global.Changed += refresh;
            local.Changed += refresh;
        })) return;
        journalConfig = journalConfig with { GlobalAliases = all!, LocalAliases = origin! };
        SaveJournalConfiguration();
        RefreshAliases();

        static string AliasDraft(HeaderEditor editor) => JsonSerializer.Serialize(editor.Draft()
            .Where(row => !string.IsNullOrWhiteSpace(row.Value)).Select(row => new Header(row.Name, row.Value.Trim())));
    }

    private async void EditAliasRules(object? sender, RoutedEventArgs e)
    {
        var rules = new ObservableCollection<AliasRule>(journalConfig.AliasRules.Select(rule => rule.Copy()));
        var table = new DataGrid { Height = 300, ItemsSource = rules, AutoGenerateColumns = false, CanUserSortColumns = false };
        table.Columns.Add(new DataGridCheckBoxColumn { Header = "Вкл.", Binding = new Binding(nameof(AliasRule.Enabled)) { Mode = BindingMode.TwoWay } });
        foreach (var (title, property) in new[] { ("Хост", nameof(AliasRule.Host)), ("Метод", nameof(AliasRule.Method)),
            ("Путь", nameof(AliasRule.Path)), ("Шаблон имени", nameof(AliasRule.Template)) })
            table.Columns.Add(new DataGridTextColumn { Header = title, Binding = new Binding(property) { Mode = BindingMode.TwoWay },
                Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        (AliasRule Rule, int Column, Control Element)? editing = null;
        table.PreparingCellForEdit += (_, e) =>
        {
            if (e.Row.DataContext is AliasRule rule) editing = (rule, table.Columns.IndexOf(e.Column), e.EditingElement);
        };
        Action? editEnded = null;
        table.CellEditEnded += (_, _) => { editing = null; editEnded?.Invoke(); };

        string Draft() => JsonSerializer.Serialize(rules.Select(rule =>
        {
            var value = rule.Copy();
            if (editing is { } cell && cell.Rule == rule)
            {
                if (cell.Element is CheckBox check) value.Enabled = check.IsChecked == true;
                if (cell.Element is TextBox input)
                {
                    switch (cell.Column)
                    {
                        case 1: value.Host = input.Text ?? ""; break;
                        case 2: value.Method = input.Text ?? ""; break;
                        case 3: value.Path = input.Text ?? ""; break;
                        case 4: value.Template = input.Text ?? ""; break;
                    }
                }
            }
            return value;
        }));
        void Move(int offset)
        {
            table.CommitEdit();
            int old = table.SelectedIndex, next = old + offset;
            if (old < 0 || next < 0 || next >= rules.Count) return;
            rules.Move(old, next);
            table.SelectedIndex = next;
        }
        var status = Note();
        var panel = new StackPanel { Spacing = 6, Width = 680, Children =
        {
            Note("Применяется первое совпавшее правило. В маске доступны * и ?. В шаблоне доступны {method}, {host}, {path}, {last}, {last-1}, {last-2}, {last-3}."),
            table, Row(Button("Добавить", () => { var rule = new AliasRule(); rules.Add(rule); table.SelectedItem = rule; }),
                Button("Удалить", () => { if (table.SelectedItem is AliasRule rule) rules.Remove(rule); }),
                Button("Выше", () => Move(-1)), Button("Ниже", () => Move(1))), status
        }};
        if (!await Dialog("Правила алиасов", panel, "Сохранить", validate: () =>
        {
            table.CommitEdit();
            if (rules.All(rule => new[] { rule.Host, rule.Method, rule.Path, rule.Template }.All(value => !string.IsNullOrWhiteSpace(value)))) return true;
            Message(status, "Заполните все поля правила.", "Error");
            return false;
        }, draft: Draft, watch: refresh => editEnded = refresh)) return;
        journalConfig = journalConfig with { AliasRules = rules.ToArray() };
        SaveJournalConfiguration();
        RefreshAliases();
    }
}
