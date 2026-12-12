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
    private static (string Name, string Value)[] JournalColors => JournalColorPaint.Choices;

    private bool journalHeaderContext;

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
            UpdateJournalColorVisual(e.Row);
            if (e.Row.DataContext is Exchange row && NeedsJournalColor(row))
                ScheduleJournalColorWork();
        };
        Journal.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(Journal).Properties.IsRightButtonPressed || e.Source is not Visual source) return;
            journalHeaderContext = source.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true) != null;
            if (source.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext is not Exchange row) return;
            if (!Journal.SelectedItems.Contains(row)) Journal.SelectedItem = row;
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
        MenuItem Delete(string title) => ShortcutItem("delete", Command(title, () => RemoveJournalRows(rows), "Clear"));
        MenuItem Export() => Command(rows.Length == 1 ? "Экспортировать в HAR…" : "Экспортировать выбранные запросы в HAR",
            () => ExportHarRows(rows), icon: "Export");
        MenuItem Compare() => ShortcutItem("compare", Command(rows.Length == 1 ? "Добавить в сравнение" : $"Сравнить выбранные ({rows.Length})",
            () => CompareJournalSelection(fromShortcut: false), "Compare"));
        if (rows.Length > 1)
        {
            var multi = new List<Control> { Compare() };
            multi.Add(Command("Копировать URL выбранных запросов",
                () => CopyText(string.Join(Environment.NewLine, rows.Select(row => row.JournalAddress))), icon: "Copy"));
            multi.Add(Export());
            multi.Add(Delete("Удалить из журнала"));
            return multi.ToArray();
        }

        var entry = rows[0];
        bool http = CanSeedRule(entry) && entry.Socket == null && entry.Request.Method != "WSS";
        bool truncated = http && entry.RequestTruncated;
        bool hasCredentials = http && entry.Request.Headers.Any(header => CaptureTools.IsCredential(header.Name));
        MenuItem CredentialOption(string title, bool enabled) => new()
        {
            Header = title, ToggleType = MenuItemToggleType.CheckBox,
            StaysOpenOnClick = true, IsEnabled = enabled && hasCredentials
        };
        var curlAuth = CredentialOption("Включать Authorization и Cookie в cURL", !truncated);
        MenuItem CurlCommand(string title, Func<Exchange, bool, string> format)
        {
            var item = Command(title, () => CopyCurl(format), icon: "Script");
            item.IsEnabled = http && !truncated;
            if (truncated)
            {
                ToolTip.SetShowOnDisabled(item, true);
                ToolTip.SetTip(item, "Тело усечено. Для команды cURL потребуется полное тело.");
            }
            return item;
        }
        var copy = Submenu("Копировать", "Copy",
            Command(entry.IsTlsFailure ? "Адрес соединения" : "URL", () => CopyText(entry.JournalAddress), icon: "Copy"), new Separator(), curlAuth,
            CurlCommand("cURL для PowerShell", CaptureTools.Curl), CurlCommand("cURL для Bash", CaptureTools.CurlBash));
        var repeatAuth = CredentialOption("Сохранить исходные Authorization и Cookie", true);
        var repeat = Submenu("Повторить запрос", "Restore", repeatAuth,
            Command("Отправить", () => RepeatRequest(entry, repeatAuth.IsChecked), icon: "Send"));
        repeat.IsEnabled = http;
        var editReplay = ShortcutItem("replay", Command("Изменить и повторить…", () => OpenRequestEditor(entry), "Edit"));
        editReplay.IsEnabled = http;
        var tools = CreateJournalRuleMenu(entry);
        tools.IsEnabled = http;

        var highlights = new List<Control>
        {
            ColorMenu("Цвет этой записи", color => ApplyManualJournalColor(entry, color)), new Separator(),
            Command("Создать правило…", () => EditJournalColorRules(seed: entry), icon: "Add")
        };
        if (!TryJournalColor(entry.Color, out _) && AutomaticJournalColor(entry) is { } rule)
            highlights.Add(Command($"Открыть правило «{rule.Name}»…", () => EditJournalColorRules(selected: rule.Id), icon: "Palette"));

        var items = new List<Control> { copy, new Separator(), Compare() };
        if (comparisonPage?.Left is { } first && first.Id != entry.Id)
            items.Add(Command($"Сравнить с #{first.Id}", () => ComparePair(first, entry), "Compare"));
        items.AddRange([repeat, editReplay, tools, new Separator(),
            Command(entry.Pinned ? "Открепить запрос" : "Закрепить запрос", () => AnnotateEntry(entry, !entry.Pinned, entry.Comment, entry.Color), "Pin"),
            ShortcutItem("comment", Command("Добавить комментарий…", () => EditEntryComment(entry), icon: "Comment")),
            ShortcutItem("alias", Command("Настроить алиас…", () => EditEntryAlias(entry), icon: "Tag")),
            Submenu("Подсветка записей", "Palette", highlights.ToArray()), new Separator()]);
        if (entry.Encrypted && entry.Host.Length != 0)
            items.Add(CreateJournalInspectHostMenu(entry.Host));
        items.Add(Submenu("Удаление из журнала", "Clear", Delete("Удалить эту запись"),
            Command("Удалить записи до этой…", () => ShowJournalCleanup(entry), icon: "Clear")));
        items.Add(Export());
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
            "Статус" => entry.JournalStatus,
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
            _ => entry.JournalAddress
        };

    private void AnnotateEntry(Exchange row, bool pinned, string comment, string color)
    {
        session.Annotate(row, pinned, comment, color);
        RefreshJournal();
        ApplyFilters();
        comparisonPage?.RefreshComment(row);
    }

    internal async Task EditEntryComment(Exchange row)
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
        else if (Shortcut(e, "replay") && row is { IsTlsFailure: false, IsTunnel: false, Socket: null }) { e.Handled = true; OpenRequestEditor(row); }
    }

    private static string GlobalAliasKey(Exchange row) => $"{row.Request.Method} {row.Path}";
    private void ApplyAlias(Exchange row)
    {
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
            if (table.SelectedItem is not AliasRule rule) return;
            int old = rules.IndexOf(rule), next = old + offset;
            if (old < 0 || next < 0 || next >= rules.Count) return;
            if (editing != null && !table.CommitEdit()) return;
            // DataGridCollectionView needs add/remove notifications to update the visible order.
            rules.RemoveAt(old);
            rules.Insert(next, rule);
            table.SelectedItem = rule;
            table.ScrollIntoView(rule, null);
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
        }, draft: Draft, watch: refresh =>
        {
            editEnded = refresh;
            rules.CollectionChanged += (_, _) => refresh();
        })) return;
        journalConfig = journalConfig with { AliasRules = rules.ToArray() };
        SaveJournalConfiguration();
        RefreshAliases();
    }
}
