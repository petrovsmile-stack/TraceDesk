using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

public partial class MainWindow
{
    private void OpenDiagnosticsFolder(object sender, RoutedEventArgs e) => Run(() =>
    {
        var path = AppDiagnostics.DirectoryPath;
        if (!Directory.Exists(path)) throw new IOException("Папка логов недоступна. " + path);
        Process.Start(new ProcessStartInfo(path!) { UseShellExecute = true })?.Dispose();
    });

    private readonly string guideMarker;

    internal void ShowFirstRunGuide()
    {
        if (File.Exists(guideMarker)) return;
        ShowGuide(true);
        Run(() => File.WriteAllText(guideMarker, "1"));
    }

    private void OpenTour(object sender, RoutedEventArgs e) => ShowGuide(true);

    private void ShowGuide(bool tour)
    {
        var address = $"127.0.0.1:{(session.Running ? session.Port : port)}";
        var topics = new (string Title, string[] Paragraphs)[]
        {
            ("Первый запрос", [
                "Начните с локального примера. Кнопка ниже запустит захват и отправит GET /items через TraceDesk. В журнале появится строка со статусом 200, а в инспекторе откроется JSON-ответ.",
                "Для своего клиента нажмите «Начать захват» на верхней панели и укажите в клиенте прокси " + address + ". Адрес активного слушателя виден внизу панели хостов."]),
            ("Трафик браузера и HTTPS", [
                "Нажмите «Подключить Windows» и обновите страницу в браузере. Приложения, использующие системный прокси Windows, начнут отправлять запросы через TraceDesk.",
                "Если в журнале виден только CONNECT, для просмотра содержимого HTTPS установите сертификат через «Настройки → Общие…» и добавьте нужный домен в «Настройки → Список HTTPS-хостов». Затем обновите страницу.",
                "Закончив проверку, нажмите «Остановить» на панели журнала. TraceDesk остановит слушатель и восстановит прежние настройки системного прокси, если они по-прежнему указывают на него."]),
            ("Журнал и инспектор", [
                "Журнал сохраняется на диске и восстанавливается при запуске. В «Настройки → Общие… → Журнал на диске» задайте предел количества запросов и размера файла в МБ. При заполнении первыми удаляются старые незакреплённые записи.",
                "Выберите строку запроса. В панелях запроса и ответа доступны заголовки, тело и исходный вид Raw. JSON можно раскрыть в дереве. Для WebSocket выберите соединение и откройте вкладку WebSocket.",
                "Введите часть URL в строку поиска или выберите хост слева. Через «Фильтры…» можно сохранить набор условий, а через шеврон рядом — выбрать его. Пункт «Без набора» снимает условия набора.",
                "Чтобы спокойно прочитать выбранный запрос, выключите «Автопрокрутка» в нижней панели."]),
            ("Повтор, подмена и брейкпоинты", [
                "Щёлкните запрос правой кнопкой и выберите «Изменить и повторить». Отредактируйте запрос и нажмите «Отправить». Результат появится отдельной строкой.",
                "Для тестового ответа выберите в меню строки «Инструменты → Создать локальную подмену». Задайте статус и тело, сохраните правило и повторите запрос.",
                "Брейкпоинт приостанавливает подходящий запрос или ответ. Нажмите «На паузе» в нижней строке, проверьте обмен и нажмите «Продолжить». Нижние метки инструментов открывают списки их правил."]),
            ("Журнал на диске и сравнение", [
                "Через «Файл → Экспорт всего журнала в HAR…» сохраните журнал на диск. Команда «Файл → Загрузить HAR…» открывает ранее сохранённые обмены.",
                "Чтобы сравнить два обмена, выделите обе строки и в контекстном меню нажмите «Сравнить запросы». На вкладке сравнения выберите запрос или ответ, затем заголовки или тело."]),
            ("Оформление и настройки", [
                "В меню «Вид» выберите тему, компоновку и видимые столбцы. Чтобы сузить столбец, перетащите правую границу его заголовка. Полное название видно при наведении.",
                "Порт прокси и папку ресурсов можно изменить в «Настройки → Общие…». Сочетания для открытия фильтров журнала и переноса строк настраиваются в «Настройки → Горячие клавиши…». Справка открывается по F1."])
        };

        int count = tour ? 4 : topics.Length;
        int index = 0;
        var root = Ui.Shell(this, tour ? "Знакомство с TraceDesk" : "Справка TraceDesk", out var dialog, 600, 435);
        var progress = Ui.HelpText("");
        ComboBox? selector = null;
        if (tour) Ui.Dock(root, progress, Dock.Top);
        else
        {
            selector = Ui.Choices(topics.Select(t => t.Title), topics[0].Title);
            System.Windows.Automation.AutomationProperties.SetName(selector, "Раздел справки");
            Ui.Dock(root, selector, Dock.Top);
        }
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        Ui.Dock(root, footer, Dock.Bottom);
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        Ui.Dock(footer, controls, Dock.Right);
        var back = new Button { Content = "Назад" };
        var next = Ui.Primary(new Button());
        next.IsDefault = true;
        if (tour)
        {
            var skip = Ui.Button("Пропустить", dialog.Close);
            skip.HorizontalAlignment = HorizontalAlignment.Left;
            skip.IsCancel = true;
            footer.Children.Add(skip);
            controls.Children.Add(back);
        }
        else next.IsCancel = true;
        controls.Children.Add(next);

        var content = new StackPanel { Margin = new Thickness(3, 8, 8, 0) };
        var scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        root.Children.Add(scroll);
        bool demo = false;
        void ShowPage(int page)
        {
            index = page;
            progress.Text = $"Шаг {index + 1} из {count}";
            back.IsEnabled = index > 0;
            next.Content = !tour ? "Закрыть" : index + 1 == count ? "Готово" : "Далее";
            content.Children.Clear();
            content.Children.Add(new TextBlock { Text = topics[index].Title, FontSize = 22, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 12) });
            foreach (string paragraph in topics[index].Paragraphs)
                content.Children.Add(new TextBlock { Text = paragraph, FontSize = 14, TextWrapping = TextWrapping.Wrap,
                    LineHeight = 21, Margin = new Thickness(0, 0, 0, 10) });
            if (index == 0)
            {
                var sample = Ui.Button(IconKind.Play, "Отправить тестовый GET", () => { demo = true; dialog.Close(); });
                sample.HorizontalAlignment = HorizontalAlignment.Left;
                content.Children.Add(sample);
            }
            scroll.ScrollToTop();
        }
        ShowPage(0);
        back.Click += (_, _) => ShowPage(index - 1);
        next.Click += (_, _) =>
        {
            if (tour && index + 1 < count) ShowPage(index + 1);
            else dialog.Close();
        };
        if (selector != null)
            selector.SelectionChanged += (_, _) => { if (selector.SelectedIndex >= 0) ShowPage(selector.SelectedIndex); };
        dialog.ShowDialog();
        if (!demo) return;
        WorkTabs.SelectedIndex = 0;
        if (!session.Running) StartCapture(this, new RoutedEventArgs());
        if (session.Running) SendSampleRequest(this, new RoutedEventArgs());
    }
}
