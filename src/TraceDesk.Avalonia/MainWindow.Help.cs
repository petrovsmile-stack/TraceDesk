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
        ("Как запустить прокси", (systemProxy is { } proxy
            ? $"Откройте меню справа от «{StartProxyLabel}». Для приложений с системным прокси выберите «{proxy.PlatformName}». "
                + (proxy.SupportsLocalhostCapture ? "Для запросов к localhost и 127.0.0.1 выберите «Windows + localhost», если приложение поддерживает этот режим. " : "")
                + $"Для ручного подключения выберите «Вручную» и укажите {Address} в настройках прокси приложения.\n\n"
                + $"Нажмите «{StartProxyLabel}». TraceDesk запомнит режим. Если прокси уже работает, смена режима применяется сразу без перезапуска."
            : $"Нажмите «{StartProxyLabel}» и укажите {Address} в настройках прокси тестового приложения.")
            + "\n\nЧтобы сменить порт, откройте «Настройки → Подключение → Порт прослушивания». Новый порт применяется при следующем запуске прокси."),
        ("Как настроить HTTPS на компьютере", "1. Откройте «Настройки → HTTPS → Управление…». "
            + (OperatingSystem.IsWindows()
                ? "Нажмите «Установить доверие для текущего пользователя». Если клиент использует собственное хранилище, экспортируйте открытый сертификат .crt и доверьте его в клиенте."
                : OperatingSystem.IsLinux()
                ? "Создайте или разблокируйте сертификат. Чтобы не вводить пароль при каждом запуске, выберите «Запомнить пароль в связке ключей». В Ubuntu запись «TraceDesk HTTPS» можно удалить в приложении «Пароли и ключи». Для Brave и Chromium нажмите «Установить доверие для браузеров», подтвердите действие и перезапустите браузер. Для клиента с отдельным хранилищем экспортируйте открытый файл .crt и импортируйте его в клиенте."
                : OperatingSystem.IsMacOS()
                ? "Создайте или разблокируйте сертификат. Нажмите «Установить доверие для HTTPS», подтвердите изменение в macOS и перезапустите браузер. В этом же окне можно проверить и удалить доверие."
                : "Создайте или разблокируйте сертификат, экспортируйте открытый файл .crt и добавьте его в доверенные сертификаты тестового клиента.")
            + (OperatingSystem.IsMacOS() ? " Чтобы при следующем запуске прокси пароль подставлялся автоматически, выберите «Запомнить в Связке ключей macOS»." : "")
            + "\n2. Откройте «Настройки → HTTPS → Хосты для расшифровки HTTPS» и добавьте точное имя тестового хоста без схемы, порта и пути. Нажмите «Сохранить».\n"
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

    private HelpWindow? helpWindow;

    private void ShowFullHelp(object? sender, RoutedEventArgs e) => OpenHelp();

    private void OpenHelp(HelpTopic? topic = null)
    {
        if (closing) return;
        if (helpWindow is { } open)
        {
            if (topic is { } selected) open.SelectTopic(selected);
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }

        var window = new HelpWindow(this, topic ?? HelpTopic.Phone);
        helpWindow = window;
        window.Closed += (_, _) => helpWindow = null;
        WindowChrome.Show(window, this, "Help");
    }

    private Task ApplyHelpCaptureSettings(Window window) => RunCaptureAction(async () =>
    {
        var proxy = systemProxy;
        var target = proxy?.ActiveTarget;
        bool captureLocalhost = proxy?.CapturesLocalhost == true;
        var restored = ProxyRestoreResult.None;
        if (session.Running)
        {
            if (proxy?.OwnsRecovery == true) restored = await Task.Run(proxy.Restore);
            await session.StopAsync();
        }

        if (!await StartCaptureWithHttps(window)) return;
        if (proxy != null && target != null && restored == ProxyRestoreResult.Restored)
            await EnableSystemCapture(proxy, target, captureLocalhost, stopOnFailure: true);
    });

    private async Task<bool> OpenPhoneCheckInJournal(HelpWindow source, long id)
    {
        await session.FlushJournalAsync();
        await session.IndexReady;
        if (closing || helpWindow != source || session.FindEntry(id) is not { } entry) return false;

        ShowWorkspace(journalPane);
        RefreshJournal();
        if (entries.TryGetValue(id, out var visible) && visibleEntries.ContainsSorted(visible))
        {
            Journal.SelectedItem = visible;
            Journal.ScrollIntoView(visible, null);
        }
        else
        {
            var state = ReadJournalState() with
            {
                Search = TraceSession.SampleUrl, HostSearch = "", Filter = new(0, 0, []), SetName = null,
                Hosts = [], Paths = [], Apps = [], Devices = entry.DeviceId is { } device ? [device] : [],
                Step = null, AutoScroll = false, Selection = [id], Anchor = id, Sort = []
            };
            var pane = new JournalPane(nextJournalNumber++, state) { Title = "Проверка телефона" };
            AddWorkspace(pane, pane.Title, $"journal-{pane.Number}");
        }
        source.Close();
        Activate();
        return true;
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
