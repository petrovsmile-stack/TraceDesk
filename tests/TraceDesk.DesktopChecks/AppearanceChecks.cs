using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using TraceDesk.Core;
using TraceDesk.Desktop;

internal static partial class Program
{
    private static void CheckScrollBarSize(FrameworkElement owner, Orientation direction)
    {
        var bar = Children<ScrollBar>(owner).First(b => b.IsVisible && b.Orientation == direction);
        var thumb = ((Track)bar.Template.FindName("PART_Track", bar)).Thumb;
        var grip = (Border)thumb.Template.FindName("grip", thumb);
        double Thickness(FrameworkElement element) => direction == Orientation.Horizontal ? element.ActualHeight : element.ActualWidth;
        CheckThat(Thickness(bar) <= 10 && Thickness(grip) is > 0 and <= 5 && Thickness(thumb) > Thickness(grip),
            $"тонкая полоса {direction} и область перетаскивания ({Thickness(bar)}, {Thickness(grip)}, {Thickness(thumb)})");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SendMessage(nint handle, uint message, nint wParam, nint lParam);

    private static async Task CheckCaption(MainWindow window)
    {
        var headers = window.CaptionMenu.Items.OfType<MenuItem>().ToArray();
        CheckThat(headers.Select(h => h.Header).SequenceEqual(new[] { "_Файл", "_Вид", "_Инструменты", "_Настройки", "_Справка" }), "меню в заголовке");
        CheckThat(window.ToolsMenu.Items.Contains(window.ComposeItem) && !headers[0].Items.OfType<MenuItem>().Any(i => Equals(i.Header,"Новый запрос")), "новый запрос в инструментах");
        var shortcuts = headers[3].Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Горячие клавиши…"));
        InModal("Горячие клавиши", () => InvokeMenu(shortcuts), dialog =>
            CheckThat(FindButton(dialog,"Сохранить сочетания") != null, "прямой переход к настройкам горячих клавиш"));
        window.UpdateLayout();
        CheckThat(headers[1].Items.Contains(window.ThemeMenu) && headers[1].Items.Contains(window.WrapMenu), "оформление в меню Вид");
        foreach (var section in headers)
            CheckThat(section.Items.OfType<MenuItem>().All(item => item.Icon != null), "иконки команд " + section.Header);
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        int Hit(FrameworkElement area, double x, double y)
        {
            Point p = area.PointToScreen(new Point(x, y));
            return (int)SendMessage(hwnd, 0x84, 0, ((int)p.X & 0xffff) | ((int)p.Y << 16));
        }
        var file = headers[0];
        int menuHit = Hit(file, file.ActualWidth / 2, file.ActualHeight / 2);
        int dragHit = Hit(window.CaptionBar, window.CaptionBar.ActualWidth / 2, 18);
        CheckThat(menuHit == 1 && dragHit == 2, $"клик в меню / перетаскивание окна ({menuHit}, {dragHit})");
        foreach (var button in new[] { window.CaptionMinimize, window.CaptionMaximize, window.CaptionClose })
        {
            var glyph = Children<IconGlyph>(button).Single();
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(16,16,96,96,PixelFormats.Pbgra32);
            bitmap.Render(glyph);
            var pixels = new int[256];
            bitmap.CopyPixels(pixels,64,0);
            CheckThat(button.IsVisible && glyph.IsVisible && pixels.Any(p => p != 0) &&
                Hit(button, button.ActualWidth / 2, button.ActualHeight / 2) == 1, $"отрисованная и доступная кнопка {button.Content}");
        }
        if (window.ResizeMode == ResizeMode.CanResize || window.ResizeMode == ResizeMode.CanResizeWithGrip)
        {
            Click(window.CaptionMaximize);
            await WaitUntil(() => window.WindowState == WindowState.Maximized && Equals(window.CaptionMaximize.Content, "Восстановить размер"));
            Click(window.CaptionMaximize);
            await WaitUntil(() => window.WindowState == WindowState.Normal);
            Click(window.CaptionMinimize);
            await WaitUntil(() => window.WindowState == WindowState.Minimized);
            SystemCommands.RestoreWindow(window);
            await WaitUntil(() => window.WindowState == WindowState.Normal);
        }
        var view = headers[1];
        view.IsSubmenuOpen = true;
        window.UpdateLayout();
        var layout = view.Items.OfType<MenuItem>().Single(i => Equals(i.Header, window.LayoutButton.Content));
        CheckThat(layout.IsVisible, "раскрывается меню Вид с действующей командой компоновки");
        view.IsSubmenuOpen = false;
    }

    private static void ClearTestJournal(MainWindow window)
    {
        CheckThat(((MenuItem)window.ClearLogItem.Parent).Header.Equals("_Файл"), "очистка журнала в меню Файл");
        InvokeMenu(window.ClearLogItem);
    }

    private static async Task CheckAppearance(MainWindow window, string data, IUserProxySettings settings, string? images)
    {
        window.Search.Text = "empty-selection-for-reset";
        await WaitUntil(() => window.Journal.Items.Count == 0);
        Click(FindButton(window, "Сбросить фильтры"));
        var hosts = window.Hosts;
        object Host(string name) => hosts.Items.Cast<object>().Single(h => h.ToString() == name);
        bool Listed(string name) => hosts.Items.Cast<object>().Any(h => h.ToString() == name);
        int total = window.Journal.Items.Count;
        window.HostSearch.Text = "LOCAL";
        CheckThat(Listed("localhost") && !Listed("tracedesk.test") && window.Journal.Items.Count == total, "поиск по списку хостов");
        hosts.SelectedItems.Add(Host("localhost"));
        window.HostSearch.Text = "tracedesk";
        hosts.SelectedItems.Add(Host("tracedesk.test"));
        window.HostSearch.Text = "не-существует";
        CheckThat(Listed("Совпадений нет") && window.HostChips.Items.Count == 2 && window.HostChipArea.IsVisible && window.Journal.Items.Count == 3,
            "выбранные хосты остаются в фильтре, даже когда поиск их скрывает");
        window.UpdateLayout();
        Click(Children<Button>(window.HostChips).Single(b => b.DataContext.ToString() == "localhost"));
        CheckThat(window.HostChips.Items.Count == 1 && window.HostSearch.Text == "не-существует" &&
            window.Journal.Items.Cast<Exchange>().All(x => x.Host == "tracedesk.test"), "крестик снимает только выбранный хост при активном поиске");
        Click(window.ClearHostSearch);
        hosts.SelectedItems.Add(Host("localhost"));
        CheckThat(hosts.SelectedItems.Count == 2 && window.HostSearch.Text.Length == 0, "очистка поиска сохраняет выбор");
        hosts.SelectedItems.Add(Host("Все хосты"));
        CheckThat(window.Journal.Items.Count == total, "снятие отбора по хостам");

        var originalWidth = window.Width;
        window.Width = window.MinWidth;
        window.UpdateLayout();
        double RightEdge(FrameworkElement element) => element.TranslatePoint(new Point(element.ActualWidth,0),window.CommandBar).X;
        double LeftEdge(FrameworkElement element) => element.TranslatePoint(new Point(0,0),window.CommandBar).X;
        CheckThat(LeftEdge(window.ClearJournalButton) - RightEdge(window.SystemProxyButton) >= 6 &&
            RightEdge(window.ClearJournalButton) <= LeftEdge(window.Search) &&
            RightEdge(window.FilterSetsButton) <= LeftEdge(window.ClearJournalFiltersButton),
            "очистка журнала отделена от Windows и расположена до поиска, сброс расположен рядом с наборами фильтров");
        CheckThat(window.CommandBar.ActualHeight == 44 && window.Search.ActualWidth >= 62 &&
            window.LayoutButton.TranslatePoint(new Point(window.LayoutButton.ActualWidth, 0), window.CommandBar).X <= window.CommandBar.ActualWidth,
            "одна строка с доступными поиском и переключателем компоновки в узком окне");
        window.Width = originalWidth;
        window.UpdateLayout();
        window.Journal.SelectedItem = window.Journal.Items.Cast<Exchange>().First(x => x.Request.Url == TraceSession.SampleUrl);
        window.ResponseTabs.SelectedIndex = 1;
        var colors = new HashSet<Color>();
        void PickTheme(string id)
        {
            var options = window.ThemeMenu.Items.Cast<MenuItem>().ToArray();
            InvokeMenu(options.Single(item => Equals(item.Tag, id)));
            CheckThat(ThemeManager.CurrentId == id && Equals(options.Single(item => item.IsChecked).Tag, id), "выбор и отметка темы в меню Вид");
            window.UpdateLayout();
            colors.Add(((SolidColorBrush)window.ContentArea.Background).Color);
            var sample = (Exchange)window.Journal.SelectedItem;
            var methodColumn = window.Journal.Columns.Single(c => c.SortMemberPath == "Request.Method");
            var statusColumn = window.Journal.Columns.Single(c => c.SortMemberPath == "Response.Status");
            window.Journal.ScrollIntoView(sample, statusColumn);
            window.UpdateLayout();
            var statusText = Children<TextBlock>(statusColumn.GetCellContent(sample)).Single();
            var pill = Children<Border>(statusColumn.GetCellContent(sample)).Single(b => b.Name == "badge");
            var methodText = (TextBlock)methodColumn.GetCellContent(sample);
            CheckThat(methodText.Text == "GET" && Equals(methodText.Foreground, window.FindResource("SocketOutgoing")) &&
                statusText.Text == "200" && Equals(statusText.Foreground, methodText.Foreground) &&
                pill.CornerRadius.TopLeft > 0 && pill.ActualWidth < statusColumn.ActualWidth,
                "цвет метода и компактная плашка статуса в выбранной строке: " + id);
            Snapshot(window, images, $"ui-{id}.png");
        }
        foreach (var theme in ThemeManager.Themes) PickTheme(theme.Id);
        var grays = new[] { "grayLight", "grayMedium", "grayDark" }.Select(id =>
        {
            var item = window.ThemeMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, id));
            return ((SolidColorBrush)((Border)item.Icon).Background).Color;
        }).ToArray();
        CheckThat(grays.All(c => c.R == c.G && c.G == c.B) && grays[0].R > grays[1].R && grays[1].R > grays[2].R,
            "образцы серых тем в меню идут от светлого к тёмному");
        CheckThat(colors.Count == ThemeManager.Themes.Count && new[] { "Светло-серая", "Серая", "Тёмно-серая" }
            .All(name => window.ThemeMenu.Items.Cast<MenuItem>().Any(item => Equals(item.Header, name))), "серые темы доступны в меню, фон каждой темы различается");
        var saved = ThemeManager.CurrentId;
        var restored = new MainWindow(data, settings) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        restored.Show();
        try
        {
            var actual = ((SolidColorBrush)restored.ContentArea.Background).Color;
            CheckThat(ThemeManager.CurrentId == saved && actual == ((SolidColorBrush)ThemeManager.Swatch(saved, "Surface")).Color,
                "оформление сохранено после нового запуска окна");
        }
        finally { restored.Close(); await WaitUntil(() => !restored.IsLoaded); }
        Console.WriteLine("PASS WPF: компактная панель, поиск хостов с сохранением выбора, выбор всех тем и восстановление оформления.");
    }
}
