using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class ScriptBuilderEditor
{
    private sealed record SourceRow(string Label, BuilderField? Value = null, BuilderTarget? Group = null);
    private readonly TextBox search = Input("", "Найти поле или значение");
    private readonly ListBox tree = new() { Classes = { "pauseList" } };
    private readonly StackPanel fieldCommands = new() { Spacing = 4 };
    private BuilderField? selectedField;
    private readonly HashSet<BuilderTarget> hiddenGroups = [BuilderTarget.Header];
    private readonly HashSet<string> folded = [];
    private bool listing;
    private readonly TextBlock copyStatus = Line("");
    private readonly Button copyValue;
    private int copyRevision;

    private async void CopyField(BuilderField field, string? text = null, string? bodyText = null)
    {
        int revision = ++copyRevision;
        try
        {
            if (owner.Clipboard == null) throw new InvalidOperationException();
            if (text == null && field.Target == BuilderTarget.Json && field.ValueType is "Array" or "Object")
            {
                var body = bodyText ?? available.First(f => f.Target == BuilderTarget.Body).Value;
                text = await Task.Run(() => ScriptBuilder.CopyJsonValue(body, field.Name));
            }
            if (disposed || revision != copyRevision) return;
            await owner.Clipboard.SetTextAsync(text ?? field.Value);
            if (revision == copyRevision) Message(copyStatus, "Скопировано", "SocketOutgoing");
        }
        catch (Exception ex) when (IsEditableError(ex) || ex is System.Runtime.InteropServices.ExternalException or NotSupportedException)
        {
            if (revision == copyRevision) Message(copyStatus, "Ошибка копирования", "Error");
        }
        await Task.Delay(1800);
        if (!disposed && revision == copyRevision) copyStatus.Text = "";
    }

    private ContextMenu FieldMenu(SourceRow row, BuilderField field, string? bodyText = null)
    {
        var menu = new ContextMenu();
        void Command(string title, string? text = null)
        {
            var item = new MenuItem { Header = title };
            item.Click += (_, _) => CopyField(field, text, bodyText);
            menu.Items.Add(item);
        }
        Command("Копировать значение");
        if (field.Name.Length > 0) Command("Копировать имя", field.Target == BuilderTarget.Json ? row.Label : field.Name);
        if (field.Target == BuilderTarget.Json) Command("Копировать путь", field.Name);
        return menu;
    }

    private Control BuildSource()
    {
        search.Watermark = "Найти поле или значение";
        search.TextChanging += (_, _) => ShowFields();
        AutomationProperties.SetName(tree, "Поля образца");
        tree.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.C || e.KeyModifiers != (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)
                || !copyValue.IsEnabled || selectedField == null) return;
            e.Handled = true;
            CopyField(selectedField);
        }, RoutingStrategies.Tunnel);
        tree.ItemTemplate = new FuncDataTemplate<SourceRow>((row, _) =>
        {
            if (row == null) return null;
            if (row.Value is not { } field)
            {
                if (row.Group is not { } group) return Heading(row.Label);
                var toggle = Button((hiddenGroups.Contains(group) ? "▸ " : "▾ ") + row.Label, () =>
                {
                    if (!hiddenGroups.Add(group)) hiddenGroups.Remove(group);
                    ShowFields();
                });
                toggle.HorizontalAlignment = HorizontalAlignment.Stretch;
                toggle.HorizontalContentAlignment = HorizontalAlignment.Left;
                if (group == BuilderTarget.Json) return toggle;
                return Columns("*,Auto", toggle, IconButton("Add", "Добавить · " + TargetLabel(group),
                    () => Begin(null, group, BuilderOperation.Add)));
            }
            var value = Line(Short(field.Value, 180), field.ValueType switch
            {
                "String" => "TreeString", "Boolean" => "JsonLiteral", "Null" => "JsonNull", _ => "TreeScalar"
            });
            var key = Line(row.Label, "TreeKey");
            key.Classes.Add("mono");
            var line = Columns("1.45*,*", key, value);
            if (field.Target == BuilderTarget.Json && field.ValueType is "Array" or "Object")
            {
                var toggle = Button(folded.Contains(field.Name) ? "▸" : "▾", () =>
                {
                    if (!folded.Add(field.Name)) folded.Remove(field.Name);
                    ShowFields();
                });
                toggle.Padding = new Thickness(3);
                AutomationProperties.SetName(toggle, "Свернуть или раскрыть " + field.Name);
                line = Columns("Auto,*", toggle, line);
            }
            line.Margin = new Thickness(Math.Min(63, field.Depth * 11), 0, 0, 0);
            ToolTip.SetTip(line, $"{FieldLabel(field)} · {field.ValueType}\n{Short(field.Value, 500)}");
            AutomationProperties.SetName(line, FieldLabel(field));
            if (sample != null) line.ContextMenu = FieldMenu(row, field);
            return line;
        });
        tree.SelectionChanged += (_, _) =>
        {
            if (listing) return;
            selectedField = (tree.SelectedItem as SourceRow)?.Value;
            FieldCommands();
        };
        var toggleSearch = IconButton("Search", "Поиск по образцу", () =>
        {
            search.IsVisible = !search.IsVisible;
            if (search.IsVisible) search.Focus();
            else search.Text = "";
        });
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), RowSpacing = 5 };
        var copyLabel = Label("Копировать значение");
        copyValue.Content = Row(new IconGlyph { Kind = "Copy" }, copyLabel);
        body.SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Height < 320;
            copyLabel.IsVisible = e.NewSize.Width >= (compact ? 430 : 390);
            if (toggleSearch.IsVisible == compact) return;
            toggleSearch.IsVisible = compact;
            search.IsVisible = !compact || !string.IsNullOrEmpty(search.Text);
        };
        toggleSearch.IsVisible = false;
        Add(body, Columns("*,Auto,Auto,Auto", sourceTitle, copyStatus, copyValue, toggleSearch), 0);
        Add(body, search, 1);
        Add(body, tree, 2);
        Add(body, fieldCommands, 3);
        return body;
    }

    private static string FieldLabel(BuilderField f) => f.Target switch
    {
        BuilderTarget.Host => "Host · Хост назначения",
        BuilderTarget.Path => "Path · Путь",
        BuilderTarget.Body => "Тело целиком",
        _ => f.Name + (f.Occurrence > 1 ? $" [{f.Occurrence}]" : "")
    };

    private static bool SameField(BuilderField a, BuilderField b) =>
        a.Target == b.Target && a.Name == b.Name && a.Occurrence == b.Occurrence;

    private static bool MatchesName(BuilderField field, string name) =>
        !Named(field.Target) || string.Equals(field.Name, name, field.Target == BuilderTarget.Header
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private bool Matches(BuilderField f, BuilderStep step)
    {
        if (step.Target != f.Target || step.Occurrence != 0 && step.Occurrence != f.Occurrence) return false;
        if (MatchesName(f, step.Name)) return true;
        if (f.Target != BuilderTarget.Json || !step.Name.Contains("[*]", StringComparison.Ordinal)) return false;
        int index = step == current.Active ? current.PreviewIndex : current.Steps.IndexOf(step);
        return Results?.ElementAtOrDefault(index)?.FirstItemIndex is { } i && Member(step)?.PathAt(i) == f.Name;
    }

    private static string Short(string? value, int max = 72)
    {
        if (value == null) return "—";
        return (value.Length > max ? value[..max] + "…" : value).ReplaceLineEndings(" ");
    }

    private void ShowFields()
    {
        string filter = search.Text?.Trim() ?? "";
        bool partial = (IsResponse ? sample?.ResponsePartial : sample?.RequestPartial) == true;
        string side = IsResponse ? "ответа" : "запроса";
        sourceTitle.Text = current.PreviewIndex > 0 ? (IsResponse ? "Ответ" : "Запрос") + " перед заменой" : $"Образец {side}";
        ToolTip.SetTip(sourceTitle, current.PreviewIndex > 0 ? "Показаны значения с учётом предыдущих изменений." : null);
        List<SourceRow> rows = [];
        bool Includes(BuilderField field) => filter.Length == 0 || FieldLabel(field).Contains(filter,
            StringComparison.OrdinalIgnoreCase) || field.Value.Contains(filter, StringComparison.OrdinalIgnoreCase);
        if (!IsResponse)
        {
            rows.Add(new("Адрес запроса"));
            foreach (var target in new[] { BuilderTarget.Host, BuilderTarget.Path })
            {
                var f = available.FirstOrDefault(x => x.Target == target)
                    ?? new BuilderField(target, target.ToString(), "—", "String", 0, 0);
                if (Includes(f)) rows.Add(new(FieldLabel(f), f));
            }
            Group(BuilderTarget.Query, "Параметры URL");
        }
        Group(BuilderTarget.Header, "Заголовки");
        if (partial) rows.Add(new("Тело усечено · без проверки"));
        else if (sample == null) rows.Add(new("Без образца · введите поле вручную"));
        else
        {
            if (available.FirstOrDefault(x => x.Target == BuilderTarget.Body) is { } body && Includes(body))
                rows.Add(new("Тело целиком", body));
            if (available.Any(x => x.Target == BuilderTarget.Form)) Group(BuilderTarget.Form, "Поля формы");
            if (available.Any(x => x.Target == BuilderTarget.Json)) Group(BuilderTarget.Json, "JSON");
        }
        listing = true;
        try
        {
            var selection = selectedField;
            var selected = rows.FirstOrDefault(row => row.Value != null &&
                (selection != null ? SameField(selection, row.Value) : current.Active is { } step && Matches(row.Value, step)));
            if (tree.ItemsSource is not List<SourceRow> previous || !previous.SequenceEqual(rows))
                tree.ItemsSource = rows;
            bool scroll = selected != null && !Equals(tree.SelectedItem, selected);
            tree.SelectedItem = selected;
            if (scroll) tree.ScrollIntoView(selected!);
            selectedField = selected?.Value;
        }
        finally { listing = false; }
        FieldCommands();

        void Group(BuilderTarget target, string label)
        {
            var group = available.Where(x => x.Target == target).ToArray();
            if (filter.Length > 0 && !group.Any(Includes)) return;
            rows.Add(new($"{label} ({group.Length})", Group: target));
            if (filter.Length == 0 && hiddenGroups.Contains(target)) return;
            int suppress = int.MaxValue;
            var parents = new Stack<string>();
            foreach (var item in group)
            {
                string key = FieldLabel(item);
                if (target == BuilderTarget.Json)
                {
                    while (parents.Count > item.Depth) parents.Pop();
                    if (parents.TryPeek(out string? parent))
                        key = item.Name[parent.Length..].TrimStart('.');
                    parents.Push(item.Name);
                }
                if (!Includes(item) || item.Depth > suppress) continue;
                suppress = target == BuilderTarget.Json && folded.Contains(item.Name) && filter.Length == 0 ? item.Depth : int.MaxValue;
                rows.Add(new(key, item));
            }
        }
    }

    private void FieldCommands()
    {
        fieldCommands.Children.Clear();
        copyValue.IsEnabled = sample != null && selectedField != null;
        if (selectedField is not { } f)
        {
            fieldCommands.Children.Add(Note(sample == null ? "Выберите образец или введите поле вручную." : "Выберите поле, чтобы изменить или скопировать значение."));
            return;
        }
        var references = current.Steps.Select((s, i) => (s, i)).Where(x => Matches(f, x.s) ||
            current.Related.GetValueOrDefault(Address.Of(f))?.Contains(x.i) == true).Select(x => x.i).ToArray();
        var condition = Button("В условие", () => AddCondition(f));
        condition.IsEnabled = current.Active != null && sample != null;
        if (current.NewStep != null)
        {
            fieldCommands.Children.Add(condition);
            return;
        }
        var change = references.Length == 0 ? Button("Изменить", () => Begin(f), primary: true, icon: "Add") :
            narrow ? IconButton("Add", "Добавить изменение", () => Begin(f)) : Button("Добавить изменение", () => Begin(f));
        if (references.Length == 0) fieldCommands.Children.Add(Row(change, condition));
        else
        {
            string numbers = string.Join(", ", references.Select(i => i + 1));
            string label = (references.Length == 1 ? "Изменение " : "Изменения ") + numbers;
            var related = Button(label, null);
            related.Content = Line(narrow ? label : "№ " + numbers);
            related.Padding = new Thickness(3, 0);
            AutomationProperties.SetName(related, label);
            ToolTip.SetTip(related, "Открыть · " + label);
            related.HorizontalAlignment = HorizontalAlignment.Stretch;
            if (references.Length == 1) related.Click += (_, _) => SelectStep(references[0]);
            else
            {
                var menu = new MenuFlyout();
                foreach (var i in references)
                {
                    var item = new MenuItem { Header = $"{i + 1}. {StepTitle(current.Steps[i])}" };
                    item.Click += (_, _) => SelectStep(i);
                    menu.Items.Add(item);
                }
                related.Flyout = menu;
            }
            fieldCommands.Children.Add(Columns("*,Auto,Auto", related, change, condition));
        }
    }

    private async Task<BuilderField?> PickField(bool sent, BuilderTarget? restrict = null, BuilderField[]? records = null)
    {
        var source = records ?? (sent ? prepared : available);
        var query = Input("", "Поиск по полям");
        query.Watermark = "Имя, путь или значение";
        var list = new ListBox
        {
            Classes = { "pauseList" },
            ItemTemplate = new FuncDataTemplate<BuilderField>((f, _) =>
            {
                if (f == null) return null;
                var line = Columns("120,2*,*,90", Line(TargetLabel(f.Target), "Muted"), Line(FieldLabel(f), "TreeKey"),
                    Line(Short(f.Value, 200)), Line(f.ValueType, "Muted"));
                ToolTip.SetTip(line, FieldLabel(f));
                return line;
            })
        };
        var panel = new Grid { Margin = new Thickness(12), RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 6 };
        var dialog = Dialog(records != null ? "Выбрать поле этой записи" : sent ? "Поля запроса" : "Выбрать поле из образца", panel);
        var status = Note();
        var pick = Button("Выбрать", Confirm, primary: true);
        Add(panel, query, 0);
        Add(panel, list, 1);
        Add(panel, Footer(status, Button("Отмена", () => dialog.Close()), pick), 2);
        void Confirm()
        {
            if (list.SelectedItem is BuilderField f) dialog.Close(f);
        }
        void Filter()
        {
            string text = query.Text?.Trim() ?? "";
            var matches = source.Where(f => (!restrict.HasValue || f.Target == restrict) &&
                (text.Length == 0 || FieldLabel(f).Contains(text, StringComparison.OrdinalIgnoreCase)
                 || f.Value.Contains(text, StringComparison.OrdinalIgnoreCase))).ToArray();
            list.ItemsSource = matches;
            pick.IsEnabled = matches.Length > 0;
            if (pick.IsEnabled) list.SelectedIndex = 0;
            status.Text = pick.IsEnabled ? $"Найдено полей — {matches.Length}" : "Нет доступных полей. Используйте ручной ввод.";
        }
        query.TextChanging += (_, _) => Filter();
        list.DoubleTapped += (_, _) => Confirm();
        list.KeyDown += (_, e) => { if (e.Key == Key.Enter) Confirm(); };
        dialog.Opened += (_, _) => query.Focus();
        Filter();
        return await WindowChrome.ShowDialog<BuilderField?>(dialog, owner, "Search");
    }
}
