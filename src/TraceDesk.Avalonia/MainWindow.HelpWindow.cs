using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private enum HelpTopic { Capture, Phone, Https, Journal, Troubleshooting }

    private sealed class HelpWindow : Window
    {
        private const double NavigationWidth = 200;
        private readonly MainWindow owner;
        private readonly Dictionary<HelpTopic, Button> topicButtons = [];
        private readonly ScrollViewer article = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        private readonly TextBlock captureStatus = Note();
        private readonly TextBlock captureHint = Note();
        private readonly TextBlock captureError = Note();
        private readonly TextBlock checkStatus = Note();
        private readonly TextBlock checkHint = Note();
        private readonly TextBlock copyStatus = Note();
        private readonly SelectableTextBlock host = AddressValue("—");
        private readonly SelectableTextBlock port = AddressValue("—");
        private readonly Button applyCapture;
        private readonly Button copyHost;
        private readonly Button copyPort;
        private readonly Button openResult;
        private readonly Button httpsNext;
        private readonly Expander troubleshooting;
        private readonly StackPanel phonePage;
        private Bitmap? androidBitmap;
        private (string Host, int Port)? endpoint;
        private long checkAfter;
        private TraceSession.PhoneProbe? lastCheck;
        private bool closed;

        internal HelpWindow(MainWindow owner, HelpTopic initial)
        {
            this.owner = owner;
            Title = "Справка TraceDesk";
            Width = 780;
            Height = 670;
            MinWidth = 540;
            MinHeight = 450;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var navigation = new WrapPanel { Orientation = Orientation.Vertical, ItemWidth = NavigationWidth - 18 };
            foreach (var (topic, icon) in new (HelpTopic, string)[]
            {
                (HelpTopic.Capture, "Play"), (HelpTopic.Phone, "Devices"), (HelpTopic.Https, "Lock"),
                (HelpTopic.Journal, "Search"), (HelpTopic.Troubleshooting, "Help")
            })
            {
                string title = TopicTitle(topic);
                var button = Button(title, () => SelectTopic(topic));
                var label = new Grid { ColumnDefinitions = new("16,*"), ColumnSpacing = 7 };
                Add(label, new IconGlyph { Kind = icon }, 0);
                Add(label, Text(title), 0, 1);
                button.Content = label;
                AutomationProperties.SetName(button, title);
                button.Classes.Add("workspaceTab");
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.Margin = new Thickness(0, 0, 0, 3);
                topicButtons.Add(topic, button);
                navigation.Children.Add(button);
            }
            var sidebar = new Border
            {
                Child = navigation, Width = NavigationWidth, Padding = new Thickness(8),
                BorderThickness = new Thickness(0, 0, 1, 0)
            };
            sidebar.Bind(Border.BackgroundProperty, new DynamicResourceExtension("SurfaceAlt"));
            sidebar.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Line"));
            DockPanel.SetDock(sidebar, Dock.Left);
            var content = new DockPanel { Children = { sidebar, article } };
            content.SizeChanged += (_, e) =>
            {
                bool compact = e.NewSize.Width < 590;
                var orientation = compact ? Orientation.Horizontal : Orientation.Vertical;
                if (navigation.Orientation == orientation) return;
                navigation.Orientation = orientation;
                navigation.ItemWidth = compact ? double.NaN : NavigationWidth - 18;
                sidebar.Width = compact ? double.NaN : NavigationWidth;
                sidebar.BorderThickness = compact ? new Thickness(0, 0, 0, 1) : new Thickness(0, 0, 1, 0);
                foreach (var button in topicButtons.Values)
                    button.Margin = compact ? new Thickness(0, 0, 4, 3) : new Thickness(0, 0, 0, 3);
                DockPanel.SetDock(sidebar, compact ? Dock.Top : Dock.Left);
            };
            Content = content;

            applyCapture = Button(StartManualLabel, async () => await owner.ApplyHelpCaptureSettings(this), primary: true);
            openResult = Button("Открыть в журнале", async () => await ShowProbe(), primary: true);
            httpsNext = Button("Настроить HTTPS", () => SelectTopic(HelpTopic.Https));
            captureError.IsVisible = copyStatus.IsVisible = false;
            foreach (var status in new[] { captureStatus, captureError, checkStatus, copyStatus })
                AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            (var hostPanel, copyHost) = ProxyField("Имя хоста", host, "Скопировать имя хоста");
            (var portPanel, copyPort) = ProxyField("Порт", port, "Скопировать порт");
            var address = new Grid { ColumnDefinitions = new("2*,*"), ColumnSpacing = 8 };
            Add(address, hostPanel, 0);
            Add(address, portPanel, 0, 1);
            var openSettings = Button("Настройки подключения", async () => await owner.ShowSettingsWindow(SettingsPage.Connection, this));
            var access = Step("1", "Доступ по сети", openSettings, captureStatus, address, captureHint, applyCapture, captureError);

            var android = Text("В приложении «Настройки» откройте текущую сеть Wi-Fi. При необходимости нажмите «Изменить». В дополнительных настройках выберите «Прокси-сервер → Вручную» и заполните поля «Имя хоста прокси-сервера» и «Порт прокси-сервера» данными из шага 1.");
            var iphone = Text("Откройте «Настройки → Wi-Fi → ⓘ рядом с подключённой сетью → Настройка прокси → Вручную». Заполните поля «Сервер» и «Порт» данными из шага 1.");
            var androidScreen = AndroidScreen();
            var chooseAndroid = Button("Android", null);
            var chooseIphone = Button("iPhone", null);
            chooseAndroid.Click += (_, _) => SetPhonePlatform(true);
            chooseIphone.Click += (_, _) => SetPhonePlatform(false);
            SetPhonePlatform(true);
            var phoneActions = Step("2", "Настройки телефона", Row(chooseAndroid, chooseIphone),
                Note("Подключите телефон по Wi-Fi к той же локальной сети, что и компьютер."),
                android, iphone, Text("Нажмите «Сохранить». После работы верните прежние настройки прокси."), androidScreen);

            var sampleUrl = AddressValue(TraceSession.SampleUrl);
            var sampleBar = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 7 };
            Add(sampleBar, sampleUrl, 0);
            Add(sampleBar, CopyButton("Скопировать тестовый адрес", sampleUrl), 0, 1);
            troubleshooting = new Expander
            {
                Header = "Страница не открывается",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel
                {
                    Spacing = 7,
                    Children =
                    {
                        Text("Сверьте IP и порт с шагом 1. В гостевой сети Wi-Fi устройства могут быть изолированы."),
                        Text("Проверьте входящие подключения к порту TraceDesk в брандмауэре. Для виртуальной машины с NAT нужен сетевой мост или проброс порта через хост."),
                        Button("Как найти IPv4 компьютера", () => SelectTopic(HelpTopic.Troubleshooting))
                    }
                }
            };
            var results = new WrapPanel { Children = { openResult, httpsNext } };
            openResult.Margin = new Thickness(0, 0, 6, 3);
            var check = Step("3", "Проверка", null,
                Text("Введите этот адрес в браузере телефона. TraceDesk покажет, когда получит запрос."),
                Panel(sampleBar), checkStatus, checkHint, results, troubleshooting, copyStatus);
            phonePage = Page(HelpTopic.Phone, access, phoneActions, check);
            SelectTopic(initial);
            RefreshCapture();
            Opened += (_, _) => topicButtons[initial].Focus();
            owner.session.PhoneProbeCompleted += OnPhoneProbe;
            Closed += (_, _) =>
            {
                closed = true;
                owner.session.PhoneProbeCompleted -= OnPhoneProbe;
                androidBitmap?.Dispose();
            };
            KeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
                Close();
                e.Handled = true;
            };

            void SetPhonePlatform(bool isAndroid)
            {
                android.IsVisible = androidScreen.IsVisible = isAndroid;
                iphone.IsVisible = !isAndroid;
                chooseAndroid.Classes.Set("primary", isAndroid);
                chooseIphone.Classes.Set("primary", !isAndroid);
            }
        }

        internal void SelectTopic(HelpTopic topic)
        {
            foreach (var (item, button) in topicButtons)
                button.Classes.Set("current", item == topic);
            article.Content = topic switch
            {
                HelpTopic.Capture => Page(topic, Text(owner.CaptureGuide[0].Text),
                    Heading("Как проверить подключение"), Text(owner.CaptureGuide[2].Text),
                    Text($"Нажмите «{StopProxyLabel}», чтобы завершить работу прокси. Если TraceDesk подключал системный прокси, он восстановит прежние настройки. Чтобы отключить системный прокси и продолжить захват с телефона, выберите «Вручную» в меню справа от «{StopProxyLabel}»."),
                    Button("Подключить телефон", () => SelectTopic(HelpTopic.Phone))),
                HelpTopic.Phone => phonePage,
                HelpTopic.Https => Page(topic, Heading("Компьютер"), Text(owner.CaptureGuide[1].Text),
                    Heading("Телефон"), Text("Сначала проверьте подключение телефона. В «Настройки → HTTPS → Управление…» нажмите «Установить на телефон…» и откройте показанный адрес через прокси TraceDesk."),
                    Text("На Android скачайте .crt и установите как сертификат CA. На iPhone откройте ссылку в Safari, установите загруженный профиль, затем включите полное доверие к TraceDesk в «Основные → Об этом устройстве → Доверие сертификатам»."),
                    Button("Открыть настройки сертификата", async () => await owner.ShowCertificateSettings(this))),
                HelpTopic.Journal => Page(topic, Text(JournalGuide[0].Text), Text(JournalGuide[1].Text), Text(JournalGuide[2].Text),
                    Heading("Правила обработки трафика"), Text(JournalGuide[3].Text),
                    Button("Перейти к поиску в журнале", () =>
                    {
                        owner.ShowWorkspace(owner.journalPane);
                        Close();
                        owner.Activate();
                        owner.FocusUrlSearch(null, new RoutedEventArgs());
                    })),
                _ => Page(topic, Heading("Нужен IPv4 компьютера"),
                    Text(OperatingSystem.IsWindows()
                        ? "Откройте «Параметры Windows → Сеть и Интернет → Ethernet» или «Wi-Fi → свойства подключённой сети». Выберите этот IPv4 в «Настройки → Подключение»."
                        : "Найдите IPv4 подключённого сетевого интерфейса в системных настройках сети. Выберите этот адрес в «Настройки → Подключение»."),
                    Heading("В журнале нет запроса"),
                    Text("Если на телефоне появился JSON, проверьте фильтры журнала и правила записи для tracedesk.test. Если страница не открывается, сверьте настройки телефона с фактическим адресом и портом TraceDesk."),
                    Button("К подключению телефона", () => SelectTopic(HelpTopic.Phone)))
            };
            article.Offset = default;
        }

        internal void RefreshCapture(bool busy = false)
        {
            var session = owner.session;
            string? address = session.NetworkAddress?.ToString();
            bool running = session.Running;
            bool pending = running && (address != owner.settings.NetworkAddress || session.Port != owner.settings.Port);
            (string Host, int Port)? live = running && !pending && !busy && address != null ? (address, session.Port) : null;
            if (endpoint != live)
            {
                endpoint = live;
                checkAfter = session.LastExchangeId;
                lastCheck = null;
            }

            if (busy) captureError.IsVisible = false;
            string status = busy ? "Применяем настройки прокси…" :
                pending ? "Параметры подключения сохранены" :
                !running ? ProxyStopped :
                address == null ? "Прокси активен · Только этот компьютер" : "Прокси активен · Доступ по сети";
            Message(captureStatus, status, live.HasValue ? "Live" : "Muted");
            captureHint.Text = pending ? "Перезапустите прокси, чтобы применить сетевые настройки." :
                live.HasValue ? "Возьмите эти значения для настроек Wi-Fi на телефоне." :
                owner.settings.NetworkAddress == null ? "В разделе «Подключение» выберите IPv4 компьютера в локальной сети." :
                "Запустите прокси, чтобы получить адрес и порт для телефона.";
            host.Text = live?.Host ?? (running && !pending && !busy ? "127.0.0.1" : "—");
            port.Text = running && !pending && !busy ? session.Port.ToString() : "—";
            copyHost.IsEnabled = copyPort.IsEnabled = live.HasValue;
            applyCapture.Content = pending ? "Перезапустить прокси" : StartManualLabel;
            applyCapture.IsVisible = pending || !running && owner.settings.NetworkAddress != null;
            applyCapture.IsEnabled = !busy;
            RefreshCheck();
        }

        internal void ShowCaptureError(string text)
        {
            captureError.IsVisible = true;
            Message(captureError, text, "Error");
        }

        private void OnPhoneProbe(TraceSession.PhoneProbe probe) => Dispatcher.UIThread.Post(() =>
        {
            if (closed || endpoint == null || !owner.session.Running || probe.Id <= checkAfter ||
                lastCheck is { } current && probe.Id <= current.Id) return;
            lastCheck = probe;
            RefreshCheck();
        });

        private void RefreshCheck()
        {
            string status = endpoint == null ? "Сначала включите доступ по локальной сети." :
                lastCheck is { } result ? $"Получен GET /items с {result.ClientAddress} · HTTP {result.Status}" :
                "Ожидаем тестовый запрос с телефона.";
            Message(checkStatus, status, lastCheck is { Status: 200 } ? "Live" : "Muted");
            checkHint.Text = lastCheck switch
            {
                { QueuedForJournal: false } => "Проверьте правила записи для tracedesk.test, чтобы видеть запросы в журнале.",
                { Status: not 200 } => "Телефон дошёл до TraceDesk. Если JSON не открылся, проверьте ответ и правила для tracedesk.test.",
                _ => ""
            };
            checkHint.IsVisible = !string.IsNullOrEmpty(checkHint.Text);
            openResult.IsVisible = lastCheck is { QueuedForJournal: true };
            httpsNext.IsVisible = lastCheck is { Status: 200 };
        }

        private async Task ShowProbe()
        {
            if (lastCheck is not { QueuedForJournal: true } result) return;
            openResult.IsEnabled = false;
            try
            {
                if (await owner.OpenPhoneCheckInJournal(this, result.Id) || closed) return;
                checkHint.Text = "Запись уже удалена или не сохранилась. Повторите проверку, чтобы получить новый запрос.";
                checkHint.IsVisible = true;
            }
            catch (Exception ex) when (IsEditableError(ex))
            {
                checkHint.Text = ex.Message;
                checkHint.IsVisible = true;
            }
            finally { openResult.IsEnabled = true; }
        }

        private (Border Panel, Button Copy) ProxyField(string label, SelectableTextBlock value, string action)
        {
            var copy = CopyButton(action, value);
            var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 6 };
            Add(row, value, 0);
            Add(row, copy, 0, 1);
            return (Panel(new StackPanel { Children = { Note(label), row } }), copy);
        }

        private Button CopyButton(string label, SelectableTextBlock value)
        {
            var button = new Button
            {
                Content = new IconGlyph { Kind = "Copy", Width = 14, Height = 14 }, Classes = { "tool", "iconOnly" }
            };
            AutomationProperties.SetName(button, label);
            ToolTip.SetTip(button, label);
            button.Click += async (_, _) =>
            {
                var icon = (IconGlyph)button.Content!;
                try
                {
                    if (Clipboard == null) throw new InvalidOperationException("Буфер обмена недоступен.");
                    await Clipboard.SetTextAsync(value.Text ?? "");
                    Message(copyStatus, "Скопировано в буфер обмена.");
                    copyStatus.IsVisible = true;
                    icon.Kind = "Check";
                    await Task.Delay(TimeSpan.FromSeconds(1.2));
                    icon.Kind = "Copy";
                }
                catch (Exception ex)
                {
                    Message(copyStatus, ex.Message, "Error");
                    copyStatus.IsVisible = true;
                }
            };
            return button;
        }

        private Expander AndroidScreen()
        {
            var screen = new Expander
            {
                Header = "Показать экран Android",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            screen.PropertyChanged += (_, e) =>
            {
                if (e.Property != Expander.IsExpandedProperty || !screen.IsExpanded || screen.Content != null) return;
                try
                {
                    string path = Path.Combine(Path.GetDirectoryName(AndroidSetupGuidePath)!, "android", "android-proxy-setup.png");
                    using var file = File.OpenRead(path);
                    androidBitmap = Bitmap.DecodeToWidth(file, 440);
                    var size = androidBitmap.PixelSize;
                    var image = new Image
                    {
                        Source = new CroppedBitmap
                        {
                            Source = androidBitmap,
                            SourceRect = new PixelRect(0, (int)(size.Height * .26), size.Width, (int)(size.Height * .122))
                        },
                        MaxWidth = 440, HorizontalAlignment = HorizontalAlignment.Left
                    };
                    AutomationProperties.SetName(image, "Android: прокси-сервер в режиме «Вручную»");
                    screen.Content = image;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    AppDiagnostics.Error("Не удалось открыть снимок Android", ex);
                    screen.Content = Note("Прокси-сервер → Вручную");
                }
            };
            return screen;
        }

        private static string TopicTitle(HelpTopic topic) => topic switch
        {
            HelpTopic.Capture => StartProxyLabel,
            HelpTopic.Phone => "Подключить телефон",
            HelpTopic.Https => "Настроить HTTPS",
            HelpTopic.Journal => "Найти запрос",
            _ => "Устранить неполадку"
        };

        private static StackPanel Page(HelpTopic topic, params Control[] children)
        {
            var title = Heading(TopicTitle(topic));
            title.FontSize = 21;
            var page = new StackPanel { Spacing = 10, Margin = new Thickness(17, 14), Children = { title } };
            foreach (var child in children) page.Children.Add(child);
            return page;
        }

        private static StackPanel Step(string count, string title, Control? action, params Control[] children)
        {
            var divider = new Border { Height = 1 };
            divider.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Line"));
            var badge = new Border
            {
                Width = 21, Height = 21, CornerRadius = new CornerRadius(11),
                Child = new TextBlock { Text = count, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            badge.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Selection"));
            var header = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 8 };
            Add(header, badge, 0);
            Add(header, Heading(title), 0, 1);
            if (action != null) Add(header, action, 0, 2);
            var section = new StackPanel { Spacing = 7, Children = { divider, header } };
            foreach (var child in children) section.Children.Add(child);
            return section;
        }

        private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

        private static TextBlock Heading(string text) => new()
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };

        private static SelectableTextBlock AddressValue(string text)
        {
            var value = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            value.Bind(SelectableTextBlock.FontFamilyProperty, new DynamicResourceExtension("CodeFont"));
            return value;
        }
    }
}
