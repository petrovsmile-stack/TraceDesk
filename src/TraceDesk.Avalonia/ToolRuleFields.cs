using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed class ToolRuleFields
{
    internal const string NewMatchKind = "Mask";
    internal static StackPanel Selector(string label, ComboBox combo)
    {
        combo.Bind(ComboBox.BorderBrushProperty, new DynamicResourceExtension("InputLine"));
        combo.MinHeight = 31;
        return Field(label, combo);
    }

    private readonly TextBox name;
    private readonly TextBox url;
    private readonly ComboBox method;
    private readonly ComboBox mode;
    private readonly string[] modes;
    private readonly StackPanel options = new() { Spacing = 7 };
    private readonly TextBlock summary = Label("");
    private readonly TextBlock title = Label("");
    internal void SetHeading(string text) => title.Text = text;
    private readonly Button toggle;
    internal CheckBox Enabled { get; }
    internal Control View { get; }
    internal string Name => name.Text?.Trim() ?? "";
    internal string Url => url.Text?.Trim() ?? "";
    internal string MethodValue => (string)method.SelectedItem!;
    internal string MatchKind => modes[mode.SelectedIndex];
    internal event Action? Changed;
    internal (string Name, string Url, string Method, string Match, bool Enabled) Draft =>
        (Name, Url, MethodValue, MatchKind, Enabled.IsChecked == true);

    internal ToolRuleFields(Rule rule, string expression, string matchKind, string? heading = null,
        Control? setting = null, TextBox? legacyHost = null)
    {
        bool script = rule is ScriptRule;
        bool dialog = rule is DelayRule or BreakpointRule;
        toggle = Button("Настроить правило", () => ShowOptions(!options.IsVisible));
        toggle.Margin = new Thickness(0, 0, 8, 0);
        toggle.IsVisible = summary.IsVisible = false;
        summary.TextTrimming = global::Avalonia.Media.TextTrimming.CharacterEllipsis;
        name = Input(rule.Name);
        url = Input(expression);
        method = rule is CacheRule ? Choices(["ANY", "GET", "HEAD"], rule.Method, "Метод") : Method(rule.Method);
        method.MinWidth = 80;
        modes = rule is CacheRule ? [.. MatchModes, "Host"] : MatchModes;
        string[] labels = rule is CacheRule ? [.. MatchLabels, "Хост"] : MatchLabels;
        mode = Choices(labels, labels[Math.Max(0, Array.IndexOf(modes, matchKind))], "Режим URL");
        Enabled = new CheckBox { Content = "Правило включено", IsChecked = rule.Enabled, VerticalAlignment = VerticalAlignment.Center };
        SetHeading(heading ?? "Условия срабатывания");
        title.FontWeight = global::Avalonia.Media.FontWeight.SemiBold;
        title.FontSize = 15;
        DockPanel.SetDock(Enabled, Dock.Right);
        DockPanel.SetDock(toggle, Dock.Right);
        DockPanel.SetDock(title, Dock.Left);
        var header = new DockPanel { Children = { Enabled, toggle, title, summary } };
        var nameField = Field(script ? "Название" : "Название правила", name);
        var selectors = new Grid { ColumnSpacing = 12 };
        if (dialog) options.Children.Add(nameField);
        else AddField(nameField, GridLength.Star);
        AddField(Selector("Метод", method), new GridLength(dialog ? 110 : 98));
        if (legacyHost != null) AddField(Field("Хост", legacyHost), GridLength.Star);
        else AddField(Selector("Режим URL", mode), dialog ? new GridLength(1.35, GridUnitType.Star) : GridLength.Auto);
        if (setting != null) AddField(setting, dialog ? GridLength.Star : new GridLength(116));
        void AddField(Control field, GridLength width)
        {
            int column = selectors.ColumnDefinitions.Count;
            selectors.ColumnDefinitions.Add(new ColumnDefinition(width));
            Add(selectors, field, 0, column);
        }
        mode.MinWidth = 212;
        options.Children.Add(selectors);
        var address = Field(legacyHost == null ? "URL" : "Путь", url);
        options.Children.Add(address);
        var hint = Note();
        void SetHint()
        {
            if (rule is CacheRule)
            {
                string caption = MatchKind == "Host" ? "Хост" : "URL";
                ((TextBlock)address.Children[0]).Text = caption;
                AutomationProperties.SetName(url, caption);
            }
            url.Watermark = MatchKind == "Host" ? "api.example.com" :
                MatchKind == "Mask" ? "https://api.example.com/orders/*" : "https://api.example.com/orders";
            hint.Text = MatchKind switch
            {
                "Host" => "Укажите хост без порта и пути. Поддомены нужно добавить отдельно.",
                "Mask" => "В маске * заменяет любое число символов, а ? — один символ.",
                "Regex" => "Регулярное выражение проверяется по полному URL.",
                _ => "Укажите полный URL, включая параметры после знака вопроса."
            };
        }
        if (legacyHost == null)
        {
            SetHint();
            options.Children.Add(hint);
        }
        var form = new StackPanel { Spacing = 8, Children = { header, options } };
        var panel = Panel(form, "Surface");
        View = panel;
        if (script)
        {
            toggle.IsVisible = true;
            Enabled.Content = "Включено";
            AutomationProperties.SetName(Enabled, "Правило включено");
            panel.Padding = new Thickness(8, 3);
            summary.Margin = new Thickness(0, 0, 8, 0);
            title.TextTrimming = global::Avalonia.Media.TextTrimming.CharacterEllipsis;
            Changed += UpdateSummary;
            ShowOptions(false);
        }
        mode.SelectionChanged += (_, _) => { SetHint(); Changed?.Invoke(); };
        method.SelectionChanged += (_, _) => Changed?.Invoke();
        name.TextChanging += (_, _) => Changed?.Invoke();
        url.TextChanging += (_, _) => Changed?.Invoke();
        Enabled.IsCheckedChanged += (_, _) => Changed?.Invoke();
    }

    private void ShowOptions(bool expanded)
    {
        options.IsVisible = expanded;
        summary.IsVisible = !expanded;
        title.MaxWidth = expanded ? double.PositiveInfinity : 180;
        title.Margin = new Thickness(0, 0, 12, 0);
        if (expanded)
        {
            title.Text = "Условия срабатывания";
            ToolTip.SetTip(title, null);
        }
        toggle.Content = Row(new IconGlyph { Kind = "Settings" }, Label(expanded ? "Свернуть" : "Правило"));
        AutomationProperties.SetName(toggle, expanded ? "Свернуть" : "Настроить правило");
        ToolTip.SetTip(toggle, expanded ? "Свернуть настройки правила" : "Настроить правило");
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        if (!summary.IsVisible) return;
        title.Text = Name;
        ToolTip.SetTip(title, Name);
        summary.Text = $"{MethodValue}  ·  {MatchLabels[mode.SelectedIndex]}  ·  {Url}";
        ToolTip.SetTip(summary, $"{Name}\n{MatchLabels[mode.SelectedIndex]}  ·  {MethodValue}  {Url}");
    }

    internal void Apply(Rule rule)
    {
        if (Name.Length == 0 || Url.Length == 0)
            throw new ArgumentException(MatchKind == "Host" ? "Укажите название и хост." : "Укажите название и URL.");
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
