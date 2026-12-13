using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using System.Reflection;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private static string AppVersion { get; } = typeof(MainWindow).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+', 2)[0]
        ?? typeof(MainWindow).Assembly.GetName().Version!.ToString(3);
    internal static string AndroidSetupGuidePath =>
        Path.Combine(AppContext.BaseDirectory, "Assets", "Help", "android-setup.html");

    private bool tourOpen;
    private async void SendSampleRequest(object? sender, RoutedEventArgs e) => await RunCaptureAction(async () =>
    {
        if (!await StartCaptureWithHttps()) return;
        ShowSentExchange(await session.SendAsync(new Packet { Url = TraceSession.SampleUrl }));
    });
    private (string Title, string Text)[] CaptureGuide =>
    [
        ("Как начать захват", (systemProxy is { } proxy
            ? $"Нажмите «Начать захват». Для браузера с системным прокси выберите «Подключить прокси {proxy.PlatformName}». TraceDesk запустит захват и настроит системный прокси.\n\n"
                + $"Для приложения со своим прокси выберите «Начать ручной захват» и укажите {Address} в приложении."
            : $"Выберите «Начать захват → Начать ручной захват» и укажите {Address} в настройках прокси тестового приложения.")
            + "\n\nЧтобы сменить порт, откройте «Настройки… → Подключение → Порт прослушивания». Новый порт применяется при следующем запуске захвата."),
        ("Как настроить HTTPS на компьютере", "1. Откройте «Настройки… → HTTPS → Управление…». "
            + (OperatingSystem.IsWindows()
                ? "Нажмите «Установить доверие для текущего пользователя». Если клиент использует собственное хранилище, экспортируйте открытый сертификат .crt и доверьте его в клиенте."
                : "Создайте или разблокируйте сертификат, экспортируйте открытый файл .crt и добавьте его в доверенные сертификаты тестового клиента.")
            + (OperatingSystem.IsMacOS() ? " Чтобы при следующем захвате пароль подставлялся автоматически, выберите «Запомнить в Связке ключей macOS»." : "")
            + "\n2. Откройте «Настройки… → HTTPS → Хосты для расшифровки HTTPS» и добавьте точное имя тестового хоста без схемы, порта и пути. Нажмите «Сохранить».\n"
            + "3. Обновите страницу или переподключите клиент. В журнале станут доступны заголовки и тело HTTPS-обмена."),
        ("Как проверить подключение браузера", "Обновите страницу в браузере и найдите в журнале новую запись с ожидаемым хостом и именем браузера. Команда «Создать тестовую запись» создаёт локальный обмен внутри TraceDesk."),
    ];

    private static readonly (string Title, string Text)[] JournalGuide =
    [
        ("Найдите запрос", "Введите часть URL или выберите хост слева. Для нескольких условий откройте «Фильтры» и сохраните набор."),
        ("Откройте детали", "Выберите строку в журнале. В инспекторе доступны заголовки, тело, дерево JSON и Raw. Ctrl+F или ⌘F ищет по текущему тексту."),
        ("Сравните или повторите", "Выделите две записи и нажмите D для сравнения. Клавиша R открывает редактор выбранного запроса."),
        ("Проверьте правила", "В меню «Инструменты» доступны брейкпоинты, локальные подмены, задержки ответов и скрипты. Начните с локального тестового обмена.")
    ];

    internal async void ShowAbout(object? sender, RoutedEventArgs e)
    {
        var name = Label("TraceDesk");
        name.FontSize = 18;
        await Dialog("О программе", new StackPanel { Width = 300, Spacing = 8, Children =
        {
            name,
            new SelectableTextBlock { Text = $"Версия {AppVersion}" }
        }});
    }

    private string? savedReportPath;

    private void DismissSavedReport(object? sender, RoutedEventArgs e)
    {
        savedReportPath = null;
        SavedReportNotice.IsVisible = false;
        SavedReportName.Text = "";
        ToolTip.SetTip(SavedReportName, null);
    }

    private async void CopySavedReportPath(object? sender, RoutedEventArgs e)
    {
        if (savedReportPath is { } path) await CopyText(path);
    }

    private async void PrepareBugReport(object? sender, RoutedEventArgs e)
    {
        DismissSavedReport(null, e);
        var report = new BugReportWindow(AppVersion, session.Running, session.Timings);
        if (await WindowChrome.ShowDialog<string?>(report, this) is not { } path) return;
        savedReportPath = path;
        SavedReportName.Text = $"Сохранён отчёт «{Path.GetFileName(path)}»";
        ToolTip.SetTip(SavedReportName, path);
        SavedReportNotice.IsVisible = true;
        CopyReportPath.Focus();
    }

    private async void OpenDiagnosticsFolder(object? sender, RoutedEventArgs e)
    {
        var path = AppDiagnostics.DirectoryPath;
        try
        {
            if (path != null && Directory.Exists(path) && await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(path))) return;
            Feedback.Text = "Папка логов недоступна. " + path;
        }
        catch (Exception ex)
        {
            Feedback.Text = "Не удалось открыть папку логов. " + ex.Message;
        }
    }

    private async void ShowFullHelp(object? sender, RoutedEventArgs e)
    {
        var sections = new StackPanel { Width = 510, Spacing = 7, Margin = new Thickness(0, 0, 12, 0) };
        var guideStatus = Note();
        guideStatus.IsVisible = false;
        var guideButton = Button("Подключить Android: инструкция с картинками", async () =>
        {
            guideStatus.IsVisible = false;
            try
            {
                if (await StorageProvider.TryGetFileFromPathAsync(AndroidSetupGuidePath) is { } file &&
                    await Launcher.LaunchFileAsync(file))
                    return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                AppDiagnostics.Error("Не удалось открыть инструкцию для Android", ex);
            }
            Message(guideStatus, "Не удалось открыть иллюстрированную инструкцию. Шаги подключения приведены ниже.", "Error");
        });
        sections.Children.Add(guideButton);
        sections.Children.Add(guideStatus);
        var phone = ("Как подключить телефон", $"""
            1. Подключите телефон по Wi-Fi к той же локальной сети, что и компьютер. В TraceDesk откройте «Настройки → Общие…». В поле «Доступ по локальной сети» выберите IPv4 компьютера в этой сети и нажмите «Сохранить».

            В Windows найти IPv4 можно через Win+I → «Сеть и Интернет» → «Ethernet» или «Wi-Fi» → свойства подключённой сети.

            2. Если захват уже идёт, нажмите «Остановить захват». Затем выберите «Начать захват → Начать ручной захват». Внизу окна появится IP и порт для телефона. Если там 127.0.0.1, вернитесь к шагу 1.

            3. На телефоне в настройках текущей сети Wi-Fi включите ручной прокси. На iPhone откройте ⓘ рядом с сетью → «Настройка прокси» → «Вручную». На Android откройте приложение «Настройки», перейдите в Wi-Fi и откройте подключённую сеть → «Изменить» → «Дополнительные параметры» → «Прокси» → «Вручную». Введите IP в поле «Сервер» или «Имя хоста», а число после двоеточия — в поле «Порт». Сохраните настройки.

            4. Введите {TraceSession.SampleUrl} в адресную строку браузера телефона целиком, с http://. Браузер покажет JSON, а в журнале TraceDesk появится GET /items для tracedesk.test. Если JSON открылся, а записи нет, проверьте фильтры журнала.

            Если страница не открывается, проверьте IP и порт, активный захват и входящие подключения к порту в брандмауэре. В гостевой Wi-Fi устройства могут быть изолированы. Если TraceDesk запущен в виртуальной машине с NAT, для доступа с телефона настройте сетевой мост или проброс порта через хост.

            После работы выключите прокси в настройках Wi-Fi телефона.
            """);
        var phoneCertificate = ("Как установить сертификат на телефон", $"""
            1. Сначала пройдите HTTP-проверку из раздела «Как подключить телефон». Для просмотра HTTPS откройте «Настройки → Сертификат HTTPS…». Если нужно, создайте или разблокируйте сертификат. Нажмите «Установить на телефон…» и, оставив захват включённым, откройте на телефоне {TraceSession.PhoneCertificateUrl} по QR-коду или вручную.

            2. На iPhone откройте страницу в Safari и скачайте профиль .mobileconfig. В «Настройках» нажмите «Профиль загружен» → «Установить». Затем откройте «Основные → Об этом устройстве → Доверие сертификатам» и включите полное доверие к TraceDesk.
            На Android скачайте .crt. Найдите в настройках телефона «Установить сертификат» и выберите тип «Сертификат CA» (сертификат центра сертификации), затем укажите скачанный файл.

            3. В TraceDesk откройте «Настройки → Хосты для расшифровки HTTPS…», добавьте example.com и нажмите «Сохранить». Откройте https://example.com в браузере телефона. В журнале должна появиться строка GET для example.com с заголовками и телом ответа. Если браузер работает, а отдельное приложение выдаёт ошибку TLS, проверьте, поддерживает ли оно пользовательские сертификаты CA.
            """);
        var stop = ("Как остановить захват", "Нажмите «Остановить захват». Если TraceDesk подключал системный прокси, он восстановит прежние настройки. Чтобы оставить ручной захват, отключите системный прокси через меню рядом с кнопкой.");
        foreach (var (title, text) in CaptureGuide.Append(phone).Append(phoneCertificate).Append(stop).Concat(JournalGuide))
        {
            sections.Children.Add(Label(title));
            var detail = Note(text);
            detail.Margin = new Thickness(0, 0, 0, 6);
            sections.Children.Add(detail);
        }
        await Dialog("Справка TraceDesk", new ScrollViewer
        {
            Content = sections, MaxHeight = 510,
            HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        });
    }

    private async void OpenTour(object? sender, RoutedEventArgs e)
    {
        if (tourOpen) return;
        tourOpen = true;
        try
        {
            var guide = CaptureGuide.Concat(JournalGuide).ToArray();
            int step = 0;
            var title = Label("");
            title.FontSize = 17;
            var text = Note();
            var position = Note();
            var previous = Button("Назад", () => { });
            Window? tour = null;
            var next = Button("Далее", () => { }, primary: true);
            var skip = Button("Закрыть", () => tour?.Close());
            var check = Button("Создать тестовую запись", async () =>
            {
                try
                {
                    if (!await StartCaptureWithHttps(tour)) return;
                    UpdateCaptureStatus();
                    ShowSentExchange(await session.SendAsync(new Packet { Url = TraceSession.SampleUrl }));
                    tour?.Close();
                }
                catch (Exception ex) { Message(position, ex.Message, "Error"); }
            });
            var pane = new StackPanel { Width = 495, Margin = new Thickness(14), Spacing = 11, Children =
                { position, title, text, Row(previous, next, check, skip) } };
            tour = new Window
            {
                Title = "Знакомство с TraceDesk", CanResize = false, Content = pane,
                SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            previous.Click += (_, _) => { step--; Refresh(); };
            next.Click += (_, _) =>
            {
                if (step == guide.Length - 1) tour.Close();
                else { step++; Refresh(); }
            };
            Refresh();
            await WindowChrome.ShowDialog(tour, this, "Help");
            journalConfig = journalConfig with { TourSeen = true };
            SaveJournalConfiguration();

            void Refresh()
            {
                title.Text = guide[step].Title;
                text.Text = guide[step].Text;
                position.Text = $"{step + 1} из {guide.Length}";
                previous.IsEnabled = step > 0;
                next.Content = step == guide.Length - 1 ? "Готово" : "Далее";
                check.IsVisible = step == guide.Length - 1;
            }
        }
        finally { tourOpen = false; }
    }
}
