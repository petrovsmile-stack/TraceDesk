using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using System.Collections.ObjectModel;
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

    private sealed record JournalCommand(MenuItem Item, Func<int, Exchange?, bool> Visible);
    private static MenuItem Command(string title, Func<Task> action, bool toggle = false)
    {
        var item = new MenuItem { Header = title, ToggleType = toggle ? MenuItemToggleType.CheckBox : MenuItemToggleType.None };
        item.Click += async (_, _) => await action();
        return item;
    }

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
            if (!e.GetCurrentPoint(Journal).Properties.IsRightButtonPressed ||
                e.Source is not Visual source || source.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext is not Exchange row)
                return;
            if (!Journal.SelectedItems.Contains(row)) Journal.SelectedItem = row;
        }, RoutingStrategies.Tunnel);
    }

    private JournalCommand[] RequestCommands()
    {
        async Task WithEntry(Func<Exchange, Task> action)
        {
            if (Journal.SelectedItem is not Exchange entry) return;
            try { await action(entry); }
            catch (Exception ex) { Feedback.Text = ex.Message; }
        }
        static bool Single(int count, Exchange? _) => count == 1;
        static bool Http(int count, Exchange? entry) =>
            count == 1 && entry is { IsTunnel: false, Socket: null } &&
            Uri.TryCreate(entry.Request.Url, UriKind.Absolute, out var url) && url.Scheme is "http" or "https";

        var curlAuth = Command("Сохранить исходные Authorization и Cookie", () => Task.CompletedTask, true);
        var repeatAuth = Command("Сохранить исходные Authorization и Cookie", () => Task.CompletedTask, true);
        var curl = new MenuItem { Header = "Копировать как cURL", ItemsSource = new[]
        {
            curlAuth,
            Command("Скопировать команду Bash", () => WithEntry(entry => CopyText(CaptureTools.CurlBash(entry, curlAuth.IsChecked)))),
            Command("Скопировать команду PowerShell", () => WithEntry(entry => CopyText(CaptureTools.Curl(entry, curlAuth.IsChecked))))
        }};
        var repeat = new MenuItem { Header = "Повторить", ItemsSource = new[]
        {
            repeatAuth, Command("Отправить повторно", () => WithEntry(entry => RepeatRequest(entry, repeatAuth.IsChecked)))
        }};
        var pin = Command("Закрепить запрос", () => WithEntry(entry =>
        {
            AnnotateEntry(entry, !entry.Pinned, entry.Comment, entry.Color);
            return Task.CompletedTask;
        }));
        var colors = new MenuItem { Header = "Выделить цветом", ItemsSource = JournalColors.Append(("Сбросить", ""))
            .Select(color => Command(color.Item1, () => WithEntry(entry =>
            {
                AnnotateEntry(entry, entry.Pinned, entry.Comment, color.Item2);
                return Task.CompletedTask;
            }))).ToArray() };
        var endpointColors = new MenuItem { Header = "Цвет алиаса, URL и пути", ItemsSource = JournalColors.Append(("Сбросить", ""))
            .Select(color => Command(color.Item1, () => WithEntry(entry =>
            {
                SetAlias(journalConfig.EndpointColors, entry.EndpointKey, color.Item2);
                SaveJournalConfiguration();
                RefreshAliases();
                return Task.CompletedTask;
            }))).ToArray() };
        return
        [
            new(Command("Копировать значение ячейки", () => CopyText(SelectedCell())), Single),
            new(Command("Алиас метода…", () => WithEntry(EditEntryAlias)), Single),
            new(curl, (count, entry) => Http(count, entry) && entry?.RequestTruncated == false),
            new(repeat, Http),
            new(Command("Изменить и повторить", () => WithEntry(entry => { OpenRequestEditor(entry); return Task.CompletedTask; })), Http),
            new(pin, (count, entry) => { pin.Header = entry?.Pinned == true ? "Открепить запрос" : "Закрепить запрос"; return count == 1; }),
            new(Command("Добавить комментарий", () => WithEntry(EditEntryComment)), Single),
            new(colors, Single),
            new(endpointColors, Single),
            new(Command("Экспортировать выбранные запросы в HAR", () => ExportHarRows(Journal.SelectedItems.OfType<Exchange>().ToArray())),
                (count, _) => count > 0),
        ];
    }

    private string SelectedCell()
    {
        if (Journal.SelectedItem is not Exchange entry) return "";
        return (Journal.CurrentColumn?.Header as string) switch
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
            "Приложение" => entry.ClientApplication ?? UnknownApplication,
            "Примечание" => entry.Note,
            "Комментарий" => entry.Comment,
            _ => entry.Request.Url
        };
    }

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
        if (await Dialog($"Комментарий · #{row.Id}", input, "Сохранить")) AnnotateEntry(row, row.Pinned, input.Text ?? "", row.Color);
    }

    private async void JournalShortcuts(object? sender, KeyEventArgs e)
    {
        if (e.Handled || Journal.SelectedItems.Count == 0 || e.Source is TextBox) return;
        if (Shortcut(e, "compare")) { e.Handled = true; CompareJournalSelection(fromShortcut: true); return; }
        if (Shortcut(e, "delete"))
        {
            e.Handled = true;
            Run(() => { session.Remove(Journal.SelectedItems.OfType<Exchange>().Select(row => row.Id).ToArray()); RefreshJournal(); });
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
        if (!await Dialog("Алиас метода", panel, "Сохранить")) return;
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
        })) return;
        journalConfig = journalConfig with { GlobalAliases = all!, LocalAliases = origin! };
        SaveJournalConfiguration();
        RefreshAliases();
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
        })) return;
        journalConfig = journalConfig with { AliasRules = rules.ToArray() };
        SaveJournalConfiguration();
        RefreshAliases();
    }
}
