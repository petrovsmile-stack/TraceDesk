using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace TraceDesk.Desktop;

internal static class Ui
{
    public static FontFamily Mono => (FontFamily)Application.Current.FindResource("CodeFont");
    public static Brush Muted => (Brush)Application.Current.FindResource("Muted");
    public static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static Button Button(string label, Action action)
    {
        var button = new Button { Content = label };
        button.Click += (_, _) => action();
        return button;
    }

    public static Button Button(IconKind icon, string label, Action action)
    {
        var button = Button(label, action);
        IconGlyph.SetKind(button, icon);
        return button;
    }

    public static Button Primary(Button button)
    {
        button.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        button.MinWidth = 100;
        return button;
    }

    public static Button AsyncButton(string label, Func<Task> action)
    {
        var button = new Button { Content = label };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await action(); }
            catch (Exception error) { Error(Window.GetWindow(button), error.Message); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }

    public static Button AsyncButton(IconKind icon, string label, Func<Task> action)
    {
        var button = AsyncButton(label, action);
        IconGlyph.SetKind(button, icon);
        return button;
    }

    public static void Error(Window? owner, string message)
    {
        if (owner?.IsLoaded == true) MessageBox.Show(owner, message, "TraceDesk", MessageBoxButton.OK, MessageBoxImage.Warning);
        else MessageBox.Show(message, "TraceDesk", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public static TextBox Text(string value = "", bool multiline = false, bool readOnly = false)
    {
        var box = new TextBox { Text = value, AcceptsReturn = multiline, AcceptsTab = multiline && !readOnly, IsReadOnly = readOnly,
            FontFamily = multiline ? Mono : (FontFamily)Application.Current.FindResource("UiFont"),
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden,
            Margin = new Thickness(2) };
        if (multiline)
        {
            box.SetResourceReference(TextBox.TextWrappingProperty,"DataTextWrapping");
            box.SetResourceReference(TextBox.HorizontalScrollBarVisibilityProperty,"DataHorizontalScroll");
        }
        return box;
    }

    public static ComboBox Choices(IEnumerable<string> choices, string selected)
    {
        var box = new ComboBox { ItemsSource = choices.ToArray(), SelectedItem = selected, Margin = new Thickness(2), MinWidth = 75, VerticalContentAlignment = VerticalAlignment.Center };
        return box;
    }

    public static void Field(Panel parent, string title, UIElement control)
    {
        var label = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(3, 8, 2, 3) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        parent.Children.Add(label);
        parent.Children.Add(control);
    }

    public static DockPanel Shell(Window owner, string title, out Window window, double width = 780, double height = 600, bool wrapControl = false)
    {
        var workArea = SystemParameters.WorkArea;
        window = new Window { Owner = owner, Title = title, Width = Math.Min(width, workArea.Width),
            Height = Math.Min(height, workArea.Height), MinWidth = Math.Min(width, 420),
            MinHeight = Math.Min(height, 260), WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var root = new DockPanel { Margin = new Thickness(16, 10, 16, 14) };
        window.Content = root;
        CheckBox? toggle = null;
        if (wrapControl)
        {
            toggle=new CheckBox { Content="Перенос строк", HorizontalAlignment=HorizontalAlignment.Right, Margin=new Thickness(2) };
            Dock(root,toggle,System.Windows.Controls.Dock.Top);
        }
        MainWindow.SetUpEditorWindow(window,toggle);
        return root;
    }

    public static void Dock(DockPanel parent, UIElement element, Dock edge)
    {
        DockPanel.SetDock(element, edge);
        parent.Children.Add(element);
    }

    public static TextBlock HelpText(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(3, 4, 3, 8)
    };

    public static string? Ask(Window owner, string title, string initial, bool multi = false, string? help = null)
    {
        var layout = Shell(owner, title, out var window, 520, (multi ? 370 : 170) + (help is null ? 0 : 95),wrapControl:multi);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = Button("Отмена", () => window.DialogResult = false);
        cancel.IsCancel = true;
        var save = Primary(Button("Сохранить", () => window.DialogResult = true));
        save.IsDefault = !multi;
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        Dock(layout, buttons, System.Windows.Controls.Dock.Bottom);
        if (help is not null) Dock(layout, HelpText(help), System.Windows.Controls.Dock.Top);
        var input = Text(initial, multi);
        input.VerticalAlignment = multi ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        layout.Children.Add(input);
        window.Loaded += (_, _) => input.Focus();
        return window.ShowDialog() == true ? input.Text : null;
    }

    public static string FormatJson(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return JsonSerializer.Serialize(doc.RootElement, Pretty);
    }

    public static string PrettyBody(string text)
    {
        if (text.Length > JsonTextView.ColorLimit) return text;
        try { return FormatJson(text); } catch (JsonException) { return text; }
    }
}

internal sealed class PairRow
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}

internal sealed class PairEditor : DockPanel
{
    private readonly ObservableCollection<PairRow> rows = [];
    private readonly DataGrid table;
    public event Action? Changed;

    public PairEditor()
    {
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal };
        table = new DataGrid { ItemsSource = rows, IsReadOnly = false, CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Single,
            RowHeight=double.NaN, MinRowHeight=31 };
        table.Columns.Add(Column("Имя", nameof(PairRow.Key), 1));
        table.Columns.Add(Column("Значение", nameof(PairRow.Value), 2));
        toolbar.Children.Add(Ui.Button("+ Строка", () => { var row = new PairRow(); rows.Add(row); table.SelectedItem = row; table.ScrollIntoView(row); }));
        toolbar.Children.Add(Ui.Button("Удалить строку", () => { if (table.SelectedItem is PairRow row) { rows.Remove(row); Changed?.Invoke(); } }));
        Ui.Dock(this, toolbar, System.Windows.Controls.Dock.Bottom);
        Children.Add(table);
        table.CellEditEnding += (_, _) => Dispatcher.InvokeAsync(() => Changed?.Invoke());
    }

    private static DataGridTextColumn Column(string label, string field, double size)
    {
        var view=new Style(typeof(TextBlock),DataGridTextColumn.DefaultElementStyle);
        view.Setters.Add(new Setter(TextBlock.TextWrappingProperty,new DynamicResourceExtension("DataTextWrapping")));
        var edit=new Style(typeof(TextBox),DataGridTextColumn.DefaultEditingElementStyle);
        edit.Setters.Add(new Setter(TextBox.TextWrappingProperty,new DynamicResourceExtension("DataTextWrapping")));
        return new DataGridTextColumn { Header=label,Width=new DataGridLength(size,DataGridLengthUnitType.Star),
            ElementStyle=view,EditingElementStyle=edit,
            Binding=new Binding(field) { Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged } };
    }

    public void Load(IEnumerable<KeyValuePair<string,string>> items)
    {
        rows.Clear();
        foreach (var pair in items) rows.Add(new PairRow { Key = pair.Key, Value = pair.Value });
    }
    public List<KeyValuePair<string,string>> Values() =>
        rows.Where(row => !string.IsNullOrWhiteSpace(row.Key)).Select(row => KeyValuePair.Create(row.Key.Trim(), row.Value)).ToList();
}
