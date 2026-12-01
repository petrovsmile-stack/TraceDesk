using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private const string DurationPaletteKey="JournalDurationPalette";
    private string DurationSettingsPath => Path.Combine(directory,"duration-colors.json");

    private void LoadDurationSettings()
    {
        try
        {
            var settings=File.Exists(DurationSettingsPath)
                ? JsonSerializer.Deserialize<DurationSettings>(File.ReadAllText(DurationSettingsPath)) : null;
            Resources[DurationPaletteKey]=new DurationPalette(settings ?? DurationSettings.Defaults());
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            Resources[DurationPaletteKey]=new DurationPalette(DurationSettings.Defaults());
            Feedback.Text="Используется стандартная шкала длительности. "+ex.Message;
        }
    }

    private static DockPanel DurationColorField(string initial, string name, out TextBox input)
    {
        var field=new DockPanel();
        var box=Ui.Text(initial);
        AutomationProperties.SetName(box,"Цвет · "+name);
        var sample=new Border { Width=18, Height=14, CornerRadius=new CornerRadius(3) };
        var choose=new Button { Content=sample,Padding=new Thickness(4),ToolTip="Выбрать цвет",MinWidth=30 };
        AutomationProperties.SetName(choose,"Выбрать цвет · "+name);
        var menu=new ContextMenu { PlacementTarget=choose };
        foreach(var (label,hex) in new[]{("Голубой","#58BFF3"),("Светло-зелёный","#A8DF81"),("Зелёный","#39A766"),
            ("Оранжевый","#F59A35"),("Красный","#EA5056"),("Бордовый","#901D46"),("Серый","#9099A4")})
        {
            var item=new MenuItem { Header=label,Icon=new Border { Width=14,Height=14,Background=DurationPalette.Brush(hex) } };
            item.Click+=(_,_)=>box.Text=hex;
            menu.Items.Add(item);
        }
        choose.Click+=(_,_)=>menu.IsOpen=true;
        void Preview()
        {
            try { sample.Background=DurationPalette.Brush(box.Text.Trim()); }
            catch(FormatException) { sample.Background=Brushes.Transparent; }
        }
        box.TextChanged+=(_,_)=>Preview();
        box.ToolTip="Цвет в формате #RRGGBB";
        Preview();
        Ui.Dock(field,choose,Dock.Left);
        field.Children.Add(box);
        input=box;
        return field;
    }

    private void EditDurationSettings(object sender, RoutedEventArgs e)
    {
        var root=Ui.Shell(this,"Цвета длительности",out var dialog,530,520);
        Ui.Dock(root,Ui.HelpText("Укажите верхние границы в миллисекундах по возрастанию. Значение на границе относится к следующему интервалу."),Dock.Top);
        var rowsPanel=new StackPanel();
        var fixedRows=new StackPanel();
        var rows=new List<(TextBox Limit,TextBox Color)>();
        TextBox remaining=null!, timeout=null!;
        var status=Ui.HelpText("");
        status.SetResourceReference(TextBlock.ForegroundProperty,"Error");
        var footer=new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right };
        Ui.Dock(root,footer,Dock.Bottom);
        Ui.Dock(root,status,Dock.Bottom);

        Grid Row(Panel parent, UIElement label, string hex,string name,out TextBox color)
        {
            var grid=new Grid { Margin=new Thickness(0,3,0,3) };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(36) });
            grid.Children.Add(label);
            var field=DurationColorField(hex,name,out color);
            Grid.SetColumn(field,1); grid.Children.Add(field);
            parent.Children.Add(grid);
            return grid;
        }
        void Add(string bound,string hex)
        {
            var limit=Ui.Text(bound);
            AutomationProperties.SetName(limit,"Верхняя граница, мс");
            var grid=Row(rowsPanel,limit,hex,"интервал",out var color);
            rows.Add((limit,color));
            var remove=Ui.Button(IconKind.Close,"Удалить интервал",()=>{
                rows.Remove((limit,color)); rowsPanel.Children.Remove(grid);
            });
            IconGlyph.SetIconOnly(remove,true);
            remove.ToolTip="Удалить интервал";
            Grid.SetColumn(remove,2); grid.Children.Add(remove);
        }
        static TextBlock Label(string text)=>new() { Text=text,Margin=new Thickness(4),VerticalAlignment=VerticalAlignment.Center };
        void Populate(DurationSettings settings)
        {
            rows.Clear(); rowsPanel.Children.Clear(); fixedRows.Children.Clear();
            foreach(var interval in settings.Intervals) Add(interval.BelowMs.ToString(),interval.Color);
            Row(fixedRows,Label("Все остальные значения"),settings.Overflow,"остальные значения",out remaining);
            Row(fixedRows,Label("Таймаут"),settings.Timeout,"таймаут",out timeout);
            status.Text="";
        }
        footer.Children.Add(Ui.Button("По умолчанию",()=>Populate(DurationSettings.Defaults())));
        footer.Children.Add(Ui.Button("Отмена",dialog.Close));
        footer.Children.Add(Ui.Primary(Ui.Button("Сохранить",()=>
        {
            try
            {
                var intervals=rows.Select(row=>new DurationInterval(
                    long.TryParse(row.Limit.Text,out long ms) ? ms : throw new FormatException("Введите целую границу в миллисекундах."),
                    row.Color.Text.Trim())).ToArray();
                var settings=new DurationSettings(intervals,remaining.Text.Trim(),timeout.Text.Trim());
                var palette=new DurationPalette(settings);
                var temp=DurationSettingsPath+"."+Guid.NewGuid().ToString("N")+".tmp";
                try { File.WriteAllText(temp,JsonSerializer.Serialize(settings)); File.Move(temp,DurationSettingsPath,true); }
                finally { if(File.Exists(temp)) File.Delete(temp); }
                Resources[DurationPaletteKey]=palette;
                dialog.DialogResult=true;
            }
            catch(Exception ex) when(ex is FormatException or IOException or UnauthorizedAccessException) { status.Text=ex.Message; }
        })));
        var content=new StackPanel();
        var labels=new Grid();
        labels.ColumnDefinitions.Add(new ColumnDefinition());
        labels.ColumnDefinitions.Add(new ColumnDefinition());
        labels.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(36) });
        labels.Children.Add(Label("Меньше, мс"));
        var colorLabel=Label("Цвет"); Grid.SetColumn(colorLabel,1); labels.Children.Add(colorLabel);
        content.Children.Add(labels);
        content.Children.Add(rowsPanel);
        var add=Ui.Button(IconKind.Add,"Добавить интервал",()=>{ Add("","#58BFF3"); rows[^1].Limit.Focus(); });
        add.HorizontalAlignment=HorizontalAlignment.Left;
        content.Children.Add(add); content.Children.Add(fixedRows);
        root.Children.Add(new ScrollViewer { Content=content, VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
        Populate(((DurationPalette)Resources[DurationPaletteKey]).Settings);
        dialog.ShowDialog();
    }
}
