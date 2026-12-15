using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal enum RuleTool { Breakpoints, Maps, Scripts, Delays }

internal sealed class ToolRuleList : Grid
{
    private readonly DataGrid table = new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal
    };
    private readonly CheckBox toolSwitch = new();
    private readonly TextBlock status = Note();
    private readonly RuleEngine engine;
    private readonly RuleTool kind;

    private static readonly DataFormat<string> ScriptIdFormat = DataFormat.CreateStringApplicationFormat("TraceDesk-ScriptId");

    internal ToolRuleList(RuleEngine engine, RuleTool kind, Action<Rule?> edit)
    {
        this.engine = engine;
        this.kind = kind;
        Margin = new Thickness(12, 8);
        RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto");
        RowSpacing = 6;
        toolSwitch.Content = kind switch
        {
            RuleTool.Breakpoints => "Включить брейкпоинты",
            RuleTool.Maps => "Включить локальную подмену",
            RuleTool.Delays => "Включить задержку",
            _ => "Выполнять скрипты"
        };
        toolSwitch.Click += (_, _) => Save(set => SetToolEnabled(set, kind, toolSwitch.IsChecked == true));
        Add(this, new StackPanel
        {
            Spacing = 4,
            Children = { toolSwitch, new ToolDisabledWarning(engine, kind, set => Rules(set, kind).Any(rule => rule.Enabled)) }
        }, 0);

        var editButton = Button("Изменить", () => { if (table.SelectedItem is Rule rule) edit(rule); }, icon: "Edit");
        var toggleButton = Button("Вкл. / выкл.", () => { if (table.SelectedItem is Rule rule) SetEnabled(rule, !rule.Enabled); }, icon: "Check");
        var deleteButton = Button("Удалить", () => { if (table.SelectedItem is Rule rule) Remove(rule); }, icon: "Clear");
        var actions = Row(Button("Создать", () => edit(null), icon: "Add"), editButton, toggleButton, deleteButton);
        Add(this, actions, 1);
        Add(this, table, 2);
        Add(this, status, 3);

        table.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Вкл.",
            Width = new DataGridLength(52),
            SortMemberPath = nameof(Rule.Enabled),
            CellTemplate = new FuncDataTemplate<Rule>((rule, _) =>
            {
                var check = new CheckBox { HorizontalAlignment = HorizontalAlignment.Center };
                check.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(Rule.Enabled)) { Mode = BindingMode.OneWay });
                AutomationProperties.SetName(check, "Правило включено");
                check.Click += (_, _) => { if (check.DataContext is Rule row) SetEnabled(row, check.IsChecked == true); };
                return check;
            })
        });
        Column("Название", nameof(Rule.Name), new DataGridLength(240));
        Column("Метод", nameof(Rule.Method), new DataGridLength(80));
        switch (kind)
        {
            case RuleTool.Breakpoints:
                Column("Адрес", nameof(BreakpointRule.Address), new DataGridLength(1, DataGridLengthUnitType.Star));
                Column("Этап", nameof(BreakpointRule.Stage), new DataGridLength(85));
                break;
            case RuleTool.Maps:
                Column("URL", nameof(MapRule.UrlExpression), new DataGridLength(1, DataGridLengthUnitType.Star));
                Column("Статус", nameof(MapRule.Status), new DataGridLength(80));
                break;
            case RuleTool.Delays:
                Column("URL", nameof(DelayRule.UrlExpression), new DataGridLength(1, DataGridLengthUnitType.Star));
                Column("Задержка, мс", nameof(DelayRule.DelayMs), new DataGridLength(110));
                break;
            case RuleTool.Scripts:
                Column("Условие", nameof(ScriptRule.MatchKind), new DataGridLength(100));
                Column("URL", nameof(ScriptRule.Pattern), new DataGridLength(1, DataGridLengthUnitType.Star));
                var duplicate = Button("Дублировать", () => { if (table.SelectedItem is ScriptRule script) Duplicate(script); }, icon: "Copy");
                duplicate.IsEnabled = false;
                table.SelectionChanged += (_, _) => duplicate.IsEnabled = table.SelectedItem is ScriptRule;
                actions.Children.Add(duplicate);
                InstallScriptReorder();
                break;
        }
        table.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual control && control.GetSelfAndVisualAncestors().Any(item => item is CheckBox)) return;
            if (RowAt(e.Source)?.DataContext is Rule rule) edit(rule);
        };
        table.SelectionChanged += (_, _) =>
            editButton.IsEnabled = toggleButton.IsEnabled = deleteButton.IsEnabled = table.SelectedItem is Rule;
        Refresh(engine.Read());
        editButton.IsEnabled = toggleButton.IsEnabled = deleteButton.IsEnabled = table.SelectedItem is Rule;
    }

    internal static string Title(RuleTool kind) => kind switch
    {
        RuleTool.Breakpoints => "Брейкпоинты", RuleTool.Maps => "Локальная подмена", RuleTool.Delays => "Задержка", _ => "Скрипты"
    };

    internal static bool ToolEnabled(RuleSet set, RuleTool kind) => kind switch
    {
        RuleTool.Breakpoints => set.BreakpointsEnabled, RuleTool.Maps => set.MapsEnabled, RuleTool.Delays => set.DelaysEnabled, _ => set.ScriptsEnabled
    };

    internal static void SetToolEnabled(RuleSet set, RuleTool kind, bool enabled)
    {
        switch (kind)
        {
            case RuleTool.Breakpoints: set.BreakpointsEnabled = enabled; break;
            case RuleTool.Maps: set.MapsEnabled = enabled; break;
            case RuleTool.Delays: set.DelaysEnabled = enabled; break;
            case RuleTool.Scripts: set.ScriptsEnabled = enabled; break;
        }
    }

    internal static IEnumerable<Rule> Rules(RuleSet set, RuleTool kind) => kind switch
    {
        RuleTool.Breakpoints => set.Breakpoints, RuleTool.Maps => set.Maps, RuleTool.Delays => set.Delays, _ => set.Scripts
    };

    internal void Refresh(RuleSet set, string? selected = null)
    {
        selected ??= (table.SelectedItem as Rule)?.Id;
        var rows = Rules(set, kind).ToArray();
        toolSwitch.IsChecked = ToolEnabled(set, kind);
        table.ItemsSource = rows;
        table.SelectedItem = rows.FirstOrDefault(row => row.Id == selected) ?? rows.FirstOrDefault();
    }

    private void Column(string title, string property, DataGridLength width) => table.Columns.Add(new DataGridTextColumn
    {
        Header = title, Binding = new Binding(property), Width = width
    });

    private void SetEnabled(Rule row, bool enabled) => Save(set =>
    {
        var current = Rules(set, kind).FirstOrDefault(candidate => candidate.Id == row.Id)
            ?? throw new InvalidOperationException("Правило удалено из списка.");
        current.Enabled = enabled;
    }, row.Id);

    private void Remove(Rule row) => Save(set =>
    {
        switch (kind)
        {
            case RuleTool.Breakpoints: set.Breakpoints.RemoveAll(item => item.Id == row.Id); break;
            case RuleTool.Maps: set.Maps.RemoveAll(item => item.Id == row.Id); break;
            case RuleTool.Delays: set.Delays.RemoveAll(item => item.Id == row.Id); break;
            case RuleTool.Scripts: set.Scripts.RemoveAll(item => item.Id == row.Id); break;
        }
    });

    private void Duplicate(ScriptRule row)
    {
        string id = Guid.NewGuid().ToString("N");
        Save(set =>
        {
            var source = set.Scripts.Single(item => item.Id == row.Id);
            set.Scripts.Add(new ScriptRule
            {
                Id = id, Name = source.Name + " (копия)", Enabled = source.Enabled, Method = source.Method,
                Pattern = source.Pattern, MatchKind = source.MatchKind, Format = source.Format,
                ProxymanRequest = source.ProxymanRequest, ProxymanResponse = source.ProxymanResponse,
                RequestCode = source.RequestCode, ResponseCode = source.ResponseCode, ProxymanCode = source.ProxymanCode,
                BuilderVersion = source.BuilderVersion, RequestSteps = ScriptBuilderEditor.Copy(source.RequestSteps),
                ResponseSteps = ScriptBuilderEditor.Copy(source.ResponseSteps)
            });
        }, id);
    }

    private static DataGridRow? RowAt(object? source) =>
        (source as Visual)?.GetSelfAndVisualAncestors().OfType<DataGridRow>().FirstOrDefault();

    private void InstallScriptReorder()
    {
        Point start = default;
        string? dragged = null;
        string? localDrag = null;
        table.AddHandler(PointerPressedEvent, (_, e) =>
        {
            dragged = null;
            if (!e.GetCurrentPoint(table).Properties.IsLeftButtonPressed ||
                e.Source is Visual visual && visual.GetSelfAndVisualAncestors().Any(item => item is CheckBox)) return;
            start = e.GetPosition(table);
            dragged = (RowAt(e.Source)?.DataContext as ScriptRule)?.Id;
        }, RoutingStrategies.Tunnel);
        table.PointerReleased += (_, _) => dragged = null;
        table.PointerMoved += async (_, e) =>
        {
            var position = e.GetPosition(table);
            if (dragged == null || !e.GetCurrentPoint(table).Properties.IsLeftButtonPressed ||
                Math.Abs(position.X - start.X) + Math.Abs(position.Y - start.Y) < 8) return;
            localDrag = dragged;
            dragged = null;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(ScriptIdFormat, localDrag));
            try { await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move); }
            catch (Exception ex) when (IsEditableError(ex)) { Message(status, ErrorText(ex), "Error"); }
            finally { localDrag = null; }
        };
        DragDrop.SetAllowDrop(table, true);
        DragDrop.AddDragOverHandler(table, (_, e) =>
        {
            e.DragEffects = localDrag != null && e.DataTransfer.Formats.Contains(ScriptIdFormat)
                ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        });
        DragDrop.AddDropHandler(table, (_, e) =>
        {
            if (localDrag is not { } id || !e.DataTransfer.Formats.Contains(ScriptIdFormat)) return;
            var target = (RowAt(e.Source)?.DataContext as ScriptRule)?.Id;
            if (target == id) return;
            Save(set =>
            {
                int from = set.Scripts.FindIndex(item => item.Id == id);
                int to = target == null ? set.Scripts.Count - 1 : set.Scripts.FindIndex(item => item.Id == target);
                if (from < 0 || to < 0) return;
                var item = set.Scripts[from];
                set.Scripts.RemoveAt(from);
                set.Scripts.Insert(to, item);
            }, id);
            e.Handled = true;
        });
    }

    private void Save(Action<RuleSet> change, string? selected = null)
    {
        try
        {
            var set = engine.Read();
            change(set);
            engine.Save(set);
            Message(status, "");
        }
        catch (Exception ex) when (IsEditableError(ex)) { Message(status, ErrorText(ex), "Error"); }
        Refresh(engine.Read(), selected);
    }
}
