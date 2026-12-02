using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private sealed record ColumnSetting(string Id, bool Visible);
    private readonly Dictionary<string, DataGridColumn> journalColumns = new(StringComparer.Ordinal);
    private bool customColumns;
    private bool? compactColumns;
    private string ColumnSettingsPath => Path.Combine(directory, "journal-columns.json");

    private void InitializeJournalColumns()
    {
        var measure = (JournalMeasureConverter)FindResource("JournalMeasure");
        var digit = new TextBlock { Text = "0000000000", FontFamily = Journal.FontFamily, FontSize = Journal.FontSize };
        digit.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double characterWidth = digit.DesiredSize.Width / digit.Text.Length;
        void LimitWidth(DataGridColumn column, int min, int max, int padding = 12)
        {
            column.MinWidth = Math.Ceiling(min * characterWidth) + padding;
            column.MaxWidth = Math.Ceiling(max * characterWidth) + padding;
            column.Width = Math.Clamp(column.Width.Value, column.MinWidth, column.MaxWidth);
        }
        void Add(string key, string label, int width)
        {
            bool size = key is "RequestBytes" or "ResponseBytes";
            var binding = new Binding(key == "Query" ? "RequestParameters" : key);
            if (size)
            {
                binding.Converter = measure;
                binding.ConverterParameter = key;
            }
            Binding? tooltip = size ? new Binding(key) { Converter = measure, ConverterParameter = "ExactBytes" }
                : key == "Alias" ? new Binding(nameof(TraceDesk.Core.Exchange.Path)) : null;
            var column = new DataGridTextColumn
            {
                Header = label, Width = width, MinWidth = size ? 32 : Math.Min(width, 125),
                ElementStyle = JournalTextStyle(key == "Id", tooltip),
                Binding = binding,
                SortMemberPath = binding.Path.Path
            };
            if (key == "ResponseBytes") LimitWidth(column, 7, 10);
            if (key == "Alias") column.CellStyle = (Style)FindResource("AliasCell");
            if(key is "Alias" or "Path" or "Request.Url")
                foreach (var color in ThemeManager.EndpointTints)
                {
                    var trigger = new DataTrigger { Binding = new Binding("EndpointColor"), Value = color.Key };
                    trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(color.Key)));
                    column.ElementStyle.Triggers.Add(trigger);
                }
            if (key == "Request.Method")
            {
                LimitWidth(column, 6, 8);
                column.ElementStyle.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
                foreach (var (method, brush) in new[] { ("GET","SocketOutgoing"), ("POST","SocketIncoming"),
                    ("PUT","TreeScalar"), ("PATCH","JsonNumber"), ("DELETE","Error"), ("HEAD","JsonKey"), ("OPTIONS","JsonLiteral") })
                {
                    var trigger = new DataTrigger { Binding = binding, Value = method };
                    trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(brush)));
                    column.ElementStyle.Triggers.Add(trigger);
                }
            }
            journalColumns.Add(key, column);
            Journal.Columns.Add(column);
        }
        Add("Id", "№", 48);
        var time = new DataGridTemplateColumn { Header = "Время", Width = 112, MinWidth = 105,
            SortMemberPath = "Started", ClipboardContentBinding = new Binding("Started") { StringFormat = "HH:mm:ss.fff" },
            CellTemplate = (DataTemplate)FindResource("JournalClock") };
        journalColumns.Add("Started", time);
        Journal.Columns.Add(time);
        Add("Request.Method", "Метод", 70);
        Add("Alias", "Алиас", 125);
        var status = new DataGridTemplateColumn { Header = "Статус", Width = 76, MinWidth = 68,
            SortMemberPath = "Response.Status", ClipboardContentBinding = new Binding("Response.Status"),
            CellTemplate = (DataTemplate)FindResource("HttpStatusCell") };
        journalColumns.Add(status.SortMemberPath, status);
        LimitWidth(status, 6, 8);
        Journal.Columns.Add(status);
        Add("Request.Url", "URL", 320);
        var duration=new DataGridTemplateColumn { Header="Длительность", Width=125, MinWidth=32, SortMemberPath="DurationMs",
            ClipboardContentBinding=new Binding("DurationMs") { Converter=measure, ConverterParameter="DurationMs" },
            CellTemplate=(DataTemplate)FindResource("DurationCell") };
        journalColumns.Add(duration.SortMemberPath,duration);
        LimitWidth(duration, 7, 10, 20);
        Journal.Columns.Add(duration);
        Add("RequestBytes", "Размер запроса", 134);
        Add("ResponseBytes", "Размер ответа", 130);
        Add("Query", "Параметры запроса", 165);
        Add("Host", "Хост", 170);
        Add("Path", "Путь", 170);
        var tls=new DataGridTemplateColumn{Header="TLS",Width=60,MinWidth=48,SortMemberPath="Encrypted",
            ClipboardContentBinding=new Binding("Encrypted"), CellTemplate=(DataTemplate)FindResource("TlsCell")};
        journalColumns.Add("Https",tls);Journal.Columns.Add(tls);
        var tools=new DataGridTemplateColumn{Header="Инструменты",Width=105,SortMemberPath="AppliedTools",
            ClipboardContentBinding=new Binding("AppliedTools"), CellTemplate=(DataTemplate)FindResource("AppliedToolsCell")};
        journalColumns.Add("AppliedTools",tools);Journal.Columns.Add(tools);
        LimitWidth(tools, 6, 30);
        Add("Note", "Примечание", 210);
        Add("Comment", "Комментарий", 150);

        if (File.Exists(ColumnSettingsPath))
        {
            try
            {
                var saved = JsonSerializer.Deserialize<List<ColumnSetting>>(File.ReadAllText(ColumnSettingsPath));
                if (saved is not null)
                {
                    var known = saved.Where(s => s?.Id is not null && journalColumns.ContainsKey(s.Id))
                        .DistinctBy(s => s.Id).ToList();
                    if (known.Any(s => s.Visible))
                    {
                        var ids = known.Select(s => s.Id).ToHashSet();
                        known.AddRange(journalColumns.Keys.Where(k => !ids.Contains(k)).Select(k => new ColumnSetting(k, false)));
                        ApplyColumnOrder(known);
                        customColumns = true;
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                Feedback.Text = "Не удалось загрузить настройки столбцов.";
            }
        }
        JournalRegion.SizeChanged += (_, _) => AdjustJournalColumns();
        Journal.ColumnReordered += (_, _) =>
        {
            try { FillLastColumn(); WriteColumnSettings(CurrentColumns()); customColumns = true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Feedback.Text = "Не удалось сохранить порядок столбцов. " + ex.Message; }
        };
    }

    private ColumnSetting[] CurrentColumns() => journalColumns.OrderBy(p => p.Value.DisplayIndex)
        .Select(p => new ColumnSetting(p.Key, p.Value.Visibility == Visibility.Visible)).ToArray();

    private void ApplyColumnOrder(IReadOnlyList<ColumnSetting> settings)
    {
        for (int i = 0; i < settings.Count; i++)
        {
            var column = journalColumns[settings[i].Id];
            column.DisplayIndex = i;
            column.Visibility = settings[i].Visible ? Visibility.Visible : Visibility.Collapsed;
            if (column.Width.IsStar) column.Width=DataGridLength.SizeToHeader;
        }
        FillLastColumn();
    }

    private void FillLastColumn()
    {
        var last=journalColumns.Values.Where(c=>c.Visibility==Visibility.Visible && double.IsPositiveInfinity(c.MaxWidth))
            .MaxBy(c=>c.DisplayIndex);
        foreach(var c in journalColumns.Values.Where(c=>c!=last && c.Width.IsStar))c.Width=DataGridLength.SizeToHeader;
        if(last!=null)last.Width=new DataGridLength(1,DataGridLengthUnitType.Star);
    }

    private void AdjustJournalColumns()
    {
        if (customColumns) return;
        bool compact = side && JournalRegion.ActualWidth < 520;
        if (compactColumns == compact) return;
        compactColumns = compact;
        string[] leading = compact ? ["Request.Method", "Response.Status", "Request.Url", "Id", "Started"] : [];
        var keys = leading.Concat(journalColumns.Keys).Distinct(StringComparer.Ordinal);
        ApplyColumnOrder(keys.Select(k => new ColumnSetting(k, true)).ToArray());
    }

    private void WriteColumnSettings(IReadOnlyList<ColumnSetting> settings)
    {
        Directory.CreateDirectory(directory);
        string temp = ColumnSettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(settings));
            File.Move(temp, ColumnSettingsPath, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private void EditJournalColumns(object sender, RoutedEventArgs e)
    {
        var root = Ui.Shell(this, "Столбцы журнала", out var dialog, 440, 520);
        var list = new ListBox();
        AutomationProperties.SetAutomationId(list, "JournalColumnList");
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var up = new Button { Content = "Выше", ToolTip = "Переместить выше (Alt+↑)" };
        var down = new Button { Content = "Ниже", ToolTip = "Переместить ниже (Alt+↓)" };
        Ui.Dock(top, down, Dock.Right);
        Ui.Dock(top, up, Dock.Right);
        top.Children.Add(new TextBlock { Text = "Порядок слева направо", VerticalAlignment = VerticalAlignment.Center });
        Ui.Dock(root, top, Dock.Top);
        bool automatic = !customColumns;
        var footer = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = false };
        var apply = Ui.Primary(Ui.Button("Применить", () =>
        {
            var selected = list.Items.Cast<ListBoxItem>().Select(ReadItem).ToArray();
            if (!selected.Any(s => s.Visible)) return;
            try
            {
                if (automatic)
                {
                    File.Delete(ColumnSettingsPath);
                    customColumns = false; compactColumns = null;
                    AdjustJournalColumns();
                }
                else
                {
                    WriteColumnSettings(selected);
                    customColumns = true;
                    ApplyColumnOrder(selected);
                }
                dialog.DialogResult = true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Ui.Error(dialog, "Не удалось сохранить столбцы. " + error.Message); }
        }));
        apply.IsDefault = true;
        Ui.Dock(footer, apply, Dock.Right);
        var cancel = Ui.Button("Отмена", () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        Ui.Dock(footer, cancel, Dock.Right);
        var hint = new TextBlock { Margin = new Thickness(3, 5, 3, 1), TextWrapping = TextWrapping.Wrap };
        Ui.Dock(footer, Ui.Button("По умолчанию", () =>
        {
            LoadList(journalColumns.Keys.Select(k => new ColumnSetting(k, true)));
            automatic = true;
        }), Dock.Left);
        Ui.Dock(root, footer, Dock.Bottom);
        Ui.Dock(root, hint, Dock.Bottom);
        root.Children.Add(list);
        static ColumnSetting ReadItem(ListBoxItem item) => new((string)item.Tag, ((CheckBox)item.Content).IsChecked == true);
        void Update()
        {
            up.IsEnabled = list.SelectedIndex > 0;
            down.IsEnabled = list.SelectedIndex >= 0 && list.SelectedIndex + 1 < list.Items.Count;
            apply.IsEnabled = list.Items.Cast<ListBoxItem>().Any(item => ReadItem(item).Visible);
            hint.Text = apply.IsEnabled ? "" : "Выберите хотя бы один столбец.";
        }
        void LoadList(IEnumerable<ColumnSetting> settings)
        {
            list.Items.Clear();
            foreach (var column in settings)
            {
                var box = new CheckBox { Content = journalColumns[column.Id].Header, IsChecked = column.Visible,
                    Margin = new Thickness(6, 4, 8, 4), VerticalContentAlignment = VerticalAlignment.Center };
                var item = new ListBoxItem { Tag = column.Id, Content = box };
                box.GotKeyboardFocus += (_, _) => item.IsSelected = true;
                box.Checked += (_, _) => { automatic = false; Update(); };
                box.Unchecked += (_, _) => { automatic = false; Update(); };
                list.Items.Add(item);
            }
            list.SelectedIndex = 0;
            Update();
        }
        void Move(int delta)
        {
            int from = list.SelectedIndex, to = from + delta;
            if (list.SelectedItem is not ListBoxItem item || to < 0 || to >= list.Items.Count) return;
            list.Items.RemoveAt(from);
            list.Items.Insert(to, item);
            list.SelectedItem = item;
            list.ScrollIntoView(item);
            automatic = false;
            Update();
        }
        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        list.SelectionChanged += (_, _) => Update();
        list.PreviewKeyDown += (_, args) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Alt || args.SystemKey is not (Key.Up or Key.Down)) return;
            Move(args.SystemKey == Key.Up ? -1 : 1);
            args.Handled = true;
        };
        LoadList(CurrentColumns());
        dialog.ShowDialog();
    }
}
