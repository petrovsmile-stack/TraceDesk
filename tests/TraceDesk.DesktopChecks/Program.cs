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
                else if (args is ["--imported-file-sources"])
                {
                    var testData = Directory.CreateTempSubdirectory("tracedesk-imported-file-sources-");
                    try { await CheckImportedFileSources(testData.FullName, new TestProxySettings()); }
                    finally { testData.Delete(true); }
                }
                else if (args is ["--journal-cleanup"]) await CheckJournalCleanup();
                else if (args is ["--workspace-tabs"])
                {
                    var testData = Directory.CreateTempSubdirectory("tracedesk-workspace-tabs-");
                    var window = new MainWindow(testData.FullName, new TestProxySettings())
                        { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                    try { window.Show(); CheckWorkspaceTabs(window, testData.FullName); }
                    finally
                    {
                        if (window.IsLoaded) window.Close();
                        await WaitUntil(() => !window.IsLoaded);
                        testData.Delete(true);
                    }
                }
                else await Check(app, args is ["--images", var directory] ? Path.GetFullPath(directory) : null,
                    comparisonOnly: args is ["--comparison"], mapOnly: args is ["--map-editor"]);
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

    private static MainWindow OpenSavedSettings(string source, string profileName, IUserProxySettings settings, string settingsFile)
    {
        // The source window still owns its journal. The new window only needs the saved settings.
        string profile = Directory.CreateDirectory(Path.Combine(source, profileName)).FullName;
        File.Copy(Path.Combine(source, settingsFile), Path.Combine(profile, settingsFile));

        var window = new MainWindow(profile, settings) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        return window;
    }

    private static async Task Check(App app, string? images, bool comparisonOnly, bool mapOnly)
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
            CheckWorkspaceTabs(window, data);
            if (comparisonOnly || mapOnly)
            {
                Click(window.StartButton);
                using var testClient = new HttpClient(new HttpClientHandler
                {
                    Proxy = new WebProxy("127.0.0.1", proxyPort), UseProxy = true
                });
                (await testClient.GetAsync(mapOnly ? secondUrl : firstUrl)).EnsureSuccessStatusCode();
                await WaitUntil(() => window.Journal.Items.Count == 1);
                if (mapOnly)
                {
                    window.Journal.SelectedIndex = 0;
                    typeof(MainWindow).GetMethod("JournalMenuOpening", BindingFlags.NonPublic | BindingFlags.Instance)!
                        .Invoke(window, [window.Journal, null]);
                    await CheckMap(window, testClient, window.Journal.ContextMenu, secondUrl, data);
                }
                else await CheckExchangeComparison(window, () => testClient.GetStringAsync(secondUrl), data);
                return;
            }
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
            CheckScriptEditor(window, data);
            await CheckScriptPreview(window);
            await CheckPinnedPaths(Path.Combine(data, "pinned-paths"), settings);
            await CheckApplicationSources(Path.Combine(data, "applications"), settings);
            await CheckImportedFileSources(Path.Combine(data, "imported-files"), settings);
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
            CheckJournalPin(window, (Exchange)window.Journal.Items[0]);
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
            var mapEditor = OpenMapEditor(window, () => Click(window.SelectedMapButton));
            CheckThat(Children<JsonTextView>(mapEditor).Any(field => field.Text.Contains("\"count\":9")),
                "вкладка подмены из инспектора открывает актуальный файл");
            Click(FindButton(mapEditor, "Отмена"));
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
        string journalPath = Path.Combine(profile, "journal.sqlite");
        var culture = System.Globalization.CultureInfo.GetCultureInfo("ru-RU");

        (long Database, long Wal)? ReadJournalLengths()
        {
            try
            {
                long database = new FileInfo(journalPath).Length;
                var wal = new FileInfo(journalPath + "-wal");
                return (database, wal.Exists ? wal.Length : 0);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }

        async Task<long> CheckJournalSize(MainWindow window, int limit, string stage)
        {
            long verifiedBytes = 0;
            string expected = "размер файлов пока недоступен";
            try
            {
                await WaitUntil(() =>
                {
                    if (ReadJournalLengths() is not { } lengths) return false;
                    var label = window.JournalSizeLabel;
                    string displayed = label.Text;
                    string? details = label.ToolTip as string;
                    if (ReadJournalLengths() != lengths) return false;

                    long bytes = lengths.Database + lengths.Wal;
                    expected = $"{(bytes / 1_000_000m).ToString("N2", culture)} / {limit.ToString("N0", culture)} МБ";
                    var expectedDetails = $"Журнал на диске: {bytes.ToString("N0", culture)} байт.";
                    if (displayed != expected || details?.StartsWith(expectedDetails, StringComparison.Ordinal) != true) return false;
                    verifiedBytes = bytes;
                    return true;
                });
            }
            catch (TimeoutException ex)
            {
                throw new Exception($"{stage}. Ожидалось «{expected}», отображается «{window.JournalSizeLabel.Text}». {window.JournalSizeLabel.ToolTip}", ex);
            }
            return verifiedBytes;
        }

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
                await CheckJournalSize(window, pass == 0 ? 1000 : 5, "Размер и лимит журнала при открытии");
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
                long beforeImport = await CheckJournalSize(window, 5, "Размер журнала после применения лимита");
                if (pass==1)
                {
                    const string importedUrl = "https://example.test/large";
                    var entry=new { request=new { url=importedUrl },response=new { status=200,content=new { text=new string('x',160000) } } };
                    using var har=new MemoryStream(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { log=new { entries=new[]{entry} } }));
                    window.ImportJournal(har);
                    await WaitUntil(() => window.Journal.Items.Count == 2 &&
                        window.Journal.Items.Cast<Exchange>().Any(row => row.Request.Url == importedUrl));
                    window.Search.Text="hidden-by-test-filter";
                    await WaitUntil(() => window.Journal.Items.Count == 0 && window.CountLabel.Text == "Показано 0 из 2");
                    long filteredSize = await CheckJournalSize(window, 5, "Размер всего журнала при пустом результате фильтра");
                    CheckThat(filteredSize > beforeImport, "размер всей базы учитывает импорт, скрытый фильтром");
                    Click(window.ClearJournalButton);
                    await WaitUntil(() => window.CountLabel.Text == "Записей: 0" && window.Journal.Items.Count == 0);
                    await CheckJournalSize(window, 5, "Размер базы после очистки журнала");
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
            CheckThat(!Press(Key.R, window.Search) && !Press(Key.F2, window.Search),
                "клавиши действий журнала не срабатывают в поиске");
            CheckThat(Press(Key.R, journal), "R открывает редактор выбранного запроса");
            var replay = Application.Current.Windows.Cast<Window>().Single(w => w.Title.StartsWith("Изменить и повторить"));
            replay.Close();
            InModal("Алиас метода", () => CheckThat(Press(Key.F2, journal), "F2 открывает редактор алиаса"), dialog =>
                CheckThat(Children<TextBox>(dialog).Single(box => box.Name == "AliasPath").Text == rows[0].Path,
                    "редактор алиаса относится к выбранному запросу"));
            CheckThat(!Press(Key.C, window.Search), "C в поле поиска вводит символ");
            InModal("Комментарий", () => CheckThat(Press(Key.C, journal), "C открывает комментарий к запросу"), dialog =>
            {
                Children<TextBox>(dialog).Single().Text = "Проверка комментария";
                Click(FindButton(dialog, "Сохранить"));
            });
            CheckThat(journal.Items.OfType<Exchange>().Single(row => row.Id == rows[0].Id).Comment == "Проверка комментария",
                "комментарий сохранён в журнале");
            rows = journal.Items.OfType<Exchange>().ToArray();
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
                CheckThat(fields[2].Text == "D" && fields[3].Text == "Del" && fields[4].Text == "C" &&
                    fields[5].Text == "S" && fields[6].Text == "J" && fields[7].Text == "R" && fields[8].Text == "F2",
                    "клавиши журнала и перехода между отличиями видны в настройках");
                fields[2].Text = "F6";
                fields[3].Text = "F8";
                fields[4].Text = "F9";
                fields[5].Text = "F7";
                fields[6].Text = "F11";
                fields[7].Text = "Ctrl+Shift+R";
                fields[8].Text = "Shift+F2";
                Click(FindButton(dialog, "Сохранить сочетания"));
                dialog.Close();
            });
            using var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "journal-preferences.json")));
            CheckThat(saved.RootElement.GetProperty("CompareShortcut").GetString() == "F6" &&
                saved.RootElement.GetProperty("DeleteShortcut").GetString() == "F8" &&
                saved.RootElement.GetProperty("CommentShortcut").GetString() == "F9" &&
                saved.RootElement.GetProperty("PreviousDifferenceShortcut").GetString() == "F7" &&
                saved.RootElement.GetProperty("NextDifferenceShortcut").GetString() == "F11" &&
                saved.RootElement.GetProperty("EditReplayShortcut").GetString() == "Ctrl+Shift+R" &&
                saved.RootElement.GetProperty("EditAliasShortcut").GetString() == "Shift+F2", "новые сочетания сохранены");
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
        await WaitUntil(() => panel.LeftEditor.Rows.Any(row => row.Changed));
        Console.WriteLine("PASS WPF: сравнение открывается с двумя текстовыми панелями.");
        CheckThat(panel.Left != panel.Right && panel.Candidates.Items.Count == 2, "оба запроса доступны в сравнении");
        CheckThat(!panel.Candidates.IsVisible && panel.WithContext.IsChecked == true,
            "для двух запросов список свёрнут, просмотр по умолчанию с контекстом");
        Click(panel.ChooseRequests);
        window.UpdateLayout();
        var before = panel.Left;
        var swap = Children<RadioButton>(panel.Candidates).Single(b => b.DataContext == before &&
            System.Windows.Automation.AutomationProperties.GetName(b) == "Сравнить справа");
        swap.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CheckThat(panel.Right == before, "можно поменять стороны");
        panel.FormatJson.IsChecked = false;
        InvokeMenu(panel.FormatJson);
        panel.IgnoreJsonOrder.IsChecked = true;
        InvokeMenu(panel.IgnoreJsonOrder);
        panel.Side.SelectedIndex = 0;
        panel.Section.SelectedIndex = 0;
        await WaitUntil(() => panel.RightEditor.Rows.Any(r => r.RightText?.Contains(before!.Request.Url) == true));
        panel.Section.SelectedIndex = 1;
        await WaitUntil(() => panel.LeftEditor.Rows.Any(r => r.LeftText?.Contains("Host:", StringComparison.OrdinalIgnoreCase) == true));
        panel.ChangesOnly.IsChecked = true;
        CheckThat(panel.LeftEditor.Rows.All(row => row.Changed), "фильтр различий");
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
            pairPanel.ChangesOnly.IsChecked == true && pairPanel.WithContext.IsChecked == false &&
            pairPanel.FormatJson.IsChecked == false && pairPanel.IgnoreJsonOrder.IsChecked == true,
            "новая вкладка восстанавливает все параметры сравнения в пределах сеанса");
        pairPanel.FullText.IsChecked = true;
        pairPanel.FormatJson.IsChecked = true;
        InvokeMenu(pairPanel.FormatJson);
        pairPanel.Side.SelectedIndex = 1;
        pairPanel.Section.SelectedIndex = 2;
        Click(pairPanel.ChooseRequests);
        window.UpdateLayout();
        var comparisonSplitter = Children<GridSplitter>(pairPanel).Single();
        var comparisonToolbar = (WrapPanel)pairPanel.Side.Parent;
        double ResultGap() => pairPanel.LeftPane.TranslatePoint(new Point(), pairPanel).Y -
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
            Request = new Packet { Text = """{"item":{"id":1,"price":69.5750}}""" }
        });
        pairPanel.SetValue(ExchangeComparison.RightProperty, new Exchange
        {
            Response = new Packet { Text = """[{"price":7,"id":2},{"price":5,"id":1,}]""" },
            Request = new Packet { Text = """{"item":{"price":69.6050,"id":1}}""" }
        });
        pairPanel.IgnoreJsonOrder.IsChecked = false;
        InvokeMenu(pairPanel.IgnoreJsonOrder);
        await WaitUntil(() => pairPanel.Summary.Text.StartsWith("Строк с различиями:"));
        pairPanel.IgnoreJsonOrder.IsChecked = true;
        InvokeMenu(pairPanel.IgnoreJsonOrder);
        await WaitUntil(() => pairPanel.Summary.Text == "Совпадает без учёта порядка");
        CheckThat(Equals(pairPanel.Summary.Foreground, window.FindResource("SocketIncoming")), "перестановка выделяется голубым");
        pairPanel.SetValue(ExchangeComparison.RightProperty, new Exchange
        {
            Response = new Packet { Text = """[ { "id": 1, "price": 5 }, { "id": 2, "price": 7 } ]""" },
            Request = new Packet { Text = """{"item":{"price":69.6050,"id":1}}""" }
        });
        InvokeMenu(pairPanel.IgnoreJsonOrder);
        await WaitUntil(() => pairPanel.Summary.Text == "Совпадает");
        CheckThat(Equals(pairPanel.Summary.Foreground, window.FindResource("SocketOutgoing")), "одинаковый порядок выделяется зелёным при разном форматировании");
        CheckThat(!JsonComparison.MatchesInOrder("""{"a":1,"b":2}""", """{"b":2,"a":1}""", CancellationToken.None),
            "учитывается порядок полей объекта");
        pairPanel.Side.SelectedIndex = 0;
        await WaitUntil(() => pairPanel.Summary.Text == "Строк с различиями: 1");
        CheckThat(Equals(pairPanel.Summary.Foreground, window.FindResource("Muted")), "цвет совпадения сброшен при различиях");
        CheckThat(pairPanel.ArrayKeys.Visibility == Visibility.Collapsed, "объект без массива скрывает пункт ключей");
        var leftEditor = pairPanel.LeftEditor;
        var rightEditor = pairPanel.RightEditor;
        int priceLine = Array.FindIndex(leftEditor.Rows.ToArray(), row => row.Changed) + 1;
        leftEditor.ScrollToLine(priceLine);
        window.UpdateLayout();
        void CheckNumericHighlight(DiffText editor, string brush, string value, string changedDigits)
        {
            var view = editor.TextArea.TextView;
            view.EnsureVisualLines();
            var line = view.GetVisualLine(priceLine);
            var parts = line.Elements;
            string Text(ICSharpCode.AvalonEdit.Rendering.VisualLineElement part) =>
                editor.Document.GetText(line.FirstDocumentLine.Offset + part.RelativeTextOffset, part.DocumentLength);
            var tinted = parts.Where(part => Equals(part.TextRunProperties.BackgroundBrush, window.FindResource(brush))).ToArray();
            CheckThat(string.Concat(tinted.Select(Text)) == value &&
                Text(tinted.Single(part => part.TextRunProperties.Typeface.Weight == FontWeights.Bold &&
                    part.TextRunProperties.TextDecorations.Count > 0)) == changedDigits &&
                parts.Any(part => Text(part) == "\"price\"" &&
                    Equals(part.TextRunProperties.ForegroundBrush, window.FindResource("JsonKey"))),
                "целое число выделено, изменившиеся цифры подчёркнуты, ключ окрашен как JSON");
        }
        CheckNumericHighlight(leftEditor, "DiffRemoved", "69.5750", "57");
        CheckNumericHighlight(rightEditor, "HighlightGreen", "69.6050", "60");
        Console.WriteLine("PASS WPF: подсветка синтаксиса и изменённых цифр.");
        var plain = Enumerable.Range(1, 200).Select(i => $"Line {i}").ToArray();
        var modified = (string[])plain.Clone();
        modified[34] = "Updated line 35";
        modified[174] = "Updated line 175";
        pairPanel.SetValue(ExchangeComparison.LeftProperty, new Exchange { Request = new Packet { Text = string.Join('\n', plain) } });
        pairPanel.SetValue(ExchangeComparison.RightProperty, new Exchange { Request = new Packet { Text = string.Join('\n', modified) } });
        pairPanel.IgnoreJsonOrder.IsChecked = false;
        InvokeMenu(pairPanel.IgnoreJsonOrder);
        await WaitUntil(() => leftEditor.Rows.Count == plain.Length);
        CheckThat(pairPanel.ArrayKeys.Visibility == Visibility.Collapsed, "текстовое тело скрывает пункт ключей");
        var manyLines = leftEditor.Rows.ToArray();
        leftEditor.ScrollToHome();
        window.UpdateLayout();
        double LeftOffset() => leftEditor.TextArea.TextView.VerticalOffset;
        double RightOffset() => rightEditor.TextArea.TextView.VerticalOffset;
        void Wheel(DiffText editor, int delta)
        {
            var scroll = Children<ScrollViewer>(editor).First();
            var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
                { RoutedEvent = Mouse.MouseWheelEvent };
            scroll.RaiseEvent(args);
        }
        Wheel(leftEditor, -120);
        await WaitUntil(() => LeftOffset() > 0 && Math.Abs(LeftOffset() - RightOffset()) < .5);
        Wheel(rightEditor, 120);
        await WaitUntil(() => LeftOffset() == 0 && RightOffset() == 0);
        leftEditor.Select(5, 6);
        CheckThat(leftEditor.IsReadOnly && rightEditor.IsReadOnly && leftEditor.SelectedComparedText() == "1" + Environment.NewLine + "Line",
            "можно выделить часть двух строк в редакторе для чтения");
        var copyEditor = new DiffText();
        copyEditor.SetRows([new(1, "old", 1, "new"), new(null, null, 2, "inserted"),
            new(null, null, null, null) { FoldStart = 2, FoldCount = 3 }, new(5, "", 6, ""),
            new(6, "tail", 7, "tail")], new Dictionary<ComparedLine, ComparisonSyntax.Token[]>());
        copyEditor.Select(1, copyEditor.Document.TextLength - 3);
        CheckThat(copyEditor.SelectedComparedText() == string.Join(Environment.NewLine, "ld", "", "ta"),
            "при копировании зазоры и подписи свёртки пропускаются, исходные пустые строки остаются");
        Console.WriteLine("PASS WPF: синхронная прокрутка и копирование через строки.");
        pairPanel.WithContext.IsChecked = true;
        CheckThat(leftEditor.Rows.Count < manyLines.Length && !leftEditor.Rows.Contains(manyLines[104]),
            "блок совпадающих строк скрывается");
        var fold = leftEditor.Rows.First(row => row.IsFold);
        CheckThat(fold.FoldLabel(false) == $"Скрытые строки ({fold.FoldCount})", "обычный текст показывает только счётчик");
        CheckAnnotationThemes(leftEditor, fold, directory);
        pairPanel.ToggleFold(fold);
        CheckThat(leftEditor.Rows.Contains(manyLines[fold.FoldStart]) && ReferenceEquals(leftEditor.Rows, rightEditor.Rows),
            "блок раскрывается одновременно в обеих панелях");
        Console.WriteLine("PASS WPF: синхронное раскрытие блока.");
        Click(pairPanel.LeftSearchButton);
        var leftFind = Children<TextBox>(pairPanel.LeftPane).Single();
        leftFind.Text = "Line 105";
        await WaitUntil(() => Children<TextBlock>(pairPanel.LeftPane).Any(label => label.Text == "1 из 1"));
        CheckThat(leftEditor.Rows.Contains(manyLines[104]) &&
            pairPanel.LeftSearchHit is KeyValuePair<ComparedLine, DiffSearchHit> leftHit && ReferenceEquals(leftHit.Key, manyLines[104]),
            "поиск автоматически раскрывает совпадение");
        CheckThat(pairPanel.RightSearchHit == null,
            "поиск слева не переходит на правую сторону");
        Console.WriteLine("PASS WPF: поиск слева раскрывает блок и выделяет совпадение.");
        Click(pairPanel.RightSearchButton);
        var rightFind = Children<TextBox>(pairPanel.RightPane).Single();
        rightFind.Text = "Updated line";
        await WaitUntil(() => Children<TextBlock>(pairPanel.RightPane).Any(label => label.Text == "1 из 2"));
        Click(Children<Button>(pairPanel.RightPane).Single(button => AutomationProperties.GetName(button) == "Следующее совпадение справа"));
        CheckThat(Children<TextBlock>(pairPanel.RightPane).Any(label => label.Text == "2 из 2") &&
            pairPanel.RightSearchHit is KeyValuePair<ComparedLine, DiffSearchHit> rightHit && ReferenceEquals(rightHit.Key, manyLines[174]) &&
            leftFind.Text == "Line 105" &&
            pairPanel.LeftSearchHit != null, "поиск справа независимо хранит и листает совпадения");
        Console.WriteLine("PASS WPF: независимый поиск справа.");
        bool PressDifferenceKey(Key key, UIElement target)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window),
                Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            target.RaiseEvent(args);
            return args.Handled;
        }
        var jumps = new List<int>();
        pairPanel.Overview.Jump += jumps.Add;
        CheckThat(!PressDifferenceKey(Key.J, leftFind) && jumps.Count == 0, "J в поле поиска вводит символ");
        Click(Children<Button>(pairPanel.RightPane).Single(button => AutomationProperties.GetName(button) == "Закрыть поиск справа"));
        Click(Children<Button>(pairPanel.LeftPane).Single(button => AutomationProperties.GetName(button) == "Закрыть поиск слева"));
        CheckThat(PressDifferenceKey(Key.S, leftEditor.TextArea) && PressDifferenceKey(Key.J, rightEditor.TextArea) &&
            jumps.SequenceEqual(new[] { 34, 174 }) && Equals(pairPanel.PreviousDifference.ToolTip, "Предыдущая группа изменений (S)") &&
            Equals(pairPanel.NextDifference.ToolTip, "Следующая группа изменений (J)"), "S и J переходят между группами изменений");
        Click(pairPanel.PreviousDifference);
        pairPanel.Overview.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window),
            Environment.TickCount, Key.Down) { RoutedEvent = Keyboard.KeyDownEvent });
        await WaitUntil(() => leftEditor.TextArea.TextView.VisualLinesValid &&
            leftEditor.TextArea.TextView.VisualLines.Any(line =>
                ReferenceEquals(leftEditor.Rows[line.FirstDocumentLine.LineNumber - 1], manyLines[174])));
        Console.WriteLine("PASS WPF: переход к следующему отличию.");
        pairPanel.FullText.IsChecked = true;
        await CheckArrayKeys(window, pairPanel, directory);
        await CheckFoldBreadcrumbs(pairPanel);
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

    private static async Task CheckFoldBreadcrumbs(ExchangeComparison panel)
    {
        const string rootArray = """
            [
              {
                "Yield": 0
              }
            ]
            """;
        CheckThat(JsonComparison.FoldBreadcrumbs(rootArray, [(0, rootArray.IndexOf("    \"Yield\"", StringComparison.Ordinal))],
            CancellationToken.None).Count == 0, "один индекс без имени свойства не дописывается к счётчику");

        static Exchange Sample(int balance, bool insert)
        {
            object[] items = [false, new { Account = new { Name = "Клиент", cash = 1, limit = 2,
                available = 3, open = 4, reserved = 5, max = 6, min = 7, balance, currency = "RUB" } }];
            if (insert) items = items.Prepend(true).ToArray();
            return new Exchange
            {
                Request = new Packet { Url = "https://fixture.test/fold-breadcrumbs" },
                Response = new Packet { Text = System.Text.Json.JsonSerializer.Serialize(new { items }) }
            };
        }

        panel.SetValue(ExchangeComparison.LeftProperty, Sample(10, false));
        panel.SetValue(ExchangeComparison.RightProperty, Sample(11, true));
        panel.WithContext.IsChecked = true;
        panel.IgnoreJsonOrder.IsChecked = false;
        InvokeMenu(panel.IgnoreJsonOrder);
        await WaitUntil(() => panel.LeftEditor.Rows.Any(row => row.IsFold));
        var fold = panel.LeftEditor.Rows.Single(row => row.IsFold);
        string prefix = $"Скрытые строки ({fold.FoldCount})  |  [ ] items › {{ }} ";
        CheckThat(panel.LeftEditor.Text.Contains(prefix + "1 › { } Account") &&
            panel.RightEditor.Text.Contains(prefix + "2 › { } Account"),
            "подпись свёртки показывает положение вложенного объекта отдельно для каждой стороны");
        panel.ToggleFold(fold);
        CheckThat(panel.LeftEditor.Text.Contains($"Свернуть строки ({fold.FoldCount})") &&
            panel.RightEditor.Text.Contains("2 › { } Account"), "путь сохраняется при раскрытии");
        Console.WriteLine("PASS WPF: JSON breadcrumbs in collapsed comparison rows.");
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
        await WaitUntil(() => panel.ArrayKeys.Visibility == Visibility.Visible);
        Console.WriteLine("PASS WPF: ключи массивов доступны для JSON-массива.");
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
        InvokeMenu(panel.ArrayKeys);
        await inspect.Task.Unwrap();
        await WaitUntil(() => panel.LeftEditor.Rows.Any(r => r.LeftText?.Contains("\"Amount\": 100") == true));
        var changed = panel.LeftEditor.Rows.Where(row => row.Changed).ToArray();
        var pairedChange = changed.Single(row => row.LeftText != null && row.RightText != null);
        CheckThat(pairedChange.LeftText!.Contains("100") && pairedChange.RightText!.Contains("101") &&
            changed.Any(row => row.LeftText == null && row.RightText?.Contains("\"NEW\"") == true),
            "составной ключ сопоставляет нужный счёт, учитывает null и показывает новый элемент отдельно");
        panel.ChangesOnly.IsChecked = true;
        Click(panel.ChangesOnly);
        var groupHeaders = panel.LeftEditor.Rows.Where(row => row.IsGroup).Select(row => row.GroupLabel).ToArray();
        CheckThat(groupHeaders.Length == 2 && groupHeaders.Any(label => label?.Contains("Account.AccountId = 2") == true) &&
            groupHeaders.Any(label => label?.StartsWith("Добавлен") == true), "различия подписаны значениями составного ключа");
        CheckAnnotationThemes(panel.RightEditor, panel.RightEditor.Rows.First(row => row.IsGroup), directory);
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

    private static void CheckWorkspaceTabs(MainWindow window, string directory)
    {
        var list = new TextBox();
        var editor = new TextBox();
        var journalTab = (TabItem)window.WorkTabs.Items[0];
        string previousTheme = ThemeManager.CurrentId;
        try
        {
            window.OpenWorkspace("Локальная подмена", list);
            var listTab = (TabItem)window.WorkTabs.SelectedItem;
            window.OpenWorkspace("Подмена · Тест", editor);
            var editorTab = (TabItem)window.WorkTabs.SelectedItem;
            var tabs = new[] { journalTab, listTab, editorTab };
            foreach (var theme in ThemeManager.Themes)
            {
                ThemeManager.Select(theme.Id, directory);
                foreach (var selected in tabs)
                {
                    window.WorkTabs.SelectedItem = selected;
                    window.UpdateLayout();
                    foreach (var tab in tabs)
                    {
                        var surface = (Border)tab.Template.FindName("WorkspaceTabSurface", tab);
                        var label = (ContentPresenter)tab.Template.FindName("WorkspaceTabLabel", tab);
                        var indicator = (Border)tab.Template.FindName("WorkspaceTabIndicator", tab);
                        bool active = tab == selected;
                        var fill = (SolidColorBrush)window.FindResource("Selection");
                        var ink = (SolidColorBrush)window.FindResource(active ? "SelectionInk" : "Muted");
                        CheckThat(Equals(surface.Background, fill) == active &&
                            indicator.IsVisible == active && (!active || indicator.ActualHeight >= 2) &&
                            Equals(TextElement.GetForeground(label), ink) &&
                            TextElement.GetFontWeight(label) == (active ? FontWeights.SemiBold : FontWeights.Normal),
                            $"оформление активной рабочей вкладки · {theme.Name}");
                        if (tab.Header is StackPanel header && header.Children[0] is TextBlock caption)
                            CheckThat(Equals(caption.Foreground, ink), $"цвет видимого заголовка вкладки · {theme.Name}");
                    }
                }
            }
            editor.Focus();
            CheckThat(editorTab.IsSelected &&
                ((Border)editorTab.Template.FindName("WorkspaceTabIndicator", editorTab)).IsVisible,
                "активная вкладка выделена при фокусе в редакторе");
            Console.WriteLine("PASS WPF: selected workspace tab remains distinct in every theme.");
        }
        finally
        {
            window.CloseWorkspace(editor);
            window.CloseWorkspace(list);
            window.WorkTabs.SelectedItem = journalTab;
            ThemeManager.Select(previousTheme, directory);
        }
    }

    private static void CheckScriptEditor(MainWindow window, string directory)
    {
        string profile = Path.Combine(directory, "script-editor");
        var engine = new RuleEngine(profile);
        var existing = new ScriptRule
        {
            Name = "Локальный тест", Pattern = "http://localhost/editor-fixture", Enabled = false,
            ResponseCode = "// Комментарий\nconst sample = 1;"
        };
        engine.Save(new RuleSet { Scripts = [existing] });
        RuleDialog.Manage(window, engine, "Скрипты");
        window.UpdateLayout();
        var listTab = (TabItem)window.WorkTabs.SelectedItem;
        var list = (RuleDialog.ScriptListPanel)listTab.Tag;
        var grid = Children<DataGrid>(list).Single();
        Button Action(FrameworkElement panel, string label) =>
            Children<Button>(panel).Single(button => Equals(button.Content, label));

        int windows = Application.Current.Windows.Count;
        Click(Action(list, "Изменить"));
        window.UpdateLayout();
        var editTab = (TabItem)window.WorkTabs.SelectedItem;
        var editor = (ScriptRuleEditor)editTab.Tag;
        CheckThat(windows == Application.Current.Windows.Count && window.WorkTabs.Items.Contains(listTab),
            "редактор скрипта открывается рядом со списком во вкладке того же окна");
        var tabs = Children<TabControl>(editor).Single();
        var console = Children<TextBox>(editor).Single(box => AutomationProperties.GetName(box) == "Вывод скрипта");
        var response = (ScriptCodeEditor)((TabItem)tabs.SelectedItem).Content;
        var method = Children<ComboBox>(editor).Single(box => AutomationProperties.GetName(box) == "HTTP-метод");
        CheckThat(Equals(((TabItem)tabs.SelectedItem).Header, "Ответ") && response.ShowLineNumbers &&
            Children<GridSplitter>(editor).Single().IsVisible && console.Visibility == Visibility.Collapsed &&
            method.IsEditable && method.Items.Contains("ANY") && method.Items.Contains("PATCH"),
            "заполненный этап открыт, рядом есть консоль и список HTTP-методов");

        string originalTheme = ThemeManager.CurrentId;
        try
        {
            foreach (var theme in ThemeManager.Themes)
            {
                ThemeManager.Select(theme.Id, profile);
                window.UpdateLayout();
                var view = response.TextArea.TextView;
                view.EnsureVisualLines();
                foreach (var (lineNumber, sample, resource) in new[] { (1, "// Комментарий", "Muted"), (2, "const", "JsonKey"), (2, "1", "JsonNumber") })
                {
                    var line = view.GetVisualLine(lineNumber);
                    var part = line.Elements.Single(element => element.DocumentLength > 0 &&
                        response.Document.GetText(line.FirstDocumentLine.Offset + element.RelativeTextOffset, element.DocumentLength) == sample);
                    var ink = (SolidColorBrush)part.TextRunProperties.ForegroundBrush;
                    double a = Luminance(ink.Color), b = Luminance(((SolidColorBrush)response.Background).Color);
                    CheckThat(Equals(ink, window.FindResource(resource)) &&
                        (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05) >= 4.5, $"контраст JavaScript · {theme.Name} · {sample}");
                }
            }
        }
        finally { ThemeManager.Select(originalTheme, profile); }

        response.Text = "const = ;";
        Click(Action(editor, "Сохранить"));
        CheckThat(engine.Read().Scripts.Single().ResponseCode == existing.ResponseCode &&
            Children<TextBlock>(editor).Any(label => label.Text.Contains("Синтаксическая ошибка JavaScript")), "синтаксическая ошибка видна в редакторе");
        response.Text = "console.log('updated fixture');";
        method.Text = "PROPFIND";
        Children<TextBox>(editor).Single(box => AutomationProperties.GetName(box) == "Название скрипта").Text = "Переименованный скрипт";
        ApplicationCommands.Save.Execute(null, response.TextArea);
        CheckThat(ReferenceEquals(window.WorkTabs.SelectedItem, editTab) &&
            grid.Items.OfType<ScriptRule>().Single() is { Enabled: false, Name: "Переименованный скрипт", Method: "PROPFIND", ResponseCode: "console.log('updated fixture');" },
            "Ctrl+S сохраняет нестандартный метод и обновляет список сразу");

        var consoleEvent = typeof(RuleEngine).GetField("ScriptConsole", BindingFlags.Instance | BindingFlags.NonPublic)!;
        window.WorkTabs.SelectedItem = listTab;
        var subscribers = (Action<string, string>)consoleEvent.GetValue(engine)!;
        subscribers.Invoke("another-rule", "лишняя запись");
        subscribers.Invoke(existing.Id, "тестовое сообщение");
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Click(Action(list, "Изменить"));
        window.UpdateLayout();
        CheckThat(ReferenceEquals(window.WorkTabs.SelectedItem, editTab) &&
            console.IsVisible && console.Text.Trim() == "тестовое сообщение", "повторное открытие выбирает ту же вкладку, лог поступает и в фоне");
        Click(Action(editor, "Очистить"));
        CheckThat(console.Visibility == Visibility.Collapsed && console.Text == "", "консоль очищается");
        Click(Action(editor, "Закрыть"));
        CheckThat(!window.WorkTabs.Items.Contains(editTab) && consoleEvent.GetValue(engine) == null, "закрытие вкладки отключает консоль");

        window.WorkTabs.SelectedItem = listTab;
        Click(Action(list, "Создать"));
        window.UpdateLayout();
        var draft = (ScriptRuleEditor)((TabItem)window.WorkTabs.SelectedItem).Tag;
        Children<TextBox>(draft).Single(box => AutomationProperties.GetName(box) == "URL скрипта").Text = "http://localhost/editor-new";
        Children<ComboBox>(draft).Single(box => AutomationProperties.GetName(box) == "HTTP-метод").SelectedItem = "GET";
        var format = Children<ComboBox>(draft).Single(box => AutomationProperties.GetName(box) == "Формат скрипта");
        var codeTabs = Children<TabControl>(draft).Single();
        var nativeTab = (TabItem)codeTabs.SelectedItem;
        ((ScriptCodeEditor)nativeTab.Content).Text = "console.log('native draft');";
        format.SelectedItem = ScriptRule.ProxymanFormat;
        window.UpdateLayout();
        var imported = (TabItem)codeTabs.SelectedItem;
        const string importedCode = "async function onResponse(context, url, request, response) { return response; }";
        ((ScriptCodeEditor)imported.Content).Text = importedCode;
        CheckThat(Equals(imported.Header, "JavaScript") && nativeTab.Visibility == Visibility.Collapsed &&
            Action(draft, "Открыть .js…").IsVisible && Action(draft, "Пробный запуск…").IsVisible,
            "режим Proxyman показывает единый редактор, импорт и пробный запуск");
        format.SelectedItem = ScriptRule.NativeFormat;
        CheckThat(ReferenceEquals(codeTabs.SelectedItem, nativeTab) &&
            ((ScriptCodeEditor)nativeTab.Content).Text == "console.log('native draft');", "смена формата сохраняет черновик");
        format.SelectedItem = ScriptRule.ProxymanFormat;
        Click(Action(draft, "Сохранить"));
        CheckThat(grid.Items.OfType<ScriptRule>().Count() == 2 &&
            grid.SelectedItem is ScriptRule { Pattern: "http://localhost/editor-new", Method: "GET",
                Format: ScriptRule.ProxymanFormat, ProxymanCode: importedCode }, "созданный скрипт Proxyman сразу появляется в списке");
        Click(Action(draft, "Закрыть"));
        window.CloseWorkspace(list);
        Console.WriteLine("PASS WPF: script tabs, list refresh, live console, HTTP dropdown and theme contrast.");

        static double Luminance(Color color) => .2126 * color.ScR + .7152 * color.ScG + .0722 * color.ScB;
    }

    private static async Task CheckScriptPreview(MainWindow window)
    {
        const string title = "Пробный запуск скрипта";
        const string resultJson = """{"item":"updated"}""";
        var open = window.Dispatcher.InvokeAsync(() => ScriptPreviewDialog.Show(window, new ScriptRule
        {
            ResponseCode = "message.body = '" + resultJson + "';"
        }), DispatcherPriority.Background);
        Window? dialog = null;
        try
        {
            await WaitUntil(() => (dialog = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Title == title)) is not null);
            var preview = dialog!;
            preview.Opacity = 0;
            preview.UpdateLayout();
            var input = Children<JsonTextView>(preview).Single(editor => !editor.IsReadOnly);
            var output = Children<JsonTextView>(preview).Single(editor => editor.IsReadOnly);
            CheckThat(Math.Abs(input.TranslatePoint(new Point(), preview).Y - output.TranslatePoint(new Point(), preview).Y) < 1,
                "тела пробного запуска выровнены");
            input.Text = """{"item":"sample"}""";
            Click(FindButton(preview, "Форматировать JSON"));
            CheckThat(input.Text.Contains('\n') && input.Text.Contains("\"item\": \"sample\""), "форматирование исходного тела");

            Click(FindButton(preview, "Выполнить"));
            await WaitUntil(() => output.Text.Contains("updated"));
            var format = Children<CheckBox>(preview).Single(box => AutomationProperties.GetName(box) == "Форматировать JSON в результате");
            CheckThat(output.Text.Contains('\n') && output.Text.Contains("\"item\": \"updated\"") &&
                Children<TextBox>(preview).Any(box => box.Text.StartsWith("HTTP 200") && box.Text.Contains("Content-Type")),
                "результат по умолчанию отформатирован, статус и заголовки показаны отдельно");
            format.IsChecked = false;
            CheckThat(output.Text == resultJson, "переключение показывает исходный результат");
            format.IsChecked = true;

            ApplicationCommands.Find.Execute(null, input.TextArea);
            preview.UpdateLayout();
            var sourceSearch = Children<ICSharpCode.AvalonEdit.Search.SearchPanel>(preview).Single(panel => !panel.IsClosed);
            sourceSearch.SearchPattern = "sample";
            Click(Children<Button>(preview).Single(button => AutomationProperties.GetName(button) == "Поиск · Ответ · результат"));
            preview.UpdateLayout();
            var resultSearch = Children<ICSharpCode.AvalonEdit.Search.SearchPanel>(preview)
                .Single(panel => !panel.IsClosed && panel != sourceSearch);
            resultSearch.SearchPattern = "updated";
            await WaitUntil(() => Equals(sourceSearch.Tag, "1 из 1") && Equals(resultSearch.Tag, "1 из 1"));
            Console.WriteLine("PASS WPF: JSON formatting, original result, aligned panes and independent search in the script preview.");
        }
        finally
        {
            if (dialog?.IsLoaded == true) dialog.Close();
            await open.Task;
        }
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

        var editor = OpenMapEditor(window, () => InvokeMenu(create));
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
            body.Text = modified;
            window.WorkTabs.SelectedItem = mapTab;
            window.WorkTabs.SelectedIndex = 0;
            CheckThat(ReferenceEquals(editor, OpenMapEditor(window, () => InvokeMenu(create))) && body.Text == modified,
                "переключение вкладок сохраняет черновик, команда из журнала повторно открывает ту же вкладку");
            ShowHeaders(editor);
            Click(FindButton(editor,"+ Строка"));
            var table=Children<DataGrid>(editor).Single();
            var item=table.SelectedItem;
            SetCell(table,item,0,"X-TraceDesk-Test");
            SetCell(table,item,1,"from-disk");
            Click(FindButton(editor,"Сохранить"));
            CheckThat(ReferenceEquals(window.ToolWorkspace.Content, editor) &&
                ((TabItem)window.WorkTabs.SelectedItem).ToolTip?.ToString()?.StartsWith("Подмена · ") == true &&
                Children<TextBlock>(editor).Any(label => label.Text == "Подмена сохранена."),
                "первое сохранение оставляет вкладку открытой и обновляет её заголовок");
            Click(FindButton(editor, "Сохранить"));
            CheckThat(ReferenceEquals(window.ToolWorkspace.Content, editor) && rules.Items.OfType<MapRule>().Count() == 1,
                "повторное сохранение новой подмены обновляет ту же запись");
            Click(FindButton(editor, "Закрыть"));
        }
        var bodyPath = Directory.GetFiles(Path.Combine(directory,"responses")).Single();
        var added=rules.Items.OfType<MapRule>().Single();
        CheckThat(added.Status==202 && window.WorkTabs.SelectedIndex==0,"новая подмена появилась в открытой фоновой вкладке");
        CheckThat(File.ReadAllText(bodyPath)==modified,"содержимое файла подмены");
        await CheckMapBodyTools(window, create, bodyPath, modified);

        editor = OpenMapEditor(window, () => InvokeMenu(create));
        {
            var body = Children<JsonTextView>(editor).Single(box => !box.IsReadOnly);
            CheckThat(body.Text == modified && Children<TextBox>(editor).Any(box => box.Text == "202"),
                "повторная команда из журнала открывает сохранённую подмену");
            body.Text = "{";
            Click(FindButton(editor, "Сохранить"));
            CheckThat(ReferenceEquals(window.ToolWorkspace.Content, editor) &&
                      Children<TextBlock>(editor).Any(label => label.Text.Contains("Ошибка JSON"))
                      && File.ReadAllText(bodyPath) == modified,
                "некорректный JSON показан в редакторе, файл сохраняет прежнее содержимое");
            body.Text = """{"source":"desktop-editor","count":10}""";
            Children<TextBox>(editor).Single(box=>box.Text==added.Name).Text="Обновлённое правило";
            ApplicationCommands.Save.Execute(null, editor);
            CheckThat(ReferenceEquals(window.ToolWorkspace.Content, editor) && File.ReadAllText(bodyPath) == body.Text,
                "Ctrl+S сохраняет изменения без закрытия редактора");
            body.Text = revised;
            Click(FindButton(editor, "Сохранить"));
            CheckThat(ReferenceEquals(window.ToolWorkspace.Content, editor) && File.ReadAllText(bodyPath) == revised,
                "редактор сохраняет последовательные изменения без конфликта с собственным сохранением");
            Click(FindButton(editor, "Закрыть"));
        }
        CheckThat(Directory.GetFiles(Path.Combine(directory, "responses")).Single() == bodyPath &&
                  File.ReadAllText(bodyPath) == revised, "повторное редактирование обновляет тот же файл");

        CheckThat(window.WorkTabs.SelectedIndex==0 && rules.SelectedItem is MapRule current &&
            current.Id==added.Id && current.Name=="Обновлённое правило", "изменённое правило обновилось с сохранением выделения");
        window.WorkTabs.SelectedItem = mapTab;
        window.UpdateLayout();
        {
            CheckThat(Children<DataGrid>(window.ToolWorkspace).Single().Items.OfType<MapRule>().Count() == 1,
                "в списке одно правило после повторного сохранения");
            editor = OpenMapEditor(window, () => Click(FindButton(window.ToolWorkspace, "Изменить")));
            var boxes = Children<TextBox>(editor).ToArray();
            CheckThat(boxes.Any(t => t.Text == "202") && Children<JsonTextView>(editor).Any(t => t.Text == revised) &&
                boxes.Any(t => t.Text == url) && boxes.All(t => t.Text != bodyPath), "сохранённый статус, полный URL и JSON в редакторе");
            ShowHeaders(editor);
            var table = Children<DataGrid>(editor).Single();
            CheckThat(table.Items.Cast<PairRow>().Any(r => r.Key == "X-TraceDesk-Test" && r.Value == "from-disk"),
                "сохранённый заголовок в редакторе");
            Click(FindButton(editor, "Отмена"));
            CheckThat(ReferenceEquals(window.WorkTabs.SelectedItem, mapTab), "отмена возвращает в список подмен");
        }
        window.WorkTabs.SelectedIndex=0;

        using var result=await client.GetAsync(url);
        CheckThat(result.StatusCode==HttpStatusCode.Accepted && result.Headers.GetValues("X-TraceDesk-Test").Single()=="from-disk"
            && await result.Content.ReadAsStringAsync()==revised,"ответ локальной подмены на стороне клиента");
        Console.WriteLine("PASS WPF Map Local: workspace tabs, retained drafts, save shortcut, list refresh and loopback response.");
    }

    private static RuleDialog.MapEditorPanel OpenMapEditor(MainWindow window, Action open)
    {
        int windows = Application.Current.Windows.Count;
        open();
        window.UpdateLayout();
        CheckThat(Application.Current.Windows.Count == windows && window.ToolWorkspace.Content is RuleDialog.MapEditorPanel,
            "редактор подмены открывается рабочей вкладкой");
        return (RuleDialog.MapEditorPanel)window.ToolWorkspace.Content;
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

    private static void CheckAnnotationThemes(DiffText editor, ComparedLine row, string directory)
    {
        int number = Array.IndexOf(editor.Rows.ToArray(), row) + 1;
        editor.ScrollToLine(number);
        var view = editor.TextArea.TextView;
        string original = ThemeManager.CurrentId;
        try
        {
            foreach (var theme in ThemeManager.Themes)
            {
                ThemeManager.Select(theme.Id, directory);
                editor.UpdateLayout();
                view.EnsureVisualLines();
                var line = view.GetVisualLine(number);
                var font = (FontFamily)editor.FindResource("UiFont");
                var textBrush = (SolidColorBrush)editor.FindResource("Muted");
                var fill = (SolidColorBrush)editor.FindResource("Canvas");
                CheckThat(line.Elements.Any(element => element.DocumentLength > 0 &&
                    element.TextRunProperties.Typeface.FontFamily.Equals(font) &&
                    element.TextRunProperties.Typeface.Weight == FontWeights.SemiBold &&
                    Equals(element.TextRunProperties.ForegroundBrush, textBrush)), $"шрифт и цвет служебной строки · {theme.Name}");

                var drawing = new DrawingGroup();
                using (var context = drawing.Open())
                    foreach (var renderer in view.BackgroundRenderers)
                        renderer.Draw(view, context);
                var rowBounds = new Rect(0, line.VisualTop - view.VerticalOffset, view.ActualWidth, line.Height);
                var fills = drawing.Children.OfType<GeometryDrawing>()
                    .Where(item => item.Geometry.Bounds.Top < rowBounds.Bottom && item.Geometry.Bounds.Bottom > rowBounds.Top)
                    .ToArray();
                CheckThat(fills.Length == 1 && Equals(fills[0].Brush, fill) && fills[0].Geometry.Bounds == rowBounds,
                    $"ровный фон без линий · {theme.Name}");
                double a = Luminance(textBrush.Color), b = Luminance(fill.Color);
                CheckThat((Math.Max(a, b) + .05) / (Math.Min(a, b) + .05) >= 4.5,
                    $"контраст подписи служебной строки · {theme.Name}");
            }
        }
        finally { ThemeManager.Select(original, directory); }

        static double Luminance(Color color) => .2126 * color.ScR + .7152 * color.ScG + .0722 * color.ScB;
    }

    private static void ShowHeaders(FrameworkElement editor)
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
    private static Button FindButton(DependencyObject root,string name)=>Children<Button>(root).Single(b=>Equals(b.Content,name));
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
