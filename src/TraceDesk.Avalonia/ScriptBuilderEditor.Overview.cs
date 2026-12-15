using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class ScriptBuilderEditor
{
    private sealed record Cell(BuilderField? Original, BuilderField? Final)
    {
        public BuilderField Field => Final ?? Original!;
    }

    private sealed class RecordTable
    {
        public readonly Dictionary<int, Dictionary<string, Cell>> Rows = [];
        public readonly HashSet<string> Fields = [];
    }

    private sealed class SampleDisplay
    {
        public readonly Dictionary<string, RecordTable> Tables = [];
        public readonly List<Cell> Scalars = [];
        public readonly List<Cell> Properties = [];
        public Cell? Body;
    }

    private SampleDisplay? display;
    private string? collection;
    private readonly Dictionary<Button, List<int>> linkedCells = [];
    private readonly Dictionary<int, Button> linkedRows = [];

    private void TrackLinks(Button button, List<int> indices)
    {
        if (indices.Count == 0) return;
        button.AttachedToVisualTree += (_, _) => linkedCells[button] = indices;
        button.DetachedFromVisualTree += (_, _) => linkedCells.Remove(button);
        void Mark(bool active)
        {
            foreach (var id in indices)
                if (linkedRows.TryGetValue(id, out var row))
                    row.BorderThickness = new Thickness(active ? 1 : 0);
        }
        button.PointerEntered += (_, _) => Mark(true);
        button.PointerExited += (_, _) => Mark(false);
    }

    private void TrackRow(Button button, int id)
    {
        linkedRows[id] = button;
        void Mark(bool active)
        {
            foreach (var (cell, ids) in linkedCells)
                if (ids.Contains(id)) cell.BorderThickness = new Thickness(active ? 1 : 0);
        }
        button.PointerEntered += (_, _) => Mark(true);
        button.PointerExited += (_, _) => Mark(false);
    }

    private readonly record struct Address(BuilderTarget Target, string Name, int Occurrence)
    {
        internal static Address Of(BuilderTarget target, string name, int occurrence) =>
            new(target, !Named(target) ? "" : target == BuilderTarget.Header ? name.ToUpperInvariant() : name, occurrence);
        internal static Address Of(BuilderField field) => Of(field.Target, field.Name, field.Occurrence);
    }

    // Work on snapshots only. Keep the table sparse for objects with different sets of keys.
    private static SampleDisplay BuildSample(IReadOnlyList<BuilderField> before, IReadOnlyList<BuilderField> after, CancellationToken token)
    {
        var result = new SampleDisplay();
        var values = new Dictionary<Address, Cell>();
        foreach (var field in before) values[Address.Of(field)] = new(field, null);
        foreach (var field in after)
        {
            var key = Address.Of(field);
            values[key] = new(values.GetValueOrDefault(key)?.Original, field);
        }
        foreach (var cell in values.Values)
        {
            token.ThrowIfCancellationRequested();
            var field = cell.Field;
            if (field.Target == BuilderTarget.Body) result.Body = cell;
            else if (field.Target is not (BuilderTarget.Json or BuilderTarget.Form)) result.Properties.Add(cell);
            else if (field.ValueType is not ("Object" or "Array"))
            {
                if (field.Target == BuilderTarget.Json && ScriptBuilder.ArrayMember(field.Name) is { Index: int index } part)
                {
                    if (!result.Tables.TryGetValue(part.Collection, out var table))
                        result.Tables.Add(part.Collection, table = new());
                    if (!table.Rows.TryGetValue(index, out var row)) table.Rows.Add(index, row = []);
                    table.Fields.Add(part.Field);
                    row[part.Field] = cell;
                }
                else result.Scalars.Add(cell);
            }
        }
        return result;
    }

    private MenuFlyout AddMenu()
    {
        var menu = new MenuFlyout();
        foreach (var stage in new[] { request, response })
        {
            string side = stage == request ? "запроса" : "ответа";
            void Entry(string text, BuilderTarget target, BuilderOperation operation)
            {
                var item = new MenuItem { Header = text };
                item.Click += (_, _) =>
                {
                    if (current.NewStep != null) return;
                    current = stage;
                    available = prepared = [];
                    collection = null;
                    Begin(null, target, operation);
                };
                menu.Items.Add(item);
            }
            if (stage == response) menu.Items.Add(new Separator());
            Entry("Новый заголовок " + side, BuilderTarget.Header, BuilderOperation.Add);
            if (stage == request)
            {
                Entry("Новый параметр URL", BuilderTarget.Query, BuilderOperation.Add);
                Entry("Изменить Host", BuilderTarget.Host, BuilderOperation.Set);
                Entry("Изменить Path", BuilderTarget.Path, BuilderOperation.Set);
            }
            Entry("Новое поле JSON " + side, BuilderTarget.Json, BuilderOperation.Add);
            Entry("Новое поле формы " + side, BuilderTarget.Form, BuilderOperation.Add);
            Entry("Тело " + side + " целиком", BuilderTarget.Body, BuilderOperation.Set);
            Entry("Ввести вручную · " + (stage == request ? "запрос" : "ответ"), BuilderTarget.Json, BuilderOperation.Set);
        }
        return menu;
    }

    private static Button Flat(Control content, string label, Action? clicked = null)
    {
        var button = Button(label, clicked);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = new Thickness(7, 2);
        button.Background = Brushes.Transparent;
        button.BorderThickness = new Thickness(0);
        button.Bind(global::Avalonia.Controls.Button.BorderBrushProperty, new DynamicResourceExtension("Accent"));
        button.Content = content;
        AutomationProperties.SetName(button, label);
        return button;
    }

    private static string CellValue(BuilderField? field) => field switch
    {
        null => "удалено",
        { Value: "" } => "«»",
        { Value: "null", ValueType: "String" } => "«null»",
        _ => Short(field.Value, 140)
    };

    private Control ValueButton(Cell cell, string? caption = null)
    {
        var field = cell.Field;
        bool automatic = field.Target == BuilderTarget.Header &&
            field.Name.ToLowerInvariant() is "content-length" or "content-encoding" or "transfer-encoding";
        var ids = current.Related.GetValueOrDefault(Address.Of(field));
        bool multiple = ids?.Count > 1;
        string name = FieldLabel(field);
        string now = CellValue(cell.Final);
        bool changed = cell.Original != cell.Final;
        string value = changed && cell.Original != null ? CellValue(cell.Original) + " → " + now : now;
        var text = Line((caption != null ? caption + "  ·  " : "") + value +
            (automatic ? "  ·  авто" : multiple ? $"  ×{ids!.Count}" : ""),
            changed ? "SelectionInk" : field.ValueType == "Null" ? "Muted" : "Ink");
        if (changed) text.FontWeight = FontWeight.SemiBold;
        var button = Flat(text, "Значение · " + name);
        if (ids != null) TrackLinks(button, ids);
        if (changed) button.Bind(BackgroundProperty, new DynamicResourceExtension("Selection"));
        ToolTip.SetTip(button, name + "\n" + Short(value, 400) + (multiple ? "\nВыберите подмену для редактирования" : ""));
        string? bodyText = (cell.Final == null ? display?.Body?.Original : display?.Body?.Final)?.Value;
        var key = field.Target == BuilderTarget.Json ? ScriptBuilder.JsonFieldName(field.Name) : field.Name;
        var menu = FieldMenu(new SourceRow(key), field, bodyText);
        var extra = new MenuItem { Header = "Добавить отдельную подмену" };
        extra.Click += (_, _) => Begin(field, fromTable: true);
        menu.Items.Add(extra);
        button.ContextMenu = menu;
        if (automatic)
        {
            menu.Items.Remove(extra);
            ToolTip.SetTip(button, name + " · заголовок зависит от тела сообщения. Нажмите, чтобы скопировать.");
            button.Click += (_, _) => CopyField(field);
            return button;
        }
        button.KeyDown += (_, e) =>
        {
            if (e.Key != Key.C || e.KeyModifiers != (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)) return;
            CopyField(field, bodyText: bodyText);
            e.Handled = true;
        };
        if (multiple)
        {
            var flyout = new MenuFlyout();
            foreach (var index in ids!)
            {
                var step = current.Steps[index];
                var item = new MenuItem { Header = $"№ {index + 1} · {Short(Formula(step))} · {Short(Results?[index].After)}" };
                item.Click += (_, _) => SelectStep(index);
                flyout.Items.Add(item);
            }
            var add = new MenuItem { Header = "Добавить отдельную подмену" };
            add.Click += (_, _) => Begin(field, fromTable: true);
            flyout.Items.Add(add);
            button.Flyout = flyout;
        }
        else button.Click += (_, _) =>
        {
            if (ids?.Count == 1) SelectStep(ids[0]);
            else Begin(field, fromTable: true);
        };
        return button;
    }

    private void ShowOverview()
    {
        if (sample == null)
        {
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Spacing = 9 };
            empty.Children.Add(Heading("Выберите образец из журнала или добавьте подмену вручную"));
            empty.Children.Add(Row(Button("Выбрать образец…", ChooseSample, primary: true),
                Button("Ввести вручную", () => Begin(null))));
            sampleContent.Content = Pane(empty);
            return;
        }
        if (display == null)
        {
            sampleContent.Content = Note("Проверка на образце…");
            return;
        }
        var header = new StackPanel { Spacing = 3 };
        if (!IsResponse)
        {
            Strip(BuilderTarget.Host, "Адрес", null);
            Strip(BuilderTarget.Query, "Параметры URL", "Параметр URL");
        }
        Strip(BuilderTarget.Header, "Заголовки", "Заголовок");
        var panel = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 4 };
        Add(panel, header, 0);
        var showBody = Button("Целиком", () =>
        {
            if (current.Related.GetValueOrDefault(Address.Of(BuilderTarget.Body, "", 0)) is { Count: 1 } indices)
                SelectStep(indices[0]);
            else Begin(display.Body?.Field, BuilderTarget.Body);
        });
        var titles = display.Tables.Keys.ToList();
        bool other = display.Scalars.Count != 0;
        if (collection == null || !titles.Contains(collection)) collection = titles.FirstOrDefault();
        var heading = Heading(IsResponse ? "Тело ответа" : "Тело запроса");
        var title = Row(heading);
        var body = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch };
        var detail = Line("", "Muted");
        if (titles.Count + (other ? 1 : 0) > 1)
        {
            var labels = titles.Select(s => s.Length == 0 ? "Корневой массив" : s).ToList();
            if (other) labels.Add("Остальные поля");
            var select = Choices(labels.ToArray(), labels[0], "Массив образца");
            select.MaxWidth = 210;
            select.SelectedIndex = titles.IndexOf(collection!);
            select.SelectionChanged += (_, _) =>
            {
                collection = titles.ElementAtOrDefault(select.SelectedIndex);
                Body();
            };
            title.Children.Add(select);
        }
        header.Children.Add(Columns("Auto,*,Auto", title, detail, showBody));
        Add(panel, body, 1);
        Body();
        sampleContent.Content = Pane(panel);

        void Body()
        {
            if (collection != null && display.Tables.TryGetValue(collection, out var table))
            {
                detail.Text = $"JSON · записей {table.Rows.Count}  ·  " + (table.Fields.Count > 128
                    ? "Первые 128 столбцов · остальные доступны через «Найти поле»" : "Нажмите значение, чтобы изменить");
                body.Content = RecordsGrid(table);
            }
            else
            {
                bool partial = IsResponse ? sample.ResponsePartial : sample.RequestPartial;
                detail.Text = partial ? "Тело усечено · без проверки" : "Нажмите значение, чтобы изменить";
                var items = display.Scalars;
                if (items.Count == 0 && display.Body != null) items = [display.Body];
                body.Content = new ListBox
                {
                    Classes = { "pauseList" }, ItemsSource = items,
                    ItemTemplate = new FuncDataTemplate<Cell>((cell, _) => cell == null ? null :
                        Columns("1*,2*", Line(FieldLabel(cell.Field), "TreeKey"), ValueButton(cell)))
                };
            }
        }

        void Strip(BuilderTarget target, string label, string? add)
        {
            var group = display.Properties.Where(c => c.Field.Target == target ||
                target == BuilderTarget.Host && c.Field.Target == BuilderTarget.Path).ToArray();
            int n = Math.Min(group.Length, target == BuilderTarget.Host || !narrow ? 2 : 1);
            var line = new Grid { ColumnSpacing = 4 };
            for (int i = 0; i < n; i++)
            {
                line.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
                var f = group[i].Field;
                string name = f.Occurrence == 1 && group.Any(c => c.Field.Occurrence > 1 && MatchesName(c.Field, f.Name))
                    ? f.Name + " [1]" : FieldLabel(f);
                if (f.Target is BuilderTarget.Host or BuilderTarget.Path) name = f.Name;
                Add(line, ValueButton(group[i], name), 0, i);
            }
            if (group.Length == 0) line.Children.Add(Line("Нет полей", "Muted"));
            var more = Button($"Ещё {group.Length - n}…", () => OpenFields(target));
            more.IsVisible = n < group.Length;
            var create = Button(add ?? "", () => Begin(null, target, BuilderOperation.Add), icon: "Add");
            create.IsVisible = add != null;
            header.Children.Add(Columns("120,*,Auto,Auto", Heading(label), line, more, create));
        }
    }

    private DataGrid RecordsGrid(RecordTable table)
    {
        var grid = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, HeadersVisibility = DataGridHeadersVisibility.Column,
            CanUserSortColumns = false, CanUserReorderColumns = false, CanUserResizeColumns = true,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, RowHeight = 32, ColumnHeaderHeight = 30
        };
        AutomationProperties.SetName(grid, "Записи образца");
        grid.Bind(BackgroundProperty, new DynamicResourceExtension("Surface"));
        grid.Bind(DataGrid.HorizontalGridLinesBrushProperty, new DynamicResourceExtension("Line"));
        foreach (string key in table.Fields.Take(128))
        {
            grid.Columns.Add(new DataGridTemplateColumn
            {
                Header = key, Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                MinWidth = Math.Clamp(key.Length * 8 + 30, 106, 250),
                CellTemplate = new FuncDataTemplate<Dictionary<string, Cell>>((row, _) =>
                    row != null && row.TryGetValue(key, out var cell) ? ValueButton(cell) : Line("—", "Muted"))
            });
        }
        grid.ItemsSource = table.Rows.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToArray();
        return grid;
    }
}
