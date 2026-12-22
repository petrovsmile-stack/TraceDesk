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
    private sealed record SourceRow(string Label, BuilderField? Value = null, BuilderTarget? Group = null,
        TreeField? Item = null, int Count = 0, bool Expanded = false, int Changed = 0,
        bool Naming = false, bool Draft = false);
    private readonly TextBox search = Input("", "Найти поле или значение");
    private readonly ListBox tree = new() { Classes = { "pauseList" } };
    private readonly StackPanel fieldCommands = new() { Spacing = 4 };
    private BuilderField? selectedField;
    private readonly HashSet<BuilderTarget> hiddenGroups = [BuilderTarget.Header];
    private void RevealGroup(BuilderTarget target) =>
        hiddenGroups.Remove(target == BuilderTarget.Path ? BuilderTarget.Host : target);
    private readonly HashSet<string> folded = [];
    private bool listing;
    private readonly TextBlock copyStatus = Line("");
    private readonly Button copyValue;
    private readonly CheckBox onlyChanges = new() { Content = "Только изменения", VerticalAlignment = VerticalAlignment.Center };
    private readonly Button recordNames = Button("Названия записей", null);
    private int copyRevision;

    private async void CopyField(BuilderField field, string? text = null, string? bodyText = null)
    {
        int revision = ++copyRevision;
        try
        {
            if (owner.Clipboard == null) throw new InvalidOperationException();
            if (text == null && field.Target == BuilderTarget.Json && field.ValueType is "Array" or "Object")
            {
                var cell = treeFields?.Groups.GetValueOrDefault(BuilderTarget.Body)?.FirstOrDefault();
                var body = bodyText ?? (treeFields?.Fields.GetValueOrDefault(Address.Of(field))?.Original == null
                    ? cell?.Final : cell?.Original)?.Value ?? available.First(f => f.Target == BuilderTarget.Body).Value;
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
        if (field.Name.Length > 0) Command("Копировать имя", field.Target == BuilderTarget.Json ? row.Item?.Key ?? row.Label : field.Name);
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
        tree.ItemTemplate = new FuncDataTemplate<SourceRow>((row, _) => row == null ? null : FieldRow(row));
        tree.SelectionChanged += (_, _) =>
        {
            if (listing) return;
            selectedField = (tree.SelectedItem as SourceRow)?.Value;
            FieldCommands();
            if (preview != null && current.Active != null)
            {
                ClearConditionResults();
                ShowResult();
            }
        };
        var toggleSearch = IconButton("Search", "Поиск по образцу", () =>
        {
            search.IsVisible = !search.IsVisible;
            if (search.IsVisible) search.Focus();
            else search.Text = "";
        });
        AutomationProperties.SetName(onlyChanges, "Только изменения");
        onlyChanges.IsCheckedChanged += (_, _) =>
        {
            if (onlyChanges.IsChecked == true)
            {
                naming = false;
                hiddenGroups.Clear();
                folded.Clear();
            }
            ShowFields();
        };
        AutomationProperties.SetName(recordNames, "Названия записей");
        recordNames.Click += (_, _) =>
        {
            naming = !naming;
            if (naming) onlyChanges.IsChecked = false;
            ShowFields();
        };
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto"), RowSpacing = 4 };
        var copyLabel = Label("Копировать");
        copyValue.Content = Row(new IconGlyph { Kind = "Copy" }, copyLabel);
        var toggles = Columns("*,Auto", recordNames, onlyChanges);
        body.SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Height < 320;
            copyLabel.IsVisible = e.NewSize.Width >= (compact ? 370 : 310);
            recordNames.MaxWidth = Math.Max(30, e.NewSize.Width - 155);
            toggles.IsVisible = e.NewSize.Height >= 216 || naming || onlyChanges.IsChecked == true;
            if (toggleSearch.IsVisible == compact) return;
            toggleSearch.IsVisible = compact;
            search.IsVisible = !compact || !string.IsNullOrEmpty(search.Text);
        };
        toggleSearch.IsVisible = false;
        Add(body, Columns("*,Auto,Auto,Auto", sourceTitle, copyStatus, copyValue, toggleSearch), 0);
        Add(body, search, 1);
        Add(body, toggles, 2);
        Add(body, tree, 3);
        Add(body, fieldCommands, 4);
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
        changeField.IsVisible = sample != null;
        changeField.IsEnabled = available.Count > 0;
        if (sample == null || treeSample != sample || treeStage != current)
        {
            treeFields = null;
            treeSample = null;
            recordLabels.Clear();
            naming = false;
        }
        bool changes = onlyChanges.IsChecked == true;
        string filter = search.Text?.Trim() ?? "";
        bool partial = (IsResponse ? sample?.ResponsePartial : sample?.RequestPartial) == true;
        sourceTitle.Text = IsResponse ? "Образец ответа" : "Образец запроса";
        ToolTip.SetTip(sourceTitle, "Показан общий результат всех подмен на образце.");
        onlyChanges.IsEnabled = sample != null;
        recordNames.IsVisible = treeFields?.Records.Count > 0;
        recordNames.Content = Columns("Auto,*", new IconGlyph { Kind = naming ? "Check" : "Tag", Width = 14, Height = 14 },
            Line(naming ? "Готово" : "Названия записей"));
        recordNames.Classes.Set("primary", naming);
        ToolTip.SetTip(recordNames, naming ? "Завершить выбор полей" : "Выбрать поля для названий записей прямо в дереве");
        List<SourceRow> rows = [];
        bool Includes(BuilderField f) => filter.Length == 0 || FieldLabel(f).Contains(filter,
            StringComparison.OrdinalIgnoreCase) || f.Value.Contains(filter, StringComparison.OrdinalIgnoreCase);
        if (!IsResponse)
        {
            Group(BuilderTarget.Host, "Адрес запроса");
            Group(BuilderTarget.Query, "Параметры URL");
        }
        Group(BuilderTarget.Header, "Заголовки");
        if (partial) rows.Add(new("Тело усечено · без проверки"));
        else if (sample == null) rows.Add(new("Без образца · введите поле вручную"));
        else
        {
            if (treeFields?.Groups.ContainsKey(BuilderTarget.Form) == true) Group(BuilderTarget.Form, "Поля формы");
            if (treeFields?.Groups.ContainsKey(BuilderTarget.Json) == true) Group(BuilderTarget.Json, "Тело · JSON");
            if (treeFields?.Groups.GetValueOrDefault(BuilderTarget.Body)?.FirstOrDefault() is { } body &&
                (!changes || current.Related.ContainsKey(Address.Of(body.Value)) ||
                    !(treeFields.Groups.ContainsKey(BuilderTarget.Json) || treeFields.Groups.ContainsKey(BuilderTarget.Form))))
                Append(body);
        }
        if (rows.Count == 0) rows.Add(new(changes ? "Изменённых полей нет" : "Поле не найдено"));
        listing = true;
        try
        {
            var selection = selectedField;
            var selected = rows.FirstOrDefault(row => row.Value != null &&
                (selection != null ? SameField(selection, row.Value) : current.Active is { } step && Matches(row.Value, step)));
            bool scroll = selected != null && (tree.SelectedItem is not SourceRow { Value: { } was } || !SameField(was, selected.Value!));
            if (tree.ItemsSource is not List<SourceRow> previous || !previous.SequenceEqual(rows))
                tree.ItemsSource = rows;
            tree.SelectedItem = selected;
            if (scroll) tree.ScrollIntoView(selected!);
            if (treeFields != null || sample == null) selectedField = selected?.Value;
        }
        finally { listing = false; }
        FieldCommands();

        void Group(BuilderTarget target, string label)
        {
            var members = treeFields?.Groups.GetValueOrDefault(target) ?? [];
            if (target == BuilderTarget.Host)
                members = [AddressItem(BuilderTarget.Host), AddressItem(BuilderTarget.Path)];
            int count = members.Count(x => x.Changes > 0);
            if (changes && count == 0) return;
            int at = rows.Count;
            bool expanded = filter.Length > 0 || !hiddenGroups.Contains(target);
            rows.Add(new(label, Group: target, Expanded: expanded, Count: members.Count, Changed: count, Draft: current.NewStep != null));
            if (!expanded) return;
            foreach (var item in members) Append(item);
            if (filter.Length > 0 && rows.Count == at + 1) rows.RemoveAt(at);
        }

        TreeField AddressItem(BuilderTarget target)
        {
            if (treeFields?.Groups.GetValueOrDefault(target)?.FirstOrDefault() is { } item) return item;
            var field = new BuilderField(target, target.ToString(), "—", "String", 0, 0);
            return new(field, null) { Original = field, Final = field };
        }

        void Append(TreeField item)
        {
            if (changes && item.Changes == 0) return;
            var field = item.Value;
            string name = item.Index.HasValue ? recordLabels.GetValueOrDefault(field.Name, item.Key) : item.Key;
            bool more = filter.Length > 0 || !folded.Contains(field.Name) &&
                (changes || item.Index == null || item.Index == 0 && expandedRecords.Count == 0 ||
                    expandedRecords.Contains(field.Name) || treeFields!.Fields.Count <= 28);
            int at = rows.Count;
            var row = new SourceRow(name, field, Item: item, Expanded: more, Naming: naming, Draft: current.NewStep != null);
            rows.Add(row);
            if (more)
                foreach (var child in item.Children) Append(child);
            if (rows.Count == at + 1 && !Includes(field) && !(item.Final != null && Includes(item.Final)) &&
                !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) rows.RemoveAt(at);
        }
    }

    private void FieldCommands()
    {
        fieldCommands.Children.Clear();
        copyValue.IsEnabled = sample != null && selectedField != null;
        if (naming)
        {
            fieldCommands.Children.Add(Line("Нажмите значения в дереве для названия записи.", "Muted"));
            return;
        }
        if (selectedField is not { } f)
        {
            fieldCommands.Children.Add(Line(sample == null ? "Выберите образец или введите поле вручную." : "Нажмите значение, чтобы изменить.", "Muted"));
            return;
        }
        var references = current.Steps.Select((s, i) => (s, i)).Where(x => Matches(f, x.s) ||
            current.Related.GetValueOrDefault(Address.Of(f))?.Contains(x.i) == true).Select(x => x.i).ToArray();
        var condition = Button("В условие", () => AddCondition(ConditionField(f)));
        condition.IsEnabled = current.Active != null && sample != null;
        if (current.NewStep is { } draft)
        {
            var target = available.FirstOrDefault(x => SameField(f, x));
            if (target == null || AutomaticHeader(target) || IsTarget(draft, target))
                fieldCommands.Children.Add(condition);
            else
            {
                var use = Button("Сменить поле", () => ChangeTarget(draft, target), primary: true);
                ToolTip.SetTip(use, $"Сменить поле подмены на {FieldLabel(target)}");
                fieldCommands.Children.Add(new WrapPanel { ItemSpacing = 5, LineSpacing = 3, Children = { use, condition } });
            }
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

    private static bool IsTarget(BuilderStep step, BuilderField field) =>
        step.Target == field.Target && MatchesName(field, step.Name) && step.Occurrence == field.Occurrence;

    private async void PickTarget(BuilderTarget? restrict = null)
    {
        if (current.Active is not { } step) return;
        if (await PickField(false, restrict, forTarget: true) is { } field)
            ChangeTarget(step, field);
    }

    private async void ChangeTarget(BuilderStep step, BuilderField field)
    {
        if (disposed || current.Active != step || IsTarget(step, field)) return;
        if (step.Filter != null || step.Conditions.Any(c => c.Source == BuilderSource.Item))
        {
            var panel = new StackPanel { Margin = new Thickness(14), Spacing = 10 };
            var dialog = new Window { Title = "Сменить поле", Width = 440, SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel };
            panel.Children.Add(Note("При смене поля снимутся отбор и условия по полям записи массива. Остальные условия сохранятся."));
            panel.Children.Add(Row(Button("Отмена", () => dialog.Close(false)),
                Button("Сменить поле", () => dialog.Close(true), primary: true)));
            if (!await WindowChrome.ShowDialog<bool>(dialog, owner, "Script") || disposed || current.Active != step) return;
            step.Filter = null;
            step.Conditions.RemoveAll(c => c.Source == BuilderSource.Item);
            if (step.Conditions.Count == 0) step.Mode = BuilderMode.Always;
        }

        pendingScope.Remove(step);
        pinnedRecords.Remove(step);
        step.Target = field.Target;
        step.Name = field.Name;
        if (!Operations(field.Target).Contains(step.Operation))
        {
            step.Operation = BuilderOperation.Set;
            ClearReplacement(step);
        }
        step.Occurrence = step.Operation == BuilderOperation.Add ? 0 : field.Occurrence;
        if (step.Operation != BuilderOperation.Append)
            step.ValueType = Typed(step) ? ReplacementType(field) : "String";
        if (Member(step)?.Index != null && step.Operation == BuilderOperation.Set)
        {
            pendingScope.Add(step);
            advanced = null;
        }
        draftSource = current.NewStep != null ? field : null;
        RevealActive();
        selectedField = field;
        Rebuild(true);
        ShowPreviousValue(step, field, null, current.PreviewIndex);
        formScroll.Offset = default;
        changeField.Focus(NavigationMethod.Tab);
    }

    private async Task<BuilderField?> PickField(bool sent, BuilderTarget? restrict = null, BuilderField[]? records = null,
        bool forTarget = false)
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
            var matches = source.Where(f => (!restrict.HasValue || f.Target == restrict) && (!forTarget || !AutomaticHeader(f)) &&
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
