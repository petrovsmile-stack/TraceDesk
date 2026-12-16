using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed class ToolRuleFields
{
    private readonly TextBox name;
    private readonly TextBox url;
    private readonly ComboBox method;
    private readonly ComboBox mode;
    private readonly StackPanel options = new() { Spacing = 7 };
    private readonly TextBlock summary = Label("");
    private readonly TextBlock title = Label("Правило сопоставления");
    private readonly Button toggle;
    internal CheckBox Enabled { get; }
    internal Control View { get; }
    internal string Name => name.Text?.Trim() ?? "";
    internal string Url => url.Text?.Trim() ?? "";
    internal string MethodValue => (string)method.SelectedItem!;
    internal string MatchKind => MatchModes[mode.SelectedIndex];
    internal event Action? Changed;
    internal (string Name, string Url, string Method, string Match, bool Enabled) Draft =>
        (Name, Url, MethodValue, MatchKind, Enabled.IsChecked == true);

    internal ToolRuleFields(Rule rule, string expression, string matchKind, bool script)
    {
        toggle = Button("Настроить правило", () => ShowOptions(!options.IsVisible));
        toggle.Margin = new Thickness(0, 0, 8, 0);
        toggle.IsVisible = summary.IsVisible = false;
        summary.TextTrimming = global::Avalonia.Media.TextTrimming.CharacterEllipsis;
        name = Input(rule.Name);
        url = Input(expression);
        method = Method(rule.Method);
        method.MinWidth = 80;
        mode = Choices(MatchLabels, MatchLabels[Math.Max(0, Array.IndexOf(MatchModes, matchKind))], "Режим URL");
        Enabled = new CheckBox { Content = "Правило включено", IsChecked = rule.Enabled, VerticalAlignment = VerticalAlignment.Center };
        var fields = new Grid { ColumnDefinitions = new ColumnDefinitions(script ? "*,2*" : "*,Auto"), ColumnSpacing = 10 };
        if (script)
        {
            Add(fields, Field("Название", name), 0);
            Add(fields, Field("URL", url), 0, 1);
        }
        else
        {
            Add(fields, Field("Название правила", name), 0);
            Add(fields, Enabled, 0, 1);
        }
        var hint = Note();
        void SetHint() => hint.Text = MatchKind switch
        {
            "Mask" => "Маска по всему URL. * — любое число символов, ? — один символ.",
            "Regex" => "Регулярное выражение для полного URL.",
            _ => "Полный URL, включая параметры после знака вопроса."
        };
        SetHint();
        var selectors = Row(Label("Метод"), method, mode);
        DockPanel.SetDock(selectors, Dock.Left);
        var matching = new DockPanel { Children = { selectors, hint } };
        hint.Margin = new Thickness(8, 0, 0, 0);
        var form = new StackPanel { Spacing = 7 };
        if (script)
        {
            title.FontWeight = global::Avalonia.Media.FontWeight.SemiBold;
            DockPanel.SetDock(Enabled, Dock.Right);
            DockPanel.SetDock(toggle, Dock.Right);
            DockPanel.SetDock(title, Dock.Left);
            form.Children.Add(new DockPanel { Children = { Enabled, toggle, title, summary } });
            Changed += UpdateSummary;
        }
        options.Children.Add(fields);
        if (!script) options.Children.Add(Field("URL", url));
        options.Children.Add(matching);
        form.Children.Add(options);
        View = script ? Panel(form) : form;
        mode.SelectionChanged += (_, _) => { SetHint(); Changed?.Invoke(); };
        method.SelectionChanged += (_, _) => Changed?.Invoke();
        name.TextChanging += (_, _) => Changed?.Invoke();
        url.TextChanging += (_, _) => Changed?.Invoke();
        Enabled.IsCheckedChanged += (_, _) => Changed?.Invoke();
    }

    internal void UseCompactHeader(bool builder)
    {
        toggle.IsVisible = builder;
        Enabled.Content = builder ? "Включено" : "Правило включено";
        AutomationProperties.SetName(Enabled, "Правило включено");
        if (View is Border panel) panel.Padding = builder ? new Thickness(8, 3) : new Thickness(12, 9);
        title.Text = builder ? "Условия срабатывания правила" : "Правило сопоставления";
        ShowOptions(!builder);
    }

    private void ShowOptions(bool expanded)
    {
        options.IsVisible = expanded;
        summary.IsVisible = !expanded;
        title.IsVisible = expanded;
        toggle.Content = Row(new IconGlyph { Kind = "Settings" }, Label(expanded ? "Свернуть" : "Правило"));
        AutomationProperties.SetName(toggle, expanded ? "Свернуть" : "Настроить правило");
        ToolTip.SetTip(toggle, expanded ? "Свернуть настройки правила" : "Настроить правило");
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        if (!summary.IsVisible) return;
        string prefix = MatchKind == "Exact" ? "" : MatchLabels[mode.SelectedIndex] + "  ·  ";
        summary.Text = $"{prefix}{MethodValue}  {Url}";
        ToolTip.SetTip(summary, $"{Name}\n{MatchLabels[mode.SelectedIndex]}  ·  {MethodValue}  {Url}");
    }

    internal void Apply(Rule rule)
    {
        if (Name.Length == 0 || Url.Length == 0) throw new ArgumentException("Укажите название и URL.");
        rule.Name = Name;
        rule.Method = MethodValue;
        rule.Enabled = Enabled.IsChecked == true;
    }
}

