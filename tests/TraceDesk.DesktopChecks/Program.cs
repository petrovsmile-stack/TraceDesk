using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using TraceDesk.Core;
using TraceDesk.Desktop;
using ResourceLocation = TraceDesk.Desktop.ResourceLocation;

internal static partial class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        int result = 1;
        var app = new App(false) { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        app.Startup += async (_, _) =>
        {
            try
            {
                if (args is ["--url-search"])
                {
                    var testData = Directory.CreateTempSubdirectory("tracedesk-url-search-");
                    try { await CheckUrlSearch(testData.FullName, new TestProxySettings()); }
                    finally { testData.Delete(true); }
                }
                else await Check(app, args is ["--images", var directory] ? Path.GetFullPath(directory) : null);
                result = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { app.Shutdown(result); }
        };
        app.Run(); return result;
    }

    private static int AvailablePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(); return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task Check(App app, string? images)
    {
        var builder = WebApplication.CreateBuilder();
        int serverPort = AvailablePort();
        builder.WebHost.UseUrls($"http://127.0.0.1:{serverPort}");
        await using var fixture = builder.Build();
        fixture.MapGet("/preview-test.png", () => Results.Bytes(Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGMQaHgAAAIUAXF+URkaAAAAAElFTkSuQmCC"), "image/png"));
        fixture.MapGet("/broken-image", () => Results.Bytes(new byte[] {1,2,3}, "image/png"));
        fixture.MapGet("/cached.jpg", () => Results.StatusCode(304));
        fixture.MapMethods("/{**path}", ["GET","POST","PATCH"], async (HttpRequest req) =>
        {
            using var reader = new StreamReader(req.Body);
            return Results.Json(new { method = req.Method, path = req.Path.Value, body = await reader.ReadToEndAsync() });
        });
        await fixture.StartAsync();
        var data = Path.Combine(Path.GetTempPath(), "TraceDesk-desktop-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        int proxyPort = AvailablePort();
        File.WriteAllText(Path.Combine(data, "listener-port.txt"), proxyPort.ToString());
        var firstUrl = $"http://127.0.0.1:{serverPort}/first";
        var secondUrl = $"http://127.0.0.1:{serverPort}/second?q=2";
        var settings = new TestProxySettings();
        var window = new MainWindow(data, settings) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        if (images != null)
        {
            window.WindowStyle = WindowStyle.None;
            window.ResizeMode = ResizeMode.NoResize;
            window.Width = 1200;
            window.Height = 760;
        }
        window.Show(); window.UpdateLayout();
        try
        {
            await CheckCaption(window);
            await CheckJournalShortcuts(Path.Combine(data, "journal-shortcuts"), settings);
            await CheckDiskJournalUi(Path.Combine(data,"disk-journal"),settings);
            await CheckWelcomeAndHelp(Path.Combine(data, "welcome"), settings);
            var settingsMenu = (MenuItem)window.GeneralSettingsItem.Parent;
            foreach (var (menuTitle, dialogTitle, example, fields) in new[]
            {
                ("Список HTTPS-хостов", "HTTPS-хосты", "CONNECT", 1),
                ("Хосты для журнала…", "Хосты для журнала", "*.example.test", 2)
            })
            {
                var menuItem = settingsMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, menuTitle));
                InModal(dialogTitle, () => InvokeMenu(menuItem), dialog =>
                {
                    var hint = Children<TextBlock>(dialog).Single(block => block.Text.Contains(example));
                    CheckThat(hint.IsVisible && hint.TextWrapping == TextWrapping.Wrap, "встроенная справка в окне " + dialogTitle);
                    CheckThat(Children<TextBox>(dialog).Count(box => box.IsVisible && box.ActualHeight >= 60) == fields,
                        "справка оставляет место для ввода хостов в окне " + dialogTitle);
                });
            }
            await CheckResourceLocation(Path.Combine(data, "resources-check"));
            await CheckRuleFlags(window, data);
            await CheckPinnedPaths(Path.Combine(data, "pinned-paths"), settings);
            await CheckApplicationSources(Path.Combine(data, "applications"), settings);
            await CheckBreakpointQueue(Path.Combine(data, "breakpoint-queue"), serverPort);
            await CheckMcp(serverPort);
            CheckJsonColors(window, data);
            Snapshot(window, images, "ui-empty.png");
            await CheckCaptureControls(window, proxyPort, settings);
            using var client = new HttpClient(new HttpClientHandler { Proxy = new WebProxy("127.0.0.1",proxyPort),UseProxy = true });
            (await client.GetAsync(firstUrl)).EnsureSuccessStatusCode();
            await WaitUntil(()=>window.Journal.Items.Count==1);
            CheckJournalCopy(window);
            await CheckExchangeComparison(window, () => client.GetStringAsync(secondUrl), data);
            await CheckAliasScopes(window, window.Journal.Items.Cast<Exchange>().Single(row => row.Request.Url == firstUrl), data, settings);
            CheckThat(((Exchange)window.Journal.Items[0]).Request.Url == secondUrl &&
                window.Journal.Columns.Single(c => c.SortMemberPath == "Started").SortDirection == System.ComponentModel.ListSortDirection.Descending,
                "новый запрос сверху, стрелка вниз у времени");
            window.Journal.SelectedItem=window.Journal.Items.Cast<Exchange>().Single(x=>x.Request.Url==firstUrl);
            var first = (Exchange)window.Journal.SelectedItem;
            Click(window.LayoutButton);
            CheckThat(ReferenceEquals(window.Journal.SelectedItem,first)&&Grid.GetColumn(window.Inspector)==2,"правая компоновка");
            Click(window.LayoutButton);
            CheckThat(ReferenceEquals(window.Journal.SelectedItem,first)&&Grid.GetRow(window.Inspector)==2,"нижняя компоновка");
            var grid = window.Journal;
            grid.UpdateLayout();
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(grid.Items.Cast<Exchange>().Single(x=>x.Request.Url==secondUrl));
            var cells = Children<DataGridCell>(row).ToArray();
            var cell = cells.First(c=>(string)c.Column.Header=="URL");
            var right = new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Right) { RoutedEvent = Mouse.PreviewMouseDownEvent };
            cell.RaiseEvent(right);
            CheckThat(((Exchange)grid.SelectedItem).Request.Url==secondUrl,"адресат правого клика");
            var prepare=typeof(MainWindow).GetMethod("JournalMenuOpening",BindingFlags.NonPublic|BindingFlags.Instance)!;
            prepare.Invoke(window,[grid,null]);
            var menu=grid.ContextMenu;
            var tint = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Цвет алиаса, URL и пути"));
            CheckThat(tint.Items.OfType<MenuItem>().Count(item => item.Icon is Border) == 10 &&
                ThemeManager.Themes.All(theme => ThemeManager.EndpointTints
                    .Select(color => ThemeManager.Swatch(theme.Id, color.Key).ToString()).Distinct().Count() == 10),
                "в меню десять разных цветов для каждой темы");
            var tinted = (Exchange)grid.SelectedItem;
            InvokeMenu(tint.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Оранжевый")));
            CheckThat(tinted.EndpointColor == "EndpointOrange" &&
                File.ReadAllText(Path.Combine(data, "journal-preferences.json")).Contains("EndpointOrange"),
                "цвет назначен и сохранён");
            InvokeMenu(tint.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Сбросить")));
            CheckThat(tinted.EndpointColor == "", "цвет сброшен");
            var copyCurl = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Копировать как cURL"));
            CheckThat(copyCurl.IsEnabled && copyCurl.Items.OfType<MenuItem>().Any(item =>
                Equals(item.Header, "Скопировать команду Bash") && item.IsEnabled), "экспорт Bash из меню запроса");
            var edit=menu.Items.OfType<MenuItem>().First(x=>x.Header?.ToString()=="Изменить и повторить");
            edit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var editor=app.Windows.Cast<Window>().Single(w=>w.Title.StartsWith("Изменить и повторить"));
            editor.Opacity=0;editor.UpdateLayout();
            var inputs=Children<TextBox>(editor).ToArray();
            var url=inputs.Single(t=>t.Text==secondUrl);
            var method=inputs.Single(t=>t.Text=="GET");
            method.Text="PATCH";url.Text=firstUrl+"?changed=1";
            var tabs=Children<TabControl>(editor).Single();
            tabs.SelectedItem=tabs.Items.OfType<TabItem>().Single(t=>t.Header?.ToString()=="Тело");
            editor.UpdateLayout();
            var body=Children<JsonTextView>(editor).Single(t=>!t.IsReadOnly);
            body.Text="{\"changed\":true}";
            body.Document.Insert(body.Text.Length, " ");
            body.Select(2, 7);
            await Task.Delay(180);
            CheckThat(body.SelectedText == "changed" && body.Undo() && body.Text == "{\"changed\":true}",
                "выделение и отмена редактирования после подсветки JSON");
            Click(Children<Button>(editor).Single(b=>b.Content?.ToString()=="Отправить"));
            await WaitUntil(()=>grid.Items.Count==3);
            var changed=grid.Items.Cast<Exchange>().Single(x=>x.Request.Method=="PATCH");
            CheckThat(changed.ParentId.HasValue && changed.Request.Url==firstUrl+"?changed=1" && changed.Response.Text.Contains("PATCH"),"изменить и повторить");
            editor.Close();
            InvokeMenu(window.ComposeItem);
            var empty=app.Windows.Cast<Window>().Single(w=>w.Title=="Новый запрос");
            empty.Opacity=0;empty.UpdateLayout();
            var newUrl=Children<TextBox>(empty).Single(t=>!t.AcceptsReturn&&!t.IsReadOnly&&t.Text.Length==0);
            var importedUrl = firstUrl + "?ids=123%2C456";
            InModal("Импорт cURL", () => Click(FindButton(empty, "Вставить cURL…")), dialog =>
            {
                Children<TextBox>(dialog).Single().Text = $"curl --disable --globoff --request 'GET' --url '{importedUrl}' --header 'X-Test: \"Demo\";v=\"1\"' --header 'Accept-Encoding: gzip' --header 'Accept-Encoding: br'";
                Click(FindButton(dialog, "Сохранить"));
            });
            var importedTabs = Children<TabControl>(empty).Single().Items.OfType<TabItem>().ToArray();
            CheckThat(newUrl.Text == importedUrl && ((PairEditor)importedTabs[0].Content).Values().Count == 3 &&
                ((PairEditor)importedTabs[1].Content).Values().Single().Value == "123,456", "вставка Bash cURL в редактор запроса");
            newUrl.Text=firstUrl+"/new";
            Click(Children<Button>(empty).Single(b=>b.Content?.ToString()=="Отправить"));
            await WaitUntil(()=>grid.Items.Count==4);
            CheckThat(grid.Items.Cast<Exchange>().Single(x=>x.Request.Url==firstUrl+"/new").ParentId==null,"новый запрос");
            empty.Close();
            await CheckMap(window, client, menu, secondUrl, data);
            await WaitUntil(() => grid.Items.Cast<Exchange>().Any(x => x.Response.Status == 202));
            grid.SelectedItem = grid.Items.Cast<Exchange>().Last(x => x.Response.Status == 202);
            window.ResponseTabs.SelectedIndex = 1;
            CheckThat(window.SelectedMapButton.IsVisible && window.SelectedMapButton.IsEnabled,
                "действие подмены в панели выбранного обмена");
            InModal("Локальная подмена ответа", () => Click(window.SelectedMapButton), dialog =>
            {
                CheckThat(Children<JsonTextView>(dialog).Any(field => field.Text.Contains("\"count\":9")),
                    "подмена из инспектора открывает актуальный файл");
                Click(FindButton(dialog, "Отмена"));
            });
            var inspected = grid.SelectedItem;
            grid.UnselectAll();
            foreach (var selected in grid.Items.Cast<Exchange>().Take(3)) grid.SelectedItems.Add(selected);
            prepare.Invoke(window,[grid,null]);
            CheckThat(grid.ContextMenu.Items.Cast<MenuItem>().Select(item=>item.Header).SequenceEqual(
                new[] { "Копировать URL выбранных запросов", "Экспортировать выбранные запросы в HAR", "Удалить из журнала" }),
                "для трёх строк доступны только групповые команды");
            grid.UnselectAll();
            grid.SelectedItem = inspected;
            Snapshot(window, images, "ui-populated.png");
            int nextPort = AvailablePort();
            InModal("Общие настройки", () => InvokeMenu(window.GeneralSettingsItem), dialog =>
            {
                var box = Children<TextBox>(dialog).Single(t => t.Name == "ListenerPort");
                var save = FindButton(dialog, "Сохранить порт");
                box.Text = "65536";
                Click(save);
                CheckThat(File.ReadAllText(Path.Combine(data, "listener-port.txt")) == proxyPort.ToString(), "неверный порт отклонён");
                box.Text = nextPort.ToString();
                Click(save);
                CheckThat(window.Listener.Text == $"127.0.0.1:{proxyPort}", "текущий слушатель продолжил работу");
                CheckThat(File.ReadAllText(Path.Combine(data, "listener-port.txt")) == nextPort.ToString(), "порт сохранён");
                dialog.Close();
            });
            Click(window.StopButton);
            await WaitUntil(()=>window.StartButton.IsEnabled);
            Click(window.StartButton);
            await WaitUntil(()=>window.StopButton.IsEnabled && window.Listener.Text == $"127.0.0.1:{nextPort}");
            using var portCheck = new TcpClient();
            await portCheck.ConnectAsync(IPAddress.Loopback, nextPort);
            portCheck.Close();
            Click(window.StopButton);
            await WaitUntil(()=>window.StartButton.IsEnabled);
            Console.WriteLine("PASS WPF: порт в настройках, проверка диапазона, сохранение и переключение слушателя.");
            Console.WriteLine("PASS WPF: обе компоновки, выбор, контекстное меню, редактор и повтор, новый запрос, запуск и остановка.");
            await CheckJournalNavigation(window, data, nextPort, serverPort, settings);
            await CheckUrlSearch(Path.Combine(data, "url-search"), settings);
            await CheckJournalColumns(window, data, settings);
            await CheckAppearance(window, data, settings, images);
            await CheckInspectorFeatures(data, settings);
            await CheckHttpPreview(Path.Combine(data, "http-preview"), serverPort, settings);
            Click(window.SystemProxyButton);
            await WaitUntil(() => settings.Read() != settings.Original && window.StopButton.IsEnabled);
            Click(window.CaptionClose);
            window.Close();
            CheckThat(window.IsLoaded, "повторное закрытие дожидается остановки");
            await WaitUntil(() => !window.IsLoaded);
            CheckThat(settings.Read() == settings.Original, "при закрытии восстановлен профиль прокси");
            Console.WriteLine("PASS WPF: двойное закрытие при активном системном прокси.");
        }
        finally
        {
            if (window.IsLoaded) window.Close();
            await WaitUntil(()=>!window.IsLoaded);
            await fixture.StopAsync();
            Directory.Delete(data,true);
        }
    }

    private static async Task CheckWelcomeAndHelp(string profile, TestProxySettings settings)
    {
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "listener-port.txt"), AvailablePort().ToString());
        MainWindow Open()
        {
            var owner = new MainWindow(profile, settings) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
            owner.Show();
            return owner;
        }
        var window = Open();
        try
        {
            InModal("Знакомство с TraceDesk", window.ShowFirstRunGuide, dialog =>
            {
                Click(FindButton(dialog, "Далее"));
                CheckThat(Children<TextBlock>(dialog).Any(t => t.Text == "Трафик браузера и HTTPS"), "переход ко второму шагу");
                Click(FindButton(dialog, "Назад"));
                Click(FindButton(dialog, "Пропустить"));
            });
            CheckThat(!window.StopButton.IsEnabled && settings.Read() == settings.Original, "пропуск не включает захват");
        }
        finally { window.Close(); await WaitUntil(() => !window.IsLoaded); }
        window = Open();
        try
        {
            bool repeated = false;
            var guard = window.Dispatcher.InvokeAsync(() =>
            {
                var tour = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Title == "Знакомство с TraceDesk");
                repeated = tour != null;
                tour?.Close();
            }, DispatcherPriority.ApplicationIdle);
            window.ShowFirstRunGuide();
            await guard.Task;
            CheckThat(!repeated, "знакомство показано один раз для профиля");
            InModal("Справка TraceDesk", () => ApplicationCommands.Help.Execute(null, window), dialog =>
            {
                var picker = Children<ComboBox>(dialog).Single();
                picker.SelectedIndex = picker.Items.Count - 1;
                CheckThat(Children<TextBlock>(dialog).Any(t => t.Text.Contains("правую границу")), "справка открывает выбранный раздел");
            });
            InModal("Знакомство с TraceDesk", () => InvokeMenu(window.TourItem), dialog => Click(FindButton(dialog, "Отправить тестовый GET")));
            await WaitUntil(() => window.Journal.SelectedItem is Exchange entry && entry.Request.Url == TraceSession.SampleUrl && entry.Response.Status == 200);
            CheckThat(settings.Read() == settings.Original, "пример выполняется через локальный слушатель");
        }
        finally { window.Close(); await WaitUntil(() => !window.IsLoaded); }
        Console.WriteLine("PASS WPF: первичное знакомство, пропуск, повторный запуск, справка и тестовый GET.");
    }

    private static async Task CheckDiskJournalUi(string profile, TestProxySettings settings)
    {
        await using (var seed=new TraceSession(profile,settings))
        {
            seed.Import(Enumerable.Range(1,6).Select(i => new JournalImport.Entry(
                new Packet { Url="https://example.test/"+i },new Packet { Status=200,Body=[(byte)i] },
                DateTimeOffset.UtcNow,1,null)));
        }
        for (int pass=0; pass<2; pass++)
        {
            var window=new MainWindow(profile,settings) { Opacity=0,ShowActivated=false,ShowInTaskbar=false };
            window.Show();
            try
            {
                if (pass==0)
                {
                    var grid = window.Journal;
                    grid.UnselectAll();
                    foreach (var row in grid.Items.Cast<Exchange>().Where(row => row.Id > 3)) grid.SelectedItems.Add(row);
                    typeof(MainWindow).GetMethod("JournalMenuOpening", BindingFlags.NonPublic | BindingFlags.Instance)!
                        .Invoke(window, [grid, null]);
                    InvokeMenu(grid.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Удалить из журнала")));
                    CheckThat(grid.Items.Cast<Exchange>().Select(row => row.Id).ToHashSet().SetEquals([1L,2L,3L]),
                        "групповое удаление сохраняет остальные запросы");
                }
                CheckThat(window.Journal.Items.Count==(pass==0?3:2),"восстановление журнала при открытии окна");
                string SizeText(int limit)
                {
                    var culture=System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
                    var bytes=new FileInfo(Path.Combine(profile,"journal.sqlite")).Length;
                    return (bytes/1_000_000m).ToString("N2",culture)+" / "+limit.ToString("N0",culture)+" МБ";
                }
                CheckThat(window.JournalSizeLabel.Text==SizeText(pass==0?1000:5),"размер и лимит файла при открытии");
                InModal("Общие настройки",()=>InvokeMenu(window.GeneralSettingsItem),dialog=>
                {
                    var count=Children<TextBox>(dialog).Single(t=>t.Name=="JournalRequestLimit");
                    var size=Children<TextBox>(dialog).Single(t=>t.Name=="JournalSizeLimit");
                    CheckThat(count.Text==(pass==0?"100000":"2") && size.Text==(pass==0?"1000":"5"),"сохранение лимитов");
                    if (pass==0)
                    {
                        var save=FindButton(dialog,"Сохранить лимиты журнала");
                        count.Text="0"; Click(save);
                        CheckThat(window.Journal.Items.Count==3,"недопустимый лимит сохраняет историю");
                        count.Text="2"; size.Text="5"; Click(save);
                    }
                    dialog.Close();
                });
                var rows=window.Journal.Items.Cast<Exchange>().OrderBy(r=>r.Id).ToArray();
                CheckThat(rows.Length==2 && rows[0].Id==2 && rows[1].Response.Body.SequenceEqual(new byte[]{3}),"применение лимита и просмотр тела");
                CheckThat(window.JournalSizeLabel.Text==SizeText(5),"обновление лимита на панели");
                if (pass==1)
                {
                    var before=window.JournalSizeLabel.Text;
                    var entry=new { request=new { url="https://example.test/large" },response=new { status=200,content=new { text=new string('x',160000) } } };
                    using var har=new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { log=new { entries=new[]{entry} } }));
                    window.ImportJournal(har);
                    window.Search.Text="hidden-by-test-filter";
                    await WaitUntil(()=>window.Journal.Items.Count==0 && window.JournalSizeLabel.Text==SizeText(5));
                    CheckThat(before!=window.JournalSizeLabel.Text,"размер всей базы при пустом результате фильтра");
                    Click(window.ClearJournalButton);
                    CheckThat(window.JournalSizeLabel.Text==SizeText(5),"размер базы после очистки журнала");
                }
            }
            finally { window.Close(); await WaitUntil(()=>!window.IsLoaded); }
        }
        Console.WriteLine("PASS WPF: disk journal restored, limits validated, applied and retained after reopen.");
    }

    private static async Task CheckJournalShortcuts(string directory, IUserProxySettings settings)
    {
        var window = new MainWindow(directory, settings) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            var requests = Enumerable.Range(1, 4).Select(id => new
            {
                request = new { method = "GET", url = $"https://shortcut.example.test/items/{id}" },
                response = new { status = 200 }
            });
            using var har = new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { log = new { entries = requests } }));
            window.ImportJournal(har);
            var journal = window.Journal;
            var rows = journal.Items.OfType<Exchange>().ToArray();
            bool Press(Key key, UIElement target)
            {
                var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window),
                    Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                target.RaiseEvent(args);
                return args.Handled;
            }
            ExchangeComparison Comparison() => window.WorkTabs.Items.OfType<TabItem>()
                .Select(tab => tab.Tag).OfType<ExchangeComparison>().Single();
            void Select(params Exchange[] selected)
            {
                journal.UnselectAll();
                foreach (var row in selected) journal.SelectedItems.Add(row);
            }

            Select(rows[0]);
            bool staged = Press(Key.D, journal);
            CheckThat(staged && window.WorkTabs.SelectedIndex == 0 &&
                Comparison().Candidates.Items.Count == 1 && Comparison().Left == rows[0],
                $"D добавляет первый запрос без перехода (обработано={staged}, вкладка={window.WorkTabs.SelectedIndex}, вкладок={window.WorkTabs.Items.Count})");
            Select(rows[1]);
            CheckThat(Press(Key.D, journal) && window.WorkTabs.SelectedIndex > 0 &&
                Comparison().Left == rows[0] && Comparison().Right == rows[1], "D открывает сравнение с уже добавленным запросом");
            window.WorkTabs.SelectedIndex = 0;
            Select(rows[3]);
            CheckThat(Press(Key.D, journal) && Comparison().Left == rows[0] && Comparison().Right == rows[3],
                "новая одиночная запись становится правой стороной сравнения");
            window.WorkTabs.SelectedIndex = 0;
            Select(rows[2], rows[0], rows[1]);
            CheckThat(Press(Key.D, journal) && window.WorkTabs.SelectedIndex > 0 &&
                Comparison().Candidates.Items.OfType<Exchange>().SequenceEqual(rows.Take(3)) &&
                Comparison().Left == rows[0] && Comparison().Right == rows[1], "D открывает сравнение трёх выбранных запросов");

            window.WorkTabs.SelectedIndex = 0;
            Select(rows[0], rows[2]);
            Press(Key.Delete, window.Search);
            CheckThat(journal.Items.Count == 4, "Del в поле поиска не удаляет записи журнала");
            CheckThat(Press(Key.Delete, journal) && journal.Items.OfType<Exchange>().Select(row => row.Id)
                .SequenceEqual(new[] { rows[1].Id, rows[3].Id }), "Del удаляет только выделенные записи");

            var settingsMenu = (MenuItem)window.GeneralSettingsItem.Parent;
            var shortcuts = settingsMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Горячие клавиши…"));
            InModal("Горячие клавиши", () => InvokeMenu(shortcuts), dialog =>
            {
                var fields = Children<TextBox>(dialog).ToArray();
                CheckThat(fields[2].Text == "D" && fields[3].Text == "Del", "клавиши сравнения и удаления видны в настройках");
                fields[2].Text = "F6";
                fields[3].Text = "F8";
                Click(FindButton(dialog, "Сохранить сочетания"));
                dialog.Close();
            });
            using var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "journal-preferences.json")));
            CheckThat(saved.RootElement.GetProperty("CompareShortcut").GetString() == "F6" &&
                saved.RootElement.GetProperty("DeleteShortcut").GetString() == "F8", "новые сочетания сохранены");
            Select((Exchange)journal.Items[0]);
            CheckThat(!Press(Key.Delete, journal) && Press(Key.F8, journal) && journal.Items.Count == 1,
                "назначенная клавиша заменяет Del");
            Console.WriteLine("PASS WPF: journal compare and delete shortcuts, multiple selection, input isolation and remapping.");
        }
        finally { window.Close(); await WaitUntil(() => !window.IsLoaded); }
    }

    private static async Task CheckExchangeComparison(MainWindow window, Func<Task> captureSecond, string directory)
    {
        string Normalize(string json) => JsonComparison.Normalize(json, CancellationToken.None);
        CheckThat(Normalize("""{"data":[[1,2], [3,4], [1,2]]}""") == Normalize("""{"data":[[4,3], [2,1], [1,2]]}""") &&
            Normalize("""{"data":[[1,2], [3,4], [1,2]]}""") != Normalize("""{"data":[[1,2], [3,4]]}""") &&
            Normalize("""{"data":[[1,2], [3,4]]}""") != Normalize("""{"data":[[1,3], [2,4]]}"""),
            "сравнение без порядка сохраняет вложенность и количество повторов");

        var aligned = LineComparison.Align("head\nold\nshared\nremoved\ntail", "head\nnew\nadded\nshared\ntail");
        CheckThat(aligned.Count == 6 && aligned[1] is { LeftText: "old", RightText: "new" } &&
            aligned[2] is { LeftNumber: null, RightNumber: 3 } && !aligned[3].Changed &&
            aligned[4] is { LeftNumber: 4, RightNumber: null }, "выравнивание замен, вставок и удалений");
        var clock = window.Journal.Columns.Single(c => c.SortMemberPath == "Started");
        window.UpdateLayout();
        var entry = (Exchange)window.Journal.Items[0];
        var cell = clock.GetCellContent(entry);
        var time = Children<TextBlock>(cell).Single();
        CheckThat(time.Text == entry.Started.ToString("HH:mm:ss.fff") && time.Inlines.Count == 2,
            "миллисекунды отделены от основной части времени");

        var menu = window.ToolsMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Сравнение запросов"));
        InvokeMenu(menu);
        var tab = (TabItem)window.WorkTabs.SelectedItem;
        var panel = (ExchangeComparison)tab.Tag;
        CheckThat(panel.Candidates.Items.Count == 0, "открытие инструмента не копирует журнал");
        var journal = window.Journal;
        var prepare = typeof(MainWindow).GetMethod("JournalMenuOpening", BindingFlags.NonPublic | BindingFlags.Instance)!;
        void AddFromJournal(Exchange exchange)
        {
            window.WorkTabs.SelectedIndex = 0;
            journal.SelectedItem = exchange;
            prepare.Invoke(window, [journal, null]);
            InvokeMenu(journal.ContextMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Добавить в сравнение")));
        }
        AddFromJournal(entry);
        await captureSecond();
        await WaitUntil(() => journal.Items.Count == 2);
        CheckThat(panel.Candidates.Items.Count == 1 && panel.Left == entry && panel.Right == null,
            "новый трафик не попадает во вкладку сравнения");
        AddFromJournal(entry);
        CheckThat(panel.Candidates.Items.Count == 1, "повторное добавление не дублирует запись");
        AddFromJournal(journal.Items.Cast<Exchange>().Single(x => x != entry));
        await WaitUntil(() => panel.Lines.Items.OfType<ComparedLine>().Any(row => row.Changed));
        CheckThat(panel.Left != panel.Right && panel.Candidates.Items.Count == 2, "оба запроса доступны в сравнении");
        var before = panel.Left;
        var swap = Children<RadioButton>(panel.Candidates).Single(b => b.DataContext == before &&
            System.Windows.Automation.AutomationProperties.GetName(b) == "Сравнить справа");
        swap.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CheckThat(panel.Right == before, "можно поменять стороны");
        panel.CollapseUnchanged.IsChecked = true;
        Click(panel.CollapseUnchanged);
        panel.FormatJson.IsChecked = false;
        Click(panel.FormatJson);
        panel.IgnoreJsonOrder.IsChecked = true;
        Click(panel.IgnoreJsonOrder);
        panel.Side.SelectedIndex = 0;
        panel.Section.SelectedIndex = 0;
        await WaitUntil(() => panel.Lines.Items.OfType<ComparedLine>().Any(r => r.RightText?.Contains(before!.Request.Url) == true));
        panel.Section.SelectedIndex = 1;
        await WaitUntil(() => panel.Lines.Items.OfType<ComparedLine>().Any(r => r.LeftText?.Contains("Host:", StringComparison.OrdinalIgnoreCase) == true));
        panel.ChangesOnly.IsChecked = true;
        panel.ChangesOnly.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CheckThat(panel.Lines.Items.OfType<ComparedLine>().All(row => row.Changed), "фильтр различий");
        Click(Children<Button>((StackPanel)tab.Header).Single());
        var upper = (Exchange)journal.Items[0];
        var lower = (Exchange)journal.Items[1];
        CheckThat(journal.SelectionMode == DataGridSelectionMode.Extended && journal.SelectionUnit == DataGridSelectionUnit.FullRow,
            "журнал поддерживает стандартное выделение строк через Shift и Ctrl");
        journal.SelectedItem = lower;
        journal.SelectedItems.Add(upper);
        window.UpdateLayout();
        foreach (var target in new[] { lower, upper })
        {
            var row = (DataGridRow)journal.ItemContainerGenerator.ContainerFromItem(target);
            var rightClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                { RoutedEvent = Mouse.PreviewMouseDownEvent };
            Children<DataGridCell>(row).First().RaiseEvent(rightClick);
            CheckThat(rightClick.Handled && journal.SelectedItems.Count == 2, "ПКМ сохраняет обе выбранные строки");
            prepare.Invoke(window, [journal, null]);
            CheckThat(journal.ContextMenu.Items.Cast<MenuItem>().Select(item=>item.Header).SequenceEqual(
                new[] { "Сравнить запросы", "Копировать URL выбранных запросов", "Экспортировать выбранные запросы в HAR", "Удалить из журнала" }),
                "для двух строк доступны сравнение и групповые команды");
        }
        InvokeMenu(journal.ContextMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Сравнить запросы")));
        var pairTab = (TabItem)window.WorkTabs.SelectedItem;
        var pairPanel = (ExchangeComparison)pairTab.Tag;
        CheckThat(pairPanel.Left == upper && pairPanel.Right == lower, "передана выделенная пара в порядке журнала");
        CheckThat(pairPanel.Side.SelectedIndex == 0 && pairPanel.Section.SelectedIndex == 1 &&
            pairPanel.ChangesOnly.IsChecked == true && pairPanel.CollapseUnchanged.IsChecked == true &&
            pairPanel.FormatJson.IsChecked == false && pairPanel.IgnoreJsonOrder.IsChecked == true,
            "новая вкладка восстанавливает все параметры сравнения в пределах сеанса");
        pairPanel.ChangesOnly.IsChecked = false;
        Click(pairPanel.ChangesOnly);
        pairPanel.CollapseUnchanged.IsChecked = false;
        Click(pairPanel.CollapseUnchanged);
        pairPanel.FormatJson.IsChecked = true;
        Click(pairPanel.FormatJson);
        pairPanel.Side.SelectedIndex = 1;
        pairPanel.Section.SelectedIndex = 2;
        window.UpdateLayout();
        var comparisonSplitter = Children<GridSplitter>(pairPanel).Single();
        var comparisonToolbar = (WrapPanel)pairPanel.Side.Parent;
        double ResultGap() => pairPanel.Lines.TranslatePoint(new Point(), pairPanel).Y -
            comparisonToolbar.TranslatePoint(new Point(0, comparisonToolbar.ActualHeight), pairPanel).Y;
        double candidateHeight = pairPanel.Candidates.ActualHeight;
        CheckThat(ResultGap() is >= 0 and <= 6, "результаты сразу под настройками сравнения");
        comparisonSplitter.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        comparisonSplitter.RaiseEvent(new DragDeltaEventArgs(0, 80) { RoutedEvent = Thumb.DragDeltaEvent });
        comparisonSplitter.RaiseEvent(new DragCompletedEventArgs(0, 80, false) { RoutedEvent = Thumb.DragCompletedEvent });
        window.UpdateLayout();
        CheckThat(Math.Abs(pairPanel.Candidates.ActualHeight - candidateHeight - 80) < 1 && ResultGap() is >= 0 and <= 6,
            "разделитель меняет высоту списка запросов и не создаёт зазор над результатами");
        pairPanel.SetValue(ExchangeComparison.LeftProperty, new Exchange
        {
            Response = new Packet { Text = """[{"id":1,"price":5},{"id":2,"price":7}]""" },
            Request = new Packet { Text = """{"item":{"id":1,"price":5}}""" }
        });
        pairPanel.SetValue(ExchangeComparison.RightProperty, new Exchange
        {
            Response = new Packet { Text = """[{"price":7,"id":2},{"price":5,"id":1,}]""" },
            Request = new Packet { Text = """{"item":{"price":9,"id":1}}""" }
        });
        pairPanel.IgnoreJsonOrder.IsChecked = false;
        pairPanel.IgnoreJsonOrder.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntil(() => pairPanel.Summary.Text.StartsWith("Строк с различиями:"));
        pairPanel.IgnoreJsonOrder.IsChecked = true;
        pairPanel.IgnoreJsonOrder.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntil(() => pairPanel.Summary.Text == "Совпадает без учёта порядка");
        CheckThat(Equals(pairPanel.Summary.Foreground, window.FindResource("SocketIncoming")), "перестановка выделяется голубым");
        pairPanel.SetValue(ExchangeComparison.RightProperty, new Exchange
        {
            Response = new Packet { Text = """[ { "id": 1, "price": 5 }, { "id": 2, "price": 7 } ]""" },
            Request = new Packet { Text = """{"item":{"price":9,"id":1}}""" }
        });
        pairPanel.IgnoreJsonOrder.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntil(() => pairPanel.Summary.Text == "Совпадает");
        CheckThat(Equals(pairPanel.Summary.Foreground, window.FindResource("SocketOutgoing")), "одинаковый порядок выделяется зелёным при разном форматировании");
        CheckThat(!JsonComparison.MatchesInOrder("""{"a":1,"b":2}""", """{"b":2,"a":1}""", CancellationToken.None),
            "учитывается порядок полей объекта");
        pairPanel.Side.SelectedIndex = 0;
        await WaitUntil(() => pairPanel.Summary.Text == "Строк с различиями: 1");
        CheckThat(Equals(pairPanel.Summary.Foreground, window.FindResource("Muted")), "цвет совпадения сброшен при различиях");
        CheckThat(!pairPanel.ArrayKeys.IsVisible, "объект без массива скрывает кнопку ключей");
        var plain = Enumerable.Range(1, 200).Select(i => $"Line {i}").ToArray();
        var modified = (string[])plain.Clone();
        modified[34] = "Updated line 35";
        modified[174] = "Updated line 175";
        pairPanel.SetValue(ExchangeComparison.LeftProperty, new Exchange { Request = new Packet { Text = string.Join('\n', plain) } });
        pairPanel.SetValue(ExchangeComparison.RightProperty, new Exchange { Request = new Packet { Text = string.Join('\n', modified) } });
        pairPanel.IgnoreJsonOrder.IsChecked = false;
        Click(pairPanel.IgnoreJsonOrder);
        await WaitUntil(() => pairPanel.Lines.Items.Count == plain.Length);
        CheckThat(!pairPanel.ArrayKeys.IsVisible, "текстовое тело скрывает кнопку ключей");
        var manyLines = pairPanel.Lines.Items.OfType<ComparedLine>().ToArray();
        pairPanel.Lines.ScrollIntoView(manyLines[0]);
        window.UpdateLayout();
        var resultsScroll = Children<ScrollViewer>(pairPanel.Lines).First();
        void Wheel(DataGridColumn column, ComparedLine line, int delta)
        {
            var cell = Children<ScrollViewer>(column.GetCellContent(line)).Single();
            var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
                { RoutedEvent = Mouse.PreviewMouseWheelEvent };
            cell.RaiseEvent(args);
            CheckThat(args.Handled, "колесо над текстом передано таблице результатов");
        }
        Wheel(pairPanel.LeftColumn, manyLines[0], -120);
        await WaitUntil(() => resultsScroll.VerticalOffset > 0);
        window.UpdateLayout();
        Wheel(pairPanel.RightColumn, manyLines[(int)resultsScroll.VerticalOffset + 1], 120);
        await WaitUntil(() => resultsScroll.VerticalOffset == 0);
        var cellText = Children<DiffText>(pairPanel.LeftColumn.GetCellContent(manyLines[0])).Single();
        var run = ((Paragraph)cellText.Document.Blocks.FirstBlock!).Inlines.OfType<Run>().Single();
        cellText.Selection.Select(run.ContentStart.GetPositionAtOffset(5)!, run.ContentEnd);
        CheckThat(cellText.Selection.Text == "1" && ApplicationCommands.Copy.CanExecute(null, cellText),
            "в таблице можно выделить и скопировать часть значения");
        pairPanel.CollapseUnchanged.IsChecked = true;
        Click(pairPanel.CollapseUnchanged);
        CheckThat(pairPanel.Lines.Items.Count < manyLines.Length && !pairPanel.Lines.Items.Contains(manyLines[104]),
            "блок совпадающих строк скрывается");
        var fold = pairPanel.Lines.Items.OfType<ComparedLine>().First(row => row.IsFold);
        pairPanel.Lines.ScrollIntoView(fold);
        window.UpdateLayout();
        Click(Children<Button>(pairPanel.LeftColumn.GetCellContent(fold)).Single(button => button.IsVisible));
        CheckThat(pairPanel.Lines.Items.Contains(manyLines[fold.FoldStart]), "блок можно раскрыть");
        Click(Children<Button>(pairPanel).Single(button => AutomationProperties.GetName(button) == "Поиск в сравнении"));
        pairPanel.FindText.Text = "Line 105";
        await WaitUntil(() => pairPanel.SearchPosition.Text == "1 из 2");
        CheckThat(pairPanel.Lines.Items.Contains(manyLines[104]) && ReferenceEquals(pairPanel.Lines.CurrentCell.Item, manyLines[104]),
            "поиск автоматически раскрывает совпадение");
        Click(pairPanel.FindNext);
        await WaitUntil(() => pairPanel.SearchPosition.Text == "2 из 2");
        CheckThat(pairPanel.Lines.CurrentCell.Column == pairPanel.RightColumn, "поиск переходит на правую сторону");
        Click(Children<Button>(pairPanel.SearchStrip).Single(button => AutomationProperties.GetName(button) == "Закрыть поиск"));
        pairPanel.Overview.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window),
            Environment.TickCount, Key.Down) { RoutedEvent = Keyboard.KeyDownEvent });
        CheckThat(ReferenceEquals(pairPanel.Lines.CurrentCell.Item, manyLines[174]), "карта переводит к следующему отличию");
        pairPanel.CollapseUnchanged.IsChecked = false;
        Click(pairPanel.CollapseUnchanged);
        await CheckArrayKeys(window, pairPanel, directory);
        pairPanel.Section.SelectedIndex = 1;
        CheckThat(pairPanel.IgnoreJsonOrder.Visibility == Visibility.Collapsed, "игнорирование порядка доступно только для тела");
        Console.WriteLine("PASS WPF: JSON comparison ignores ordering and retains values, nesting and duplicates.");
        Console.WriteLine("PASS WPF: comparison layout stays compact and the mouse wheel scrolls both columns.");
        Click(Children<Button>((StackPanel)pairTab.Header).Single());
        journal.UnselectAll();
        journal.SelectedItem = upper;
        prepare.Invoke(window, [journal, null]);
        CheckThat(!journal.ContextMenu.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "Сравнить запросы")),
            "для одной строки восстановлено обычное меню");
        Console.WriteLine("PASS WPF: выбор пары и сторон, построчное сравнение и колонка времени.");
    }

    private static async Task CheckArrayKeys(MainWindow window, ExchangeComparison panel, string directory)
    {
        const string fields = "Instrument.Ticker + Instrument.ClassCode + Account.AccountId";
        const string before = """
            [
              {"Instrument":{"Ticker":"RUR","ClassCode":null},"Account":{"AccountId":1},"Amount":765},
              {"Instrument":{"Ticker":"RUR","ClassCode":null},"Account":{"AccountId":2},"Amount":100},
              {"Instrument":{"Ticker":"RUR","ClassCode":"TEST"},"Account":{"AccountId":1},"Amount":50}
            ]
            """;
        const string after = """
            [
              {"Amount":101,"Account":{"AccountId":2},"Instrument":{"ClassCode":null,"Ticker":"RUR"}},
              {"Amount":50,"Account":{"AccountId":1},"Instrument":{"ClassCode":"TEST","Ticker":"RUR"}},
              {"Amount":765,"Account":{"AccountId":1},"Instrument":{"ClassCode":null,"Ticker":"RUR"}},
              {"Amount":30,"Account":{"AccountId":1},"Instrument":{"ClassCode":"TEST","Ticker":"NEW"}}
            ]
            """;
        const string urlPath = "/test/portfolio/items";
        panel.SetValue(ExchangeComparison.LeftProperty, new Exchange
        {
            Request = new Packet { Url = "https://left.example.test" + urlPath + "?page=1" },
            Response = new Packet { Text = before }
        });
        panel.SetValue(ExchangeComparison.RightProperty, new Exchange
        {
            Request = new Packet { Url = "https://right.example.test" + urlPath + "?page=2" },
            Response = new Packet { Text = after }
        });
        panel.Side.SelectedIndex = 1;
        await WaitUntil(() => panel.ArrayKeys.IsVisible);
        var inspect = window.Dispatcher.InvokeAsync(async () =>
        {
            var dialog = Application.Current.Windows.OfType<ArrayKeyEditor>().Single();
            try
            {
                var parts = JsonComparison.KeyFields(fields).ToHashSet(StringComparer.Ordinal);
                await WaitUntil(() => dialog.Suggestions.Items.Count > 0);
                CheckThat(dialog.Arrays.Items.Count == 1 && dialog.PathLabel.Text == "$" &&
                    dialog.Suggestions.Items.OfType<string>().Any(key => parts.SetEquals(JsonComparison.KeyFields(key))),
                    "корневой массив найден и составной ключ предложен");
                Click(dialog.UseSuggestion);
                await WaitUntil(() => dialog.KeyStatus.Text.StartsWith("Ключ уникален"));
                Click(FindButton(dialog, "Очистить ключ"));
                foreach (string field in JsonComparison.KeyFields(fields))
                {
                    dialog.FieldSearch.Text = field;
                    dialog.UpdateLayout();
                    var box = Children<CheckBox>(dialog.FieldList).Single(check => Equals(check.Content, field));
                    box.IsChecked = true;
                    Click(box);
                }
                CheckThat(dialog.KeyInput.Text == fields, "флажки собирают выражение ключа");
                await WaitUntil(() => dialog.KeyStatus.Text.EndsWith("Общих ключей слева и справа: 3."));
                Click(FindButton(dialog, "Сохранить"));
            }
            finally { if (dialog.IsLoaded) dialog.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Click(panel.ArrayKeys);
        await inspect.Task.Unwrap();
        await WaitUntil(() => panel.Lines.Items.OfType<ComparedLine>().Any(r => r.LeftText?.Contains("\"Amount\": 100") == true));
        var changed = panel.Lines.Items.OfType<ComparedLine>().Where(row => row.Changed).ToArray();
        var pairedChange = changed.Single(row => row.LeftText != null && row.RightText != null);
        CheckThat(pairedChange.LeftText!.Contains("100") && pairedChange.RightText!.Contains("101") &&
            changed.Any(row => row.LeftText == null && row.RightText?.Contains("\"NEW\"") == true),
            "составной ключ сопоставляет нужный счёт, учитывает null и показывает новый элемент отдельно");
        panel.ChangesOnly.IsChecked = true;
        Click(panel.ChangesOnly);
        var groupHeaders = panel.Lines.Items.OfType<ComparedLine>().Where(row => row.IsGroup).Select(row => row.GroupLabel).ToArray();
        CheckThat(groupHeaders.Length == 2 && groupHeaders.Any(label => label?.Contains("Account.AccountId = 2") == true) &&
            groupHeaders.Any(label => label?.StartsWith("Добавлен") == true), "различия подписаны значениями составного ключа");
        panel.ChangesOnly.IsChecked = false;
        Click(panel.ChangesOnly);
        using var settings = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "journal-preferences.json")));
        CheckThat(window.GetComparisonArrayKeys("response " + urlPath)?["$"] == fields &&
            settings.RootElement.GetProperty("ComparisonArrayKeys").GetProperty("response " + urlPath).GetProperty("$").GetString() == fields &&
            window.GetComparisonArrayKeys("request " + urlPath) == null, "правило хранится для пути и стороны");

        var rules = new Dictionary<string, string> { ["$"] = fields };
        var (_, duplicate) = JsonComparison.AlignByKeys(before,
            """[{"Instrument":{"Ticker":"X","ClassCode":null},"Account":{"AccountId":1}},{"Instrument":{"Ticker":"X","ClassCode":null},"Account":{"AccountId":1}}]""",
            rules, CancellationToken.None);
        CheckThat(duplicate?.Contains("повторяются") == true, "неоднозначный ключ обнаружен");
        const string nestedArrays = """{"groups":[{"items":[{"id":1}]},{"items":[{"id":1}]}],"empty":[]}""";
        var paths = JsonComparison.FindArrays(nestedArrays, "", CancellationToken.None);
        CheckThat(paths.Any(path => path.Path == "$.empty" && path.LeftCount == 0) &&
            paths.Any(path => path.Path == "$.groups[*].items" && path.LeftCount == 2 && path.RightCount == null),
            "выявляются пустые массивы и общий путь вложенных массивов");
        var scopedKeys = new JsonComparison.ArrayKeyAnalysis(nestedArrays, nestedArrays, "$.groups[*].items", CancellationToken.None);
        CheckThat(scopedKeys.Check(["id"], CancellationToken.None).Unique,
            "одинаковые ключи в разных экземплярах вложенного массива допустимы");
        var (nested, warning) = JsonComparison.AlignByKeys(
            """{"groups":[{"id":"a","items":[{"id":1,"value":10},{"id":2,"value":20}]}]}""",
            """{"groups":[{"id":"a","items":[{"id":2,"value":21},{"id":1,"value":10}]}]}""",
            new Dictionary<string, string> { ["$.groups"] = "id", ["$.groups[*].items"] = "id" }, CancellationToken.None);
        CheckThat(warning == null && nested.Single(row => row.Changed).RightText?.Contains("21") == true,
            "ключи вложенных массивов применяются внутри совпавшей группы");
        Console.WriteLine("PASS WPF: saved composite JSON array keys, null key parts, duplicates and nested arrays.");
    }

    private static async Task CheckResourceLocation(string directory)
    {
        var location = new ResourceLocation(directory);
        var engine = new RuleEngine(directory);
        const string url = "https://api.example.test/items/12?q=x";
        var mask = new MapRule { Pattern = "http*://*.example.test/it?ms/*?q=?", MatchKind = "Mask" };
        var regex = new MapRule { Pattern = @"^https://api\.example\.test/items/\d+\?q=x$", MatchKind = "Regex" };
        CheckThat(mask.MatchesUrl(url) && !mask.MatchesUrl(url + "y") && regex.MatchesUrl(url) && !regex.MatchesUrl(url.Replace("12", "abc")), "URL с маской и регулярным выражением");
        var exact = new MapRule { Pattern = url };
        engine.SaveMap(exact, "mapped"u8.ToArray());
        var cfg = engine.Read();
        cfg.Breakpoints.Add(new() { Stage = "Both", Host = "api.example.test", Path = "/items/12" });
        cfg.BreakpointsEnabled = false;
        cfg.Scripts.Add(new() { Pattern = url, ResponseCode = "message.body = 'script';" });
        cfg.ScriptHosts.Add("api.example.test");
        cfg.ScriptsEnabled = false;
        engine.Save(cfg);
        var parent = Directory.CreateDirectory(Path.Combine(directory, "elsewhere"));
        location.Select(parent.FullName);
        File.WriteAllText(Path.Combine(directory, "journal-preferences.json"), """{"latest":true}""");
        var next = new ResourceLocation(directory);
        CheckThat(next.Warning == null && next.Active == location.Next && File.Exists(exact.FilePath) &&
            File.ReadAllText(Path.Combine(next.Active, "journal-preferences.json")).Contains("latest"), "перенесены последние настройки");
        engine = new RuleEngine(next.Active) { PauseTimeout = TimeSpan.FromMilliseconds(200) };
        var moved = engine.Read();
        CheckThat(moved.Maps[0].FilePath.StartsWith(next.Active) && !moved.ScriptsEnabled && !moved.BreakpointsEnabled &&
            moved.Breakpoints.Single().Enabled && moved.Scripts.Single().Enabled, "перенесены тело и переключатели");
        async Task<string> Send(string address)
        {
            var response = await engine.ProcessAsync(new Packet { Method = "GET", Url = address },
                (_, _) => Task.FromResult(new Packet { Text = "origin" }), note => CheckThat(!note.Contains("брейкпоинт", StringComparison.OrdinalIgnoreCase), "брейкпоинт выключен"), default);
            return response.Text;
        }
        CheckThat(await Send(url) == "mapped" && await Send(url + "y") == "origin", "точная подмена с параметрами после переноса");
        moved.MapsEnabled = false;
        engine.Save(moved);
        CheckThat(await Send(url) == "origin", "глобальное отключение подмены действует при включённом правиле");
        Console.WriteLine("PASS: папка ресурсов, сопоставление полного URL и отключение инструментов.");
    }

    private static async Task CheckRuleFlags(MainWindow window, string directory)
    {
        var session = (TraceSession)typeof(MainWindow).GetField("session", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var engine = session.Rules;
        var original = engine.Read();
        engine.Save(new RuleSet
        {
            Breakpoints = [new(), new()], Maps = [new(), new()], Scripts = [new(), new()]
        });
        foreach (string title in new[] { "Брейкпоинты", "Локальная подмена", "Скрипты" })
        {
            var tag = title == "Скрипты" ? window.ScriptTag : title == "Брейкпоинты" ? window.BreakpointTag : window.MapTag;
            await WaitUntil(() => tag.Visibility == Visibility.Visible);
            Click(tag);
            window.UpdateLayout();
            var tab = (TabItem)window.WorkTabs.SelectedItem;
            var grid = Children<DataGrid>((DockPanel)tab.Tag).Single();
            var target = (Rule)grid.Items[1];
            CheckThat(title switch { "Скрипты" => target is ScriptRule, "Брейкпоинты" => target is BreakpointRule, _ => target is MapRule }, "метка открывает список соответствующего инструмента");
            var box = Children<CheckBox>(grid.Columns[0].GetCellContent(target)).Single();
            var provider = (System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.CheckBoxAutomationPeer(box);
            foreach (bool expected in new[] { false, true })
            {
                provider.Toggle();
                var saved = new RuleEngine(directory).Read();
                var all = saved.Breakpoints.Cast<Rule>().Concat(saved.Maps).Concat(saved.Scripts);
                CheckThat(target.Enabled == expected && box.IsChecked == expected && grid.SelectedItem == target
                    && saved.ScriptsEnabled && all.All(r => r.Enabled == (r.Id != target.Id || expected)),
                    $"флажок в таблице «{title}» сохраняет состояние выбранного правила");
            }
            var master = Children<CheckBox>((DockPanel)tab.Tag).Single(check => check.Content is string);
            foreach (bool enabled in new[] { false, true })
            {
                master.IsChecked = enabled;
                master.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent, master));
                await WaitUntil(() => (tag.Visibility == Visibility.Visible) == enabled);
                var saved = new RuleEngine(directory).Read();
                CheckThat((title == "Скрипты" ? saved.ScriptsEnabled : title == "Брейкпоинты" ? saved.BreakpointsEnabled : saved.MapsEnabled) == enabled &&
                    saved.Breakpoints.Cast<Rule>().Concat(saved.Maps).Concat(saved.Scripts).All(r => r.Enabled), "общий переключатель сохраняет галочки отдельных правил");
            }
            Click(Children<Button>((StackPanel)tab.Header).Single());
        }
        engine.Save(original);
        await WaitUntil(() => new[] { window.BreakpointTag, window.MapTag, window.ScriptTag }.All(tag => tag.Visibility == Visibility.Collapsed));
        Console.WriteLine("PASS WPF: переключение правил прямо в трёх таблицах и чтение сохранённого состояния.");
    }

    private static async Task CheckBreakpointQueue(string directory, int serverPort)
    {
        Directory.CreateDirectory(directory);
        int port = AvailablePort();
        File.WriteAllText(Path.Combine(directory, "listener-port.txt"), port.ToString());
        new RuleEngine(directory).Save(new RuleSet { Breakpoints = [
            new() { Host = "127.0.0.1", Path = "/queue-request", Stage = "Request" },
            new() { Host = "127.0.0.1", Path = "/queue-response", Stage = "Response" }
        ] });
        var window = new MainWindow(directory, new TestProxySettings()) { Opacity = 0, ShowInTaskbar = false };
        window.Show();
        try
        {
            Click(window.StartButton);
            await WaitUntil(() => window.StopButton.IsEnabled);
            CheckThat(window.QueueButton.Visibility == Visibility.Collapsed, "пустая очередь скрыта");
            using var client = new HttpClient(new HttpClientHandler { Proxy = new WebProxy("127.0.0.1", port), UseProxy = true });
            var url = $"http://127.0.0.1:{serverPort}";
            var alertBrush = window.FindResource("PauseAlert");
            Click(window.CollapseHostsButton);
            var first = client.GetStringAsync(url + "/queue-request?first");
            await WaitUntil(() => window.QueueButton.IsVisible && window.PendingPauseCount == 1);
            CheckThat(Equals(window.QueueButton.Content, "На паузе · 1") && Equals(window.QueueButton.Background, alertBrush),
                "кнопка паузы видна при свёрнутой панели");
            await WaitUntil(() => window.QueueButton.Opacity < 0.9);
            Click(window.QueueButton);
            var queue = window.OwnedWindows.Cast<Window>().Single();
            queue.Opacity = 0;
            queue.UpdateLayout();
            var list = Children<ListBox>(queue).Single();
            var resume = FindButton(queue, "Продолжить");
            var resumeAll = FindButton(queue, "Продолжить все");
            CheckThat(list.Items.Count == 1 && resumeAll.IsEnabled, "кнопка открывает очередь с первым обменом");
            Click(FindButton(queue, "Правила брейкпоинтов"));
            CheckThat(Equals(((TabItem)window.WorkTabs.SelectedItem).ToolTip, "Брейкпоинты"), "открытие вкладки правил из очереди");
            window.WorkTabs.SelectedIndex = 0;
            Click(window.QueueButton);
            await WaitUntil(() => queue.WindowState != WindowState.Minimized);
            Click(window.ExpandHostsButton);
            await Task.Delay(1500);
            CheckThat(window.QueueButton.Opacity == 1, "после мигания кнопка полностью видна");
            var second = client.GetStringAsync(url + "/queue-request?second");
            await WaitUntil(() => window.PendingPauseCount == 2);
            await WaitUntil(() => window.QueueButton.Opacity < 0.9);
            var third = client.GetStringAsync(url + "/queue-response");
            await WaitUntil(() => list.Items.Count == 3 && resumeAll.IsEnabled);
            list.SelectedItem = list.Items.Cast<object>().Single(item => item.ToString()!.Contains("?second"));
            CheckThat(resume.IsEnabled, "можно продолжить выбранную строку");
            Click(resume);
            await WaitUntil(() => second.IsCompletedSuccessfully && list.Items.Count == 2);
            CheckThat(!first.IsCompleted && !third.IsCompleted, "продолжен только выбранный запрос");
            CheckThat(Equals(window.QueueButton.Background, alertBrush) && Equals(window.QueueButton.Content, "На паузе · 2"),
                "после анимации и частичного продолжения кнопка остаётся яркой");
            Click(resumeAll);
            await WaitUntil(() => list.Items.Count == 0 && !resumeAll.IsEnabled);
            await Task.WhenAll(first, second, third);
            CheckThat(!resume.IsEnabled, "после продолжения всех выбор очищается");
            CheckThat(window.PendingPauseCount == 0 && window.QueueButton.Visibility == Visibility.Collapsed && !resume.IsEnabled,
                "пустая очередь скрыта, продолжение выключено");
            async Task<Window> OpenPausedEditor()
            {
                await WaitUntil(() => list.Items.Count == 1);
                list.SelectedIndex = 0;
                Click(FindButton(queue, "Открыть выбранный обмен"));
                var editor = queue.OwnedWindows.Cast<Window>().Single();
                editor.UpdateLayout();
                CheckThat(Children<Button>(editor).Count(b => b.Content?.ToString()?.StartsWith("Продолжить") == true) == 1,
                    "в редакторе только одна кнопка продолжения");
                return editor;
            }
            using var content = new StringContent("{unfinished", System.Text.Encoding.UTF8, "application/json");
            var unchanged = client.PostAsync(url + "/queue-request?first", content);
            var requestEditor = await OpenPausedEditor();
            Click(FindButton(requestEditor, "Продолжить"));
            using var originalReply = await unchanged.WaitAsync(TimeSpan.FromSeconds(10));
            CheckThat(originalReply.IsSuccessStatusCode && (await originalReply.Content.ReadAsStringAsync()).Contains("{unfinished"),
                "исходное тело проходит без повторной проверки JSON");
            var changed = client.GetStringAsync(url + "/queue-response");
            var responseEditor = await OpenPausedEditor();
            var responseTabs = Children<TabControl>(responseEditor).Single();
            responseTabs.SelectedItem = responseTabs.Items.OfType<TabItem>().Single(t => Equals(t.Header, "Тело"));
            responseEditor.UpdateLayout();
            Children<JsonTextView>(responseEditor).Single().Text = "{\"edited\":true}";
            Click(FindButton(responseEditor, "Продолжить"));
            CheckThat(await changed.WaitAsync(TimeSpan.FromSeconds(10)) == "{\"edited\":true}", "продолжение с изменённым ответом");
            Console.WriteLine("PASS WPF: очередь брейкпоинтов, продолжение выбранного и всех, переход к правилам.");
        }
        finally { window.Close(); await WaitUntil(() => !window.IsLoaded); }
    }

    private static void Snapshot(MainWindow window, string? directory, string file)
    {
        if (directory == null) return;
        var content = (FrameworkElement)window.Content;
        window.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Round(content.ActualWidth), (int)Math.Round(content.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        image.Render(content);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        Directory.CreateDirectory(directory);
        using var output = File.Create(Path.Combine(directory, file));
        png.Save(output);
    }

    private sealed class TestProxySettings : IUserProxySettings
    {
        public ProxyProfile Original { get; } = new(9, "previous.test:4321", "<local>");
        private ProxyProfile? active;
        public ProxyProfile Read() => active ?? Original;
        public void Write(ProxyProfile value) => active = value;
    }

    private static async Task CheckCaptureControls(MainWindow window, int proxyPort, TestProxySettings settings)
    {
        var address = $"127.0.0.1:{proxyPort}";
        CheckThat(window.Journal.Items.Count == 0 && window.EmptyJournal.IsVisible &&
                  !string.IsNullOrWhiteSpace(window.EmptyHint.Text), "подсказка пустого журнала");
        CheckThat(window.StartButton.IsEnabled && !window.StopButton.IsEnabled, "захват остановлен при открытии");
        CheckThat(!window.SampleRequestButton.IsEnabled && Equals(window.SystemProxyButton.Content, "Подключить Windows"),
            "действия пустого окна до запуска");
        var stoppedState = window.CaptureState.Text;
        Click(window.StartButton);
        await WaitUntil(() => window.StopButton.IsEnabled && !window.StartButton.IsEnabled);
        CheckThat(window.CaptureState.Text != stoppedState && window.Listener.Text.Contains(address),
            "состояние захвата и адрес слушателя");
        CheckThat(settings.Read() == settings.Original, "ручной захват без системного прокси");
        CheckThat(window.SampleRequestButton.IsVisible && window.SampleRequestButton.IsEnabled, "доступен тестовый запрос");
        Click(window.SampleRequestButton);
        await WaitUntil(() => window.Journal.Items.Count == 1);
        var sample = (Exchange)window.Journal.Items[0];
        await TransformChecks.Run(window, sample);
        CheckThat(sample.Request.Method == "GET" && sample.Request.Url == "http://tracedesk.test/items" &&
                  sample.Response.Status == 200 && !window.EmptyJournal.IsVisible, "ответ тестового запроса в журнале");
        ClearTestJournal(window);
        await WaitUntil(() => window.Journal.Items.Count == 0 && window.EmptyJournal.IsVisible);
        Click(window.StopButton);
        await WaitUntil(() => window.StartButton.IsEnabled && !window.StopButton.IsEnabled);
        CheckThat(window.CaptureState.Text == stoppedState, "остановка обновляет индикатор");

        Click(window.SystemProxyButton);
        await WaitUntil(() => settings.Read().Server == address && window.StopButton.IsEnabled);
        CheckThat(!window.StartButton.IsEnabled && Equals(window.SystemProxyButton.Content, "Отключить Windows"),
            "системный прокси запустил слушатель в один клик");
        CheckThat(IconGlyph.GetIconOnly(window.SystemProxyButton) &&
            IconGlyph.GetKind(window.SystemProxyButton) == IconKind.Disconnect &&
            window.SystemProxyButton.ToolTip.ToString()!.Contains("Отключить Windows"),
            "компактное отключение Windows с пояснением");
        Click(window.StopButton);
        await WaitUntil(() => settings.Read() == settings.Original && window.StartButton.IsEnabled);
        Click(window.StartButton);
        await WaitUntil(() => window.StopButton.IsEnabled);
        Console.WriteLine("PASS WPF: пустой журнал, ручной старт, индикатор и адрес, тестовый GET через прокси, остановка, подключение системного прокси и восстановление на изолированном профиле.");
    }

    private static async Task CheckMap(MainWindow window,HttpClient client,ContextMenu rowMenu,string url,string directory)
    {
        const string modified = "{\"source\":\"desktop-editor\",\"count\":8}";
        const string revised = "{\"source\":\"desktop-editor\",\"count\":9}";
        var tools = rowMenu.Items.OfType<MenuItem>().Single(m=>Equals(m.Header,"Инструменты"));
        var create = tools.Items.OfType<MenuItem>().Single(m=>Equals(m.Header,"Создать локальную подмену"));
        var manager=window.ToolsMenu.Items.OfType<MenuItem>().Single(m=>Equals(m.Header,"Локальная подмена"));
        InvokeMenu(manager);
        window.UpdateLayout();
        var mapTab=(TabItem)window.WorkTabs.SelectedItem;
        var rules=Children<DataGrid>(window.ToolWorkspace).Single();
        window.WorkTabs.SelectedIndex=0;

        InModal("Локальная подмена ответа",()=>InvokeMenu(create),editor=>
        {
            CheckThat(!Children<CheckBox>(editor).Any(c=>Equals(c.Content,"Перенос строк")), "в редакторе подмены убран флажок переноса");
            var body=Children<JsonTextView>(editor).Single();
            var originalText=body.Text;
            bool previous=body.WordWrap;
            InvokeMenu(window.WrapMenu);
            CheckThat(body.WordWrap!=previous && window.WrapMenu.IsChecked==body.WordWrap &&
                body.Text==originalText,"перенос в редакторе подмены синхронизирован с журналом и сохраняет текст");
            InvokeMenu(window.WrapMenu);
            var status = Children<TextBox>(editor).Single(box=>box.Text=="200");
            status.Text = "202";
            Children<JsonTextView>(editor).Single(box=>!box.IsReadOnly).Text = modified;
            ShowHeaders(editor);
            Click(FindButton(editor,"+ Строка"));
            var table=Children<DataGrid>(editor).Single();
            var item=table.SelectedItem;
            SetCell(table,item,0,"X-TraceDesk-Test");
            SetCell(table,item,1,"from-disk");
            Click(FindButton(editor,"Сохранить"));
        });
        var bodyPath = Directory.GetFiles(Path.Combine(directory,"responses")).Single();
        var added=rules.Items.OfType<MapRule>().Single();
        CheckThat(added.Status==202 && window.WorkTabs.SelectedIndex==0,"новая подмена появилась в открытой фоновой вкладке");
        CheckThat(File.ReadAllText(bodyPath)==modified,"содержимое файла подмены");
        await CheckMapBodyTools(create, bodyPath, modified);

        InModal("Локальная подмена ответа", () => InvokeMenu(create), editor =>
        {
            var body = Children<JsonTextView>(editor).Single(box => !box.IsReadOnly);
            CheckThat(body.Text == modified && Children<TextBox>(editor).Any(box => box.Text == "202"),
                "повторная команда из журнала открывает сохранённую подмену");
            body.Text = "{";
            Click(FindButton(editor, "Сохранить"));
            CheckThat(editor.IsLoaded && Children<TextBlock>(editor).Any(label => label.Text.Contains("Ошибка JSON"))
                      && File.ReadAllText(bodyPath) == modified,
                "некорректный JSON показан в редакторе, файл сохраняет прежнее содержимое");
            body.Text = revised;
            Children<TextBox>(editor).Single(box=>box.Text==added.Name).Text="Обновлённое правило";
            Click(FindButton(editor, "Сохранить"));
        });
        CheckThat(Directory.GetFiles(Path.Combine(directory, "responses")).Single() == bodyPath &&
                  File.ReadAllText(bodyPath) == revised, "повторное редактирование обновляет тот же файл");

        CheckThat(window.WorkTabs.SelectedIndex==0 && rules.SelectedItem is MapRule current &&
            current.Id==added.Id && current.Name=="Обновлённое правило", "изменённое правило обновилось с сохранением выделения");
        window.WorkTabs.SelectedItem=mapTab;window.UpdateLayout();var list=window;
        
        {
            CheckThat(Children<DataGrid>(window.ToolWorkspace).Single().Items.OfType<MapRule>().Count() == 1,
                "в списке одно правило после повторного сохранения");
            InModal("Локальная подмена ответа",()=>Click(FindButton(list,"Изменить")),editor=>
            {
                var boxes=Children<TextBox>(editor).ToArray();
                CheckThat(boxes.Any(t=>t.Text=="202") && Children<JsonTextView>(editor).Any(t=>t.Text==revised) &&
                    boxes.Any(t=>t.Text==url) && boxes.All(t=>t.Text!=bodyPath),"сохранённый статус, полный URL и JSON в редакторе");
                ShowHeaders(editor);
                var table=Children<DataGrid>(editor).Single();
                CheckThat(table.Items.Cast<PairRow>().Any(r=>r.Key=="X-TraceDesk-Test" && r.Value=="from-disk"),"сохранённый заголовок в редакторе");
            });
        }
        window.WorkTabs.SelectedIndex=0;

        using var result=await client.GetAsync(url);
        CheckThat(result.StatusCode==HttpStatusCode.Accepted && result.Headers.GetValues("X-TraceDesk-Test").Single()=="from-disk"
            && await result.Content.ReadAsStringAsync()==revised,"ответ локальной подмены на стороне клиента");
        Console.WriteLine("PASS WPF Map Local: контекстное меню, редактирование статуса, заголовка и JSON, файл ответа, повторное открытие правила, ответ клиенту.");
    }

    private static void CheckJsonColors(MainWindow owner, string data)
    {
        const string sample = """{"ключ🔥":"abc\"d","int":-5.25e+2,"yes":true,"no":false,"nil":null}""";
        var tokens = JsonTextView.Scan(sample);
        var raw = tokens.Select(t => sample[t.Start..t.End]).ToArray();
        CheckThat(raw.SequenceEqual(new[] { "\"ключ🔥\"", "\"abc\\\"d\"", "\"int\"", "-5.25e+2", "\"yes\"", "true", "\"no\"", "false", "\"nil\"", "null" }),
            "границы токенов JSON в UTF-16");
        var editor = new JsonTextView { Text = sample };
        var preview = new Window { Owner = owner, Content = editor, Width = 520, Height = 160,
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        string previous = ThemeManager.CurrentId;
        var keyColors = new HashSet<Color>();
        try
        {
            preview.Show();
            foreach (var theme in ThemeManager.Themes)
            {
                ThemeManager.Select(theme.Id, data);
                preview.UpdateLayout();
                editor.TextArea.TextView.EnsureVisualLines();
                var expected = (SolidColorBrush)editor.FindResource("JsonKey");
                keyColors.Add(expected.Color);
                var actual = editor.TextArea.TextView.VisualLines.SelectMany(line => line.Elements)
                    .Select(element => element.TextRunProperties.ForegroundBrush).OfType<SolidColorBrush>();
                CheckThat(actual.Any(brush => brush.Color == expected.Color), "смена цвета ключа в открытом редакторе: " + theme.Name);
                CheckThat(tokens.Select(t => editor.TokenBrush(t.Kind)).Distinct().Count() == 5,
                    "цвета ключей, строк, чисел, логических значений и null: " + theme.Name);
                CheckThat(Equals(editor.Background, editor.FindResource("Surface")) &&
                          Equals(editor.TextArea.SelectionBrush, editor.FindResource("Selection")), "фон JSON и выделение: " + theme.Name);
            }
            CheckThat(keyColors.Count > 1, "цвет ключей меняется между темами");
        }
        finally { ThemeManager.Select(previous, data); preview.Close(); }
        CheckThat(JsonTextView.Scan("1\nnull", true).Length == 2 && JsonTextView.Scan("half {").Length == 0 &&
            JsonTextView.Scan("[42,").Length == 0 && JsonTextView.Scan(new string('4', JsonTextView.ColorLimit + 1)).Length == 0,
            "поток результатов JSON и обычный текст для ошибки или большого объёма");
    }

    private static void InModal(string title,Action open,Action<Window> inspect)
    {
        var app=Application.Current;
        var work=app.Dispatcher.InvokeAsync(()=>
        {
            var dialog=app.Windows.Cast<Window>().Single(w=>w.Title==title);
            try { dialog.Opacity=0;dialog.UpdateLayout();inspect(dialog); }
            finally { if(dialog.IsLoaded) dialog.Close(); }
        },DispatcherPriority.ApplicationIdle);
        open();
        work.Task.GetAwaiter().GetResult();
    }

    private static void ShowHeaders(Window editor)
    {
        var tabs=Children<TabControl>(editor).Single();
        tabs.SelectedItem=tabs.Items.Cast<TabItem>().Single(t=>Equals(t.Header,"Заголовки"));
        editor.UpdateLayout();
    }
    private static void SetCell(DataGrid table,object item,int column,string value)
    {
        table.CurrentCell=new DataGridCellInfo(item,table.Columns[column]);
        table.ScrollIntoView(item,table.Columns[column]);
        table.UpdateLayout();table.Focus();
        CheckThat(table.BeginEdit(),"начало редактирования строки заголовка");
        table.UpdateLayout();
        var editor=table.Columns[column].GetCellContent(item) as TextBox;
        CheckThat(editor!=null,"поле строки заголовка");
        editor!.Text=value;
        CheckThat(table.CommitEdit(DataGridEditingUnit.Cell,true),"сохранение ячейки заголовка");
        table.CommitEdit(DataGridEditingUnit.Row,true);
    }
    private static Button FindButton(Window w,string name)=>Children<Button>(w).Single(b=>Equals(b.Content,name));
    private static void InvokeMenu(MenuItem m)=>m.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    private static void Click(ButtonBase button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void CheckThat(bool value,string name){if(!value)throw new Exception(name);}
    private static async Task WaitUntil(Func<bool> f)
    {
        var end=DateTime.UtcNow.AddSeconds(12);
        while(!f()){if(DateTime.UtcNow>=end)throw new TimeoutException("Ожидание интерфейса.");await Task.Delay(30);}
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }
    private static IEnumerable<T> Children<T>(DependencyObject parent) where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            if(child is T item)yield return item;
            foreach(var desc in Children<T>(child))yield return desc;
        }
    }
}
