using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Ellipse = System.Windows.Shapes.Ellipse;
using System.Windows.Automation;
using System.Windows.Input;
using TraceDesk.Core;
using TraceDesk.Desktop;

internal static partial class Program
{
    private static void CheckJournalPin(MainWindow window, Exchange entry)
    {
        var journal = window.Journal;
        var prepare = typeof(MainWindow).GetMethod("JournalMenuOpening",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

        void CheckMarker(bool pinned)
        {
            journal.ScrollIntoView(entry);
            journal.UpdateLayout();
            var row = (DataGridRow)journal.ItemContainerGenerator.ContainerFromItem(entry);
            var header = Children<DataGridRowHeader>(row).Single();
            bool visible = Children<IconGlyph>(header).Any(icon => icon.Kind == IconKind.Pin && icon.IsVisible);
            CheckThat(visible == pinned && Equals(header.ToolTip, pinned ? "Запрос закреплён" : null),
                "значок и подсказка отображают состояние закрепления");
        }

        void PinFromMenu(string command)
        {
            journal.SelectedItem = entry;
            prepare.Invoke(window, [journal, null]);
            InvokeMenu(journal.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, command)));
        }

        CheckMarker(false);
        PinFromMenu("Закрепить запрос");
        CheckMarker(true);
        PinFromMenu("Открепить запрос");
        CheckMarker(false);
        Console.WriteLine("PASS WPF: journal pin marker follows pin and unpin actions.");
    }

    private static void CheckJournalCopy(MainWindow window)
    {
        var journal = window.Journal;
        var exchange = journal.Items.OfType<Exchange>().First();
        journal.SelectedItem = exchange;
        var copied = new List<(DataGridColumn Column, string? Value)>();
        EventHandler<DataGridCellClipboardEventArgs> capture = (_, e) =>
        {
            copied.Add((e.Column, e.Content?.ToString()));
            e.Content = null; // Exercise the copy command without changing the system clipboard.
        };
        foreach (var column in journal.Columns) column.CopyingCellClipboardContent += capture;
        try
        {
            foreach (var (member, expected) in new[] { ("Request.Url", exchange.Request.Url), ("Response.Status", exchange.Response.Status.ToString()) })
            {
                var column = journal.Columns.Single(c => c.SortMemberPath == member);
                journal.CurrentCell = new DataGridCellInfo(exchange, column);
                CheckThat(ApplicationCommands.Copy.CanExecute(null, journal), "копирование доступно для активной ячейки");
                ApplicationCommands.Copy.Execute(null, journal);
                CheckThat(copied.SequenceEqual(new[] { (column, (string?)expected) }),
                    $"команда копирует только ячейку {member}, ожидается [{expected}], получено [{string.Join(", ", copied.Select(item => $"{item.Column.Header}={item.Value}"))}]");
                copied.Clear();
            }
        }
        finally
        {
            foreach (var column in journal.Columns) column.CopyingCellClipboardContent -= capture;
        }
        Console.WriteLine("PASS WPF: copy follows the current journal cell.");
    }

    private static async Task CheckJournalColumns(MainWindow window, string directory, IUserProxySettings settings)
    {
        foreach (string key in new[] { "DurationMs", "RequestBytes", "ResponseBytes", "Request.Method", "Response.Status", "AppliedTools" })
        {
            var column = window.Journal.Columns.Single(c => c.SortMemberPath == key);
            var previousWidth = column.Width;
            if (window.Journal.Items.Count > 0) window.Journal.ScrollIntoView(window.Journal.Items[0], column);
            column.Width = 32;
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            CheckThat(Math.Abs(column.ActualWidth - column.MinWidth) < 1, $"минимальная ширина {column.Header}");
            if (key != "RequestBytes")
            {
                column.Width = 600;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                CheckThat(column.MaxWidth < 600 && column.ActualWidth <= column.MaxWidth + 1,
                    $"максимальная ширина {column.Header}: {column.ActualWidth} при ограничении {column.MaxWidth}");
                if (key == "DurationMs")
                {
                    var header = Children<System.Windows.Controls.Primitives.DataGridColumnHeader>(window.Journal)
                        .Single(h => h.Column == column);
                    CheckThat(Children<IconGlyph>(header).Any(icon => icon.Kind == IconKind.Clock && icon.IsVisible),
                        "значок часов в заголовке длительности");
                }
            }
            column.Width = previousWidth;
        }
        static string[] Visible(MainWindow w) => w.Journal.Columns
            .Where(c => c.Visibility == Visibility.Visible)
            .OrderBy(c => c.DisplayIndex)
            .Select(c => (string)c.Header)
            .ToArray();
        static void Open(MainWindow w, Action<Window> inspect) =>
            InModal("Столбцы журнала", () => InvokeMenu(w.JournalColumnsItem), inspect);
        static ListBox Columns(Window dialog) => Children<ListBox>(dialog)
            .Single(l => AutomationProperties.GetAutomationId(l) == "JournalColumnList");

        var baseline = Visible(window);
        TextBlock MeasureCell(string field, string header, Exchange row)
        {
            var column = window.Journal.Columns.OfType<DataGridTextColumn>().Single(c => Equals(c.Header, header));
            CheckThat(column.SortMemberPath == field, $"числовая сортировка: {header}");
            var cell = new TextBlock { DataContext = row, Style = column.ElementStyle };
            cell.SetBinding(TextBlock.TextProperty, column.Binding);
            return cell;
        }
        var durationColumn=window.Journal.Columns.OfType<DataGridTemplateColumn>().Single(c=>c.SortMemberPath=="DurationMs");
        var bodyRequest = new Packet { Url = "https://example.test/items", Text = "{\n\"id\":1\n}" };
        var parametersCell = MeasureCell("RequestParameters", "Параметры запроса", new Exchange { Request=bodyRequest });
        CheckThat(parametersCell.Text == "{ \"id\":1 }", "тело запроса без URL-параметров в строке журнала");
        parametersCell.DataContext = new Exchange { Request = new Packet { Url = bodyRequest.Url + "?id=2", Text = "body" } };
        CheckThat(parametersCell.Text == "id=2", "параметры URL имеют приоритет над телом");
        var durationCell=new ContentPresenter { ContentTemplate=durationColumn.CellTemplate, Content=new Exchange() };
        var preview=new Window { Owner=window,Content=durationCell,Opacity=0,ShowActivated=false,ShowInTaskbar=false,Width=180,Height=85 };
        preview.Resources["JournalDurationPalette"]=window.Resources["JournalDurationPalette"];
        preview.Show();
        preview.UpdateLayout();
        var dot=Children<Ellipse>(durationCell).Single();
        foreach(var (ms,http,color) in new[] {
            (0,200,"58BFF3"),(79,200,"58BFF3"),(80,200,"A8DF81"),(149,200,"A8DF81"),
            (150,200,"39A766"),(299,200,"39A766"),(300,200,"F59A35"),(999,200,"F59A35"),
            (1000,200,"EA5056"),(1999,200,"EA5056"),(2000,200,"901D46"),(9000,500,"901D46"),
            (9,408,"9099A4"),(3000,504,"9099A4"),(10,499,"58BFF3")})
        {
            durationCell.Content=new Exchange { DurationMs=ms,Response=new Packet { Status=http } };
            preview.UpdateLayout();
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.DataBind);
            CheckThat(dot.Fill?.ToString()=="#FF"+color,$"цвет при {ms} мс, HTTP {http}: {dot.Fill}");
        }
        foreach (var (ms, expected) in new[] { (0, "0 мс"), (485, "485 мс"), (999, "999 мс"), (1000, "1 с"), (1250, "1,25 с"), (5250, "5,25 с"), (10_000, "10 с"), (11_500, "12 с") })
        {
            durationCell.Content=new Exchange { DurationMs=ms };
            preview.UpdateLayout();
            CheckThat(Children<TextBlock>(durationCell).Single().Text==expected,$"отображение длительности {ms}");
        }
        preview.Close();
        InModal("Цвета длительности",()=>InvokeMenu(window.DurationSettingsItem),dialog=>
        {
            Click(FindButton(dialog,"Добавить интервал"));
            var limit=Children<TextBox>(dialog).Last(t=>AutomationProperties.GetName(t)=="Верхняя граница, мс");
            limit.Text="80";
            Click(FindButton(dialog,"Сохранить"));
            CheckThat(dialog.IsVisible && Children<TextBlock>(dialog).Any(t=>t.Text.Contains("возрастать")), "проверка порядка интервалов");
            limit.Text="3000";
            Children<TextBox>(dialog).Last(t=>AutomationProperties.GetName(t)=="Цвет · интервал").Text="#112233";
            Click(FindButton(dialog,"Сохранить"));
        });
        InModal("Цвета длительности",()=>InvokeMenu(window.DurationSettingsItem),dialog=>
        {
            CheckThat(Children<TextBox>(dialog).Any(t=>t.Text=="#112233"),"сохранение пользовательского цвета");
            Click(Children<Button>(dialog).Last(b=>Equals(b.ToolTip,"Удалить интервал")));
            Click(FindButton(dialog,"Отмена"));
        });
        var custom=(DurationPalette)window.Resources["JournalDurationPalette"];
        CheckThat(custom.Indicator(new Exchange { DurationMs=2500 }).ToString()=="#FF112233" &&
            File.ReadAllText(System.IO.Path.Combine(directory,"duration-colors.json")).Contains("112233"),"добавленный интервал сохранён");
        InModal("Цвета длительности",()=>InvokeMenu(window.DurationSettingsItem),dialog=>
        {
            Click(FindButton(dialog,"По умолчанию"));
            Click(FindButton(dialog,"Сохранить"));
        });
        Console.WriteLine("PASS WPF: duration thresholds, timeout priority, custom intervals, persistence and reset.");
        foreach (var (bytes, expected) in new[] { (0L, "0 Б"), (999L, "999 Б"), (1000L, "1 кБ"), (123456L, "123,46 кБ"),
            (1_000_000L, "1 МБ"), (10_015_678_901L, "10015,68 МБ") })
        {
            var row = new Exchange { RequestBytes = bytes, ResponseBytes = bytes };
            foreach (var cell in new[] { MeasureCell("RequestBytes", "Размер запроса", row), MeasureCell("ResponseBytes", "Размер ответа", row) })
                CheckThat(cell.Text == expected && ((string)cell.ToolTip).Replace("\u00a0", "").Replace("\u202f", "") == $"{bytes} Б",
                    $"размер с округлением и точной подсказкой для {bytes} байт");
        }
        Open(window, dialog =>
        {
            var list = Columns(dialog);
            foreach (ListBoxItem row in list.Items) ((CheckBox)row.Content).IsChecked = false;
            CheckThat(!FindButton(dialog, "Применить").IsEnabled, "нельзя скрыть все столбцы");
            Click(FindButton(dialog, "Отмена"));
        });
        CheckThat(Visible(window).SequenceEqual(baseline), "отмена редактирования столбцов");
        Open(window, dialog =>
        {
            var list = Columns(dialog);
            foreach (ListBoxItem row in list.Items)
            {
                var box = (CheckBox)row.Content;
                box.IsChecked = box.Content is "Статус" or "URL";
                if (Equals(box.Content, "URL")) list.SelectedItem = row;
            }
            while (list.SelectedIndex > 0) Click(FindButton(dialog, "Выше"));
            Click(FindButton(dialog, "Применить"));
        });
        string[] selected = ["URL", "Статус"];
        CheckThat(Visible(window).SequenceEqual(selected), "выбраны поля и порядок");
        Click(window.LayoutButton);
        CheckThat(Visible(window).SequenceEqual(selected), "поля сохранены при смене компоновки");
        Click(window.LayoutButton);
        var reopened = new MainWindow(directory, settings) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        reopened.Show(); reopened.UpdateLayout();
        try { CheckThat(Visible(reopened).SequenceEqual(selected), "поля и порядок после перезапуска"); }
        finally { reopened.Close(); await WaitUntil(() => !reopened.IsLoaded); }
        Open(window, dialog =>
        {
            Click(FindButton(dialog, "По умолчанию"));
            Click(FindButton(dialog, "Применить"));
        });
        CheckThat(Visible(window).SequenceEqual(baseline) && !File.Exists(Path.Combine(directory, "journal-columns.json")),
            "возврат к стандартным столбцам");
        Console.WriteLine("PASS WPF: выбор, перестановка и сохранение столбцов, отмена и восстановление стандартного набора.");
    }
}