internal sealed class HeaderEditor : Grid
{
    private sealed class Entry(string name, string value)
    {
        public string Name { get; set; } = name;
        public string Value { get; set; } = value;
    }

    private readonly ObservableCollection<Entry> rows;
    private readonly string fieldKind;
    private readonly bool preserveNames;
    private readonly DataGrid table = new() { AutoGenerateColumns = false, SelectionMode = DataGridSelectionMode.Single };
    private TextBox? editingCell;
    private Entry? editingRow;
    private int editingColumn;
    internal event Action? Changed;

    internal HeaderEditor(IEnumerable<Header> headers, string fieldKind = "заголовка", bool preserveNames = false)
    {
        this.fieldKind = fieldKind;
        this.preserveNames = preserveNames;
        RowDefinitions = new RowDefinitions("*,Auto");
        RowSpacing = 6;
        rows = new(headers.Select(header => new Entry(header.Name, header.Value)));
        table.ItemsSource = rows;
        table.Columns.Add(new DataGridTextColumn
        {
            Header = "Имя", Binding = new Binding(nameof(Entry.Name)) { Mode = BindingMode.TwoWay },
            Width = new DataGridLength(1, DataGridLengthUnitType.Star)
        });
        table.Columns.Add(new DataGridTextColumn
        {
            Header = "Значение", Binding = new Binding(nameof(Entry.Value)) { Mode = BindingMode.TwoWay },
            Width = new DataGridLength(2, DataGridLengthUnitType.Star)
        });
        Add(this, table, 0);
        table.PreparingCellForEdit += (_, e) =>
        {
            if (e.EditingElement is not TextBox input || e.Row.DataContext is not Entry row) return;
            editingCell = input;
            editingRow = row;
            editingColumn = table.Columns.IndexOf(e.Column);
            input.TextChanging += CellTextChanged;
        };
        table.CellEditEnded += (_, _) =>
        {
            if (editingCell != null) editingCell.TextChanging -= CellTextChanged;
            editingCell = null;
            editingRow = null;
            Changed?.Invoke();
        };
        var remove = Button("Удалить строку", () =>
        {
            if (table.SelectedItem is not Entry row) return;
            rows.Remove(row);
            Changed?.Invoke();
        });
        remove.IsEnabled = false;
        table.SelectionChanged += (_, _) => remove.IsEnabled = table.SelectedItem is Entry;
        Add(this, Row(Button("+ Строка", () =>
        {
            table.CommitEdit();
            var row = new Entry("", "");
            rows.Add(row);
            table.SelectedItem = row;
            table.ScrollIntoView(row, table.Columns[0]);
            table.CurrentColumn = table.Columns[0];
            table.Focus();
            table.BeginEdit();
        }), remove), 1);
    }

    private void CellTextChanged(object? sender, TextChangingEventArgs e) => Changed?.Invoke();

    internal IEnumerable<Header> Draft() => rows.Select(row =>
    {
        string name = row == editingRow && editingColumn == 0 ? editingCell?.Text ?? "" : row.Name;
        string value = row == editingRow && editingColumn == 1 ? editingCell?.Text ?? "" : row.Value;
        return new Header(preserveNames ? name : name.Trim(), value);
    }).Where(header => !string.IsNullOrWhiteSpace(header.Name) || !string.IsNullOrWhiteSpace(header.Value));

    internal List<Header> Read()
    {
        table.CommitEdit();
        return Values();
    }

    internal List<Header> Values()
    {
        var values = Draft().ToList();
        if (values.Any(header => string.IsNullOrWhiteSpace(header.Name)))
            throw new ArgumentException($"Укажите имя каждого {fieldKind}.");
        return values;
    }

    internal void Reset(IEnumerable<Header> headers)
    {
        table.CancelEdit();
        rows.Clear();
        foreach (var header in headers) rows.Add(new Entry(header.Name, header.Value));
    }
}
