using System.IO;
using System.Diagnostics;
using System.Collections.Specialized;
using System.Text.Json;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using TraceDesk.Core;
using TraceDesk.Desktop;

internal static partial class Program
{
    private static async Task CheckPinnedPaths(string directory, IUserProxySettings settings)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "journal-preferences.json"), """{"Pins":["api.example.test"]}""");
        var window = new MainWindow(directory, settings) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            var hosts = window.Hosts;
            object Row(string label) => hosts.Items.Cast<object>().Single(row => row.ToString() == label);
            void Expand(string label)
            {
                var row = Row(label);
                hosts.ScrollIntoView(row);
                window.UpdateLayout();
                var container = (ListBoxItem)hosts.ItemContainerGenerator.ContainerFromItem(row);
                var button = Children<Button>(container).Single(b => b.Name == "branchToggle");
                CheckThat(button.IsVisible && button.IsEnabled, "доступен шеврон " + label);
                Click(button);
            }
            void Import(params string[] urls)
            {
                var rows = urls.Select(url => new { request = new { method = "GET", url }, response = new { status = 200 } });
                using var stream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new { log = new { entries = rows } }));
                window.ImportJournal(stream);
            }
            const string host = "https://api.example.test";
            var urls = new[] { host + "/api", host + "/api/items?q=1", host + "/api/items?q=2", host + "/api/items/42",
                host + "/api/items-extra", host + "/apiary", "https://other.example.test/api/items" };
            Import(urls);
            void HostAction(string label, string action)
            {
                var previous = hosts.SelectedItems.Cast<object>().ToArray();
                var row = Row(label);
                hosts.ScrollIntoView(row);
                window.UpdateLayout();
                var container = (ListBoxItem)hosts.ItemContainerGenerator.ContainerFromItem(row);
                var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                    { RoutedEvent = Mouse.PreviewMouseDownEvent };
                container.RaiseEvent(down);
                container.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                    { RoutedEvent = Mouse.PreviewMouseUpEvent });
                var menu = container.ContextMenu;
                CheckThat(down.Handled && menu?.IsOpen == true && menu.PlacementTarget == container
                    && hosts.SelectedItems.Cast<object>().SequenceEqual(previous), "ПКМ открывает меню хоста и сохраняет галочки");
                InvokeMenu(menu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, action)));
                menu.IsOpen = false;
            }
            hosts.SelectedItems.Add(Row("api.example.test"));
            window.UpdateLayout();
            var other = (ListBoxItem)hosts.ItemContainerGenerator.ContainerFromItem(Row("other.example.test"));
            Click(Children<Button>(other).Single(b => b.Name == "pinHost"));
            CheckThat(hosts.SelectedItems.Count == 1 && hosts.SelectedItems.Contains(Row("api.example.test")), "закрепление кнопкой сохраняет выбор");
            HostAction("other.example.test", "Добавить в список включения");
            HostAction("other.example.test", "Добавить в список исключения");
            using (var stored = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "journal-preferences.json"))))
            {
                CheckThat(stored.RootElement.GetProperty("Include").GetArrayLength() == 0 &&
                    stored.RootElement.GetProperty("Exclude")[0].GetString() == "other.example.test", "перенос хоста между списками");
            }
            HostAction("other.example.test", "Открепить хост");
            HostAction("api.example.test", "Включить расшифровку HTTPS");
            HostAction("api.example.test", "Выключить расшифровку HTTPS");
            hosts.SelectedItems.Add(Row("Все хосты"));
            Expand("api.example.test");
            Expand("/api");
            hosts.SelectedItems.Add(Row("/api"));
            ExpectVisible(window, urls[..5]);
            hosts.SelectedItems.Add(Row("/items"));
            ExpectVisible(window, urls[1..4]);
            Expand("/items");
            CheckThat(Row("/42") != null, "вложенный ресурс в дереве");
            Import(host + "/api/items/43");
            CheckThat(Row("/43") != null && hosts.SelectedItems.Contains(Row("/items")), "новый путь в раскрытой ветке с сохранением выбора");
            Expand("api.example.test");
            CheckThat(!hosts.Items.Cast<object>().Any(row => row.ToString() == "/items") &&
                window.HostChips.Items.Cast<object>().Single().ToString() == "api.example.test/api/items", "метка сохраняет путь свёрнутого дерева");
            Expand("api.example.test");
            CheckThat(hosts.SelectedItems.Contains(Row("/items")), "выбранная ветка после раскрытия хоста");
            Click(Children<Button>(window.HostChips).Single());
            CheckThat(window.Journal.Items.Count == 8 && hosts.SelectedItems.Contains(Row("Все хосты")), "снятие последней метки пути показывает все хосты");
            Console.WriteLine("PASS WPF: раскрытие закреплённых хостов, границы путей, параметры и новые ветки.");
        }
        finally { window.Close(); await WaitUntil(() => !window.IsLoaded); }
    }

    private static async Task CheckUrlSearch(string directory, IUserProxySettings settings)
    {
        var window = new MainWindow(directory, settings) { Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            var entries = Enumerable.Range(0, 2000).Select(n => new
            {
                request = new { method = "GET", url = $"https://example.test/items/{n:D4}" },
                response = new { status = 200 }
            });
            using var har = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new { log = new { entries } }));
            window.ImportJournal(har);
            window.Journal.MaxWidth = 320;
            window.UpdateLayout();
            CheckScrollBarSize(window.Journal, Orientation.Horizontal);
            CheckScrollBarSize(window.Journal, Orientation.Vertical);
            window.Journal.ClearValue(FrameworkElement.MaxWidthProperty);
            int resets = 0;
            ((INotifyCollectionChanged)window.Journal.ItemsSource).CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Reset) resets++;
            };
            const string query = "ITEMS/1234";
            var elapsed = Stopwatch.StartNew();
            foreach (var c in query) window.Search.AppendText(c.ToString());
            for (int n = 0; n < 2; n++) window.Search.Text = window.Search.Text[..^1];
            elapsed.Stop();
            await WaitUntil(() => window.Journal.Items.Count == 100);
            CheckThat(window.Journal.Items.Cast<Exchange>().All(x => x.Request.Url.Contains("/items/12")),
                "после ввода и удаления применяется последний текст без учёта регистра");
            Console.WriteLine($"WPF URL search: 2000 rows, 12 edits, synchronous handlers {elapsed.Elapsed.TotalMilliseconds:F1} ms, view resets {resets}");
            CheckThat(resets == 1, "один пересчёт журнала на серию правок");
            window.Search.Text = "missing";
            CheckThat(window.ClearJournalFiltersButton.IsEnabled,"очистка доступна во время ввода");
            Click(window.ClearJournalFiltersButton);
            CheckThat(window.Search.Text == "" && window.Journal.Items.Count == 2000 && !window.ClearJournalFiltersButton.IsEnabled,
                "сброс с панели показывает все записи и очищает ожидающий поиск");
            window.Search.Text = "items/1999";
            await WaitUntil(() => window.Journal.Items.Count == 1);
            CheckThat(window.ClearUrlSearch.IsVisible, "кнопка очистки видна при введённом URL");
            Click(window.ClearUrlSearch);
            CheckThat(window.Search.Text == "" && window.Journal.Items.Count == 2000 && !window.ClearUrlSearch.IsVisible,
                "кнопка мгновенно очищает строку поиска и скрывается");
            Console.WriteLine("PASS WPF URL search: typing, backspace and clearing");
            void SubmitSearch(string value)
            {
                window.Search.Text = value;
                window.Search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window),
                    Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            }
            for (int n = 0; n < 16; n++) SubmitSearch($"items/{n:D4}");
            SubmitSearch("ITEMS/0001");
            Click(window.UrlSearchHistory);
            var history = window.UrlSearchHistory.ContextMenu;
            var queries = history.Items.OfType<MenuItem>().ToArray();
            CheckThat(queries.Length == 15 && Equals(queries[0].Header, "ITEMS/0001") &&
                Equals(queries[1].Header, "items/0015") && Equals(queries[^1].Header, "items/0002"),
                "в истории 15 уникальных поисков без учёта регистра, последние вверху");
            InvokeMenu(queries[1]);
            history.IsOpen = false;
            CheckThat(window.Search.Text == "items/0015" && window.Journal.Items.Count == 1 &&
                ((Exchange)window.Journal.Items[0]).Request.Url.EndsWith("/items/0015"),
                "выбор истории мгновенно применяет поиск");
            Click(window.ClearUrlSearch);

            var scroll = Children<ScrollViewer>(window.Journal).First();
            window.UpdateLayout();
            scroll.ScrollToVerticalOffset(50);
            await WaitUntil(() => (int)scroll.VerticalOffset == 50);
            var top = window.Journal.Items[50];
            var selected = window.Journal.Items[52];
            window.Journal.SelectedItem = selected;
            void AddTraffic()
            {
                var batch = Enumerable.Range(0, 24).Select(i => new {
                    request = new { method = "GET", url = $"https://example.test/new/{i}" }, response = new { status = 200 } });
                using var stream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new { log = new { entries = batch } }));
                window.ImportJournal(stream);
            }
            AddTraffic();
            await WaitUntil(() => window.Journal.Items[(int)scroll.VerticalOffset] == top);
            CheckThat(window.Journal.SelectedItem == selected, "новые строки сохраняют выделение и положение журнала");
            window.JournalAutoScroll.IsChecked = true;
            window.JournalAutoScroll.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            await WaitUntil(() => scroll.VerticalOffset == 0);
            scroll.ScrollToVerticalOffset(50);
            await WaitUntil(() => (int)scroll.VerticalOffset == 50);
            AddTraffic();
            await WaitUntil(() => scroll.VerticalOffset == 0);
            CheckThat(window.Journal.SelectedItem == selected, "автопрокрутка показывает новый запрос и сохраняет детали выбранного");
            var reopened = OpenSavedSettings(directory, "saved-search", settings, "journal-preferences.json");
            try
            {
                CheckThat(reopened.JournalAutoScroll.IsChecked == true, "режим автопрокрутки сохранён");
                Click(reopened.UrlSearchHistory);
                var reopenedHistory = reopened.UrlSearchHistory.ContextMenu;
                CheckThat(reopenedHistory.Items.Count == 15 && Equals(((MenuItem)reopenedHistory.Items[0]).Header, "items/0015"),
                    "история поиска сохраняется между запусками");
                reopenedHistory.IsOpen = false;
            }
            finally { reopened.Close(); await WaitUntil(() => !reopened.IsLoaded); }
            Console.WriteLine("PASS WPF URL search: history limit, deduplication, selection and persistence");
            Console.WriteLine("PASS WPF: положение журнала при поступлении запросов и переключение автопрокрутки.");
        }
        finally { window.Close(); await WaitUntil(() => !window.IsLoaded); }
    }

    private static async Task CheckJournalNavigation(MainWindow window, string data, int proxyPort,
        int serverPort, IUserProxySettings settings)
    {
        ClearTestJournal(window);
        Click(window.StartButton);
        using var client = new HttpClient(new HttpClientHandler { Proxy = new WebProxy("127.0.0.1", proxyPort), UseProxy = true });
        string alpha = $"http://127.0.0.1:{serverPort}/host-alpha";
        string beta = $"http://localhost:{serverPort}/host-beta";
        using (var a = await client.GetAsync(alpha)) a.EnsureSuccessStatusCode();
        using (var b = await client.PostAsync(beta, new StringContent("fixture"))) b.EnsureSuccessStatusCode();
        await WaitUntil(() => window.Journal.Items.Count == 2);
        var hosts = window.Hosts;
        CheckThat(hosts.SelectionMode == SelectionMode.Multiple, "несколько хостов без клавиш-модификаторов");
        foreach (var name in new[] { "127.0.0.1", "localhost" })
            hosts.SelectedItems.Add(hosts.Items.Cast<object>().Single(h => h.ToString() == name));
        var selected = new[] { "127.0.0.1", "localhost" }.ToHashSet();
        bool SelectionPreserved() => selected.SetEquals(hosts.SelectedItems.Cast<object>().Select(x => x.ToString() ?? ""));
        CheckThat(SelectionPreserved(), "выбор двух конкретных хостов");
        window.Search.Text = "host-beta";
        await WaitUntil(() => window.Journal.Items.Count == 1);
        Click(window.ClearUrlSearch);
        CheckThat(window.Journal.Items.Count == 2 && SelectionPreserved(), "очистка поиска по URL сохраняет выбор хостов");
        using (var sample = await client.GetAsync(TraceSession.SampleUrl)) sample.EnsureSuccessStatusCode();
        const string missingUrl = "http://tracedesk.test/missing";
        using (var missing = await client.GetAsync(missingUrl))
            CheckThat(missing.StatusCode == HttpStatusCode.NotFound, "локальный проверочный ответ 404");
        await WaitUntil(() => hosts.Items.Cast<object>().Any(x => x.ToString() == "tracedesk.test"));
        CheckThat(SelectionPreserved(), "выбор хостов после появления нового хоста");
        ExpectVisible(window, alpha, beta);

        window.NavigationWidth.Width = new GridLength(243);
        window.UpdateLayout();
        window.HostGrip.RaiseEvent(new DragCompletedEventArgs(53, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
        Click(window.CollapseHostsButton);
        window.UpdateLayout();
        CheckThat(!window.HostSidebar.IsVisible && window.HostRail.IsVisible && !window.HostGrip.IsVisible &&
                  window.NavigationWidth.ActualWidth < 100 && SelectionPreserved(), "свёрнутая панель с сохранённым выбором");
        ExpectVisible(window, alpha, beta);
        CheckThat(File.Exists(Path.Combine(data, "hosts-layout.txt")), "сохранение состояния панели на диск");
        var reopened = OpenSavedSettings(data, "saved-host-layout", settings, "hosts-layout.txt");
        try
        {
            reopened.UpdateLayout();
            CheckThat(reopened.HostRail.IsVisible && !reopened.HostGrip.IsVisible, "при следующем открытии панель свёрнута");
            Click(reopened.ExpandHostsButton);
            reopened.UpdateLayout();
            CheckThat(reopened.HostSidebar.IsVisible && reopened.HostGrip.IsVisible &&
                      Math.Abs(reopened.NavigationWidth.ActualWidth - 243) < 1, "восстановление ширины при следующем открытии");
        }
        finally { reopened.Close(); await WaitUntil(() => !reopened.IsLoaded); }
        Click(window.ExpandHostsButton);
        window.UpdateLayout();
        CheckThat(SelectionPreserved() && Math.Abs(window.NavigationWidth.ActualWidth - 243) < 1,
            "разворачивание сохраняет ширину и оба выбранных хоста");

        void EditRules(Action<Window> edit) => InModal("Фильтры журнала", () => Click(window.JournalFiltersButton), edit);
        EditRules(dialog =>
        {
            var value = FilterControls<TextBox>(dialog, "Value").Single();
            var enabled = FilterControls<CheckBox>(dialog, "Enabled").Single();
            CheckThat(!enabled.IsEnabled && enabled.IsChecked == false, "пустая строка при открытии выключена");
            value.Text = "/host-";
            CheckThat(enabled.IsEnabled && enabled.IsChecked == true, "заполненное условие включается");
            value.Text = "   ";
            CheckThat(!enabled.IsEnabled && enabled.IsChecked == false, "пробелы не включают условие");
            Click(FindButton(dialog, "Применить"));
        });
        CheckThat(Equals(window.JournalFiltersButton.Content, "Фильтры…"), "пустая группа не увеличивает счётчик");
        ExpectVisible(window, alpha, beta);
        EditRules(dialog =>
        {
            Click(FindButton(dialog, "Добавить условие"));
            SetCondition(dialog, 0, "Путь", "содержит", "/host-");
            SetCondition(dialog, 1, "Метод", "равно", "GET");
            SetFilterMode(dialog, "Все условия");
            Click(FindButton(dialog, "Применить"));
        });
        ExpectVisible(window, alpha);
        EditRules(dialog =>
        {
            SetFilterMode(dialog, "Любое условие");
            Click(FindButton(dialog, "Отмена"));
        });
        ExpectVisible(window, alpha);
        EditRules(dialog =>
        {
            SetFilterMode(dialog, "Любое условие");
            Click(FindButton(dialog, "Применить"));
        });
        ExpectVisible(window, alpha, beta);
        // Only remove the sidebar restriction; keep both OR conditions in the filter dialog.
        hosts.SelectedItems.Add(hosts.Items.Cast<object>().Single(x => x.ToString() == "Все хосты"));
        ExpectVisible(window, alpha, beta, TraceSession.SampleUrl, missingUrl);
        EditRules(dialog =>
        {
            FilterControls<ComboBox>(dialog,"QuickStatus").Single().SelectedItem = "4xx";
            FilterControls<ComboBox>(dialog,"QuickMethod").Single().SelectedItem = "POST";
            Click(FindButton(dialog,"Отмена"));
        });
        ExpectVisible(window, alpha, beta, TraceSession.SampleUrl, missingUrl);
        CheckThat(Equals(window.JournalFiltersButton.Content,"Фильтры · 2"),"отмена быстрых фильтров");
        EditRules(dialog =>
        {
            FilterControls<ComboBox>(dialog,"QuickStatus").Single().SelectedItem = "4xx";
            Click(FindButton(dialog,"Применить"));
        });
        ExpectVisible(window, missingUrl);
        CheckThat(Equals(window.JournalFiltersButton.Content,"Фильтры · 3"),"быстрый статус и два условия");
        window.UpdateLayout();
        var maxWidth = window.FilterTagStrip.MaxWidth;
        window.FilterTagStrip.MaxWidth = 90;
        window.UpdateLayout();
        var bar = Children<ScrollBar>(window.FilterTagStrip).Single(b => b.Orientation == Orientation.Horizontal);
        CheckThat(bar.IsVisible && bar.ActualHeight <= 7 && window.FilterTagStrip.ScrollableWidth > 0,
            $"тонкая горизонтальная прокрутка: {bar.Visibility}, высота {bar.ActualHeight}, переполнение {window.FilterTagStrip.ScrollableWidth}");
        window.FilterTagStrip.ScrollToRightEnd();
        window.UpdateLayout();
        CheckThat(window.FilterTagStrip.HorizontalOffset > 0, "последние теги доступны при прокрутке");
        window.FilterTagStrip.MaxWidth = maxWidth;
        window.FilterTagStrip.ScrollToLeftEnd();
        window.UpdateLayout();
        var idle = Children<Border>(window.FilterTags).First(b => b.Name == "chip" && !b.IsMouseOver && !b.IsKeyboardFocusWithin);
        var idleLabel = Children<TextBlock>(idle).Single(t => t.Name == "label");
        CheckThat(!Children<StackPanel>(idle).Single(p => p.Name == "actions").IsVisible &&
            idle.ActualWidth <= idleLabel.DesiredSize.Width + 13, "ширина тега определяется текстом без места под кнопки");
        Button TagButton(string label, string action)
        {
            window.UpdateLayout();
            var text = Children<TextBlock>(window.FilterTags).Single(t => t.Text == label);
            var presenter = (ContentPresenter)window.FilterTags.ItemContainerGenerator.ContainerFromItem(text.DataContext);
            Children<Border>(presenter).Single(b => b.Name == "chip").Focus();
            window.UpdateLayout();
            var button = Children<Button>(presenter).Single(b => Equals(b.ToolTip, action));
            CheckThat(button.IsVisible, "действие показано поверх тега при фокусе");
            return button;
        }
        Click(TagButton("4xx", "Выключить фильтр"));
        ExpectVisible(window, alpha, beta, TraceSession.SampleUrl, missingUrl);
        CheckThat(Equals(window.JournalFiltersButton.Content,"Фильтры · 2"), "выключенный тег не считается активным");
        Click(TagButton("4xx", "Включить фильтр"));
        ExpectVisible(window, missingUrl);
        Click(TagButton("Метод равно GET", "Выключить фильтр"));
        ExpectVisible(window);
        Click(TagButton("Метод равно GET", "Включить фильтр"));
        ExpectVisible(window, missingUrl);
        EditRules(dialog =>
        {
            var status = FilterControls<ComboBox>(dialog,"QuickStatus").Single();
            CheckThat(Equals(status.SelectedItem,"4xx"),"сохранённый быстрый статус");
            status.SelectedIndex = 0;
            FilterControls<ComboBox>(dialog,"QuickMethod").Single().SelectedItem = "POST";
            Click(FindButton(dialog,"Применить"));
        });
        ExpectVisible(window, beta);
        Click(TagButton("POST", "Удалить фильтр"));
        ExpectVisible(window, alpha, beta, TraceSession.SampleUrl, missingUrl);
        EditRules(dialog =>
        {
            FilterControls<ComboBox>(dialog,"QuickMethod").Single().SelectedItem = "POST";
            Click(FindButton(dialog,"Применить"));
        });
        window.Search.Text = "host-alpha";
        await WaitUntil(() => window.Journal.Items.Count == 0);
        ExpectVisible(window);
        var reset = FindButton(window, "Сбросить фильтры");
        CheckThat(reset.IsVisible, "сброс доступен при пустой выборке");
        Click(reset);
        ExpectVisible(window, alpha, beta, TraceSession.SampleUrl, missingUrl);
        CheckThat(window.Search.Text.Length == 0 && Equals(window.JournalFiltersButton.Content,"Фильтры…") && hosts.SelectedItems.Count == 1 &&
                  hosts.SelectedItems[0]?.ToString() == "Все хосты", "сброс быстрых фильтров и выбора хостов");
        EditRules(dialog =>
        {
            var inputs = FilterControls<TextBox>(dialog, "Value");
            CheckThat(inputs.Length == 1 && inputs[0].Text.Length == 0, "сброс условий в диалоге");
            CheckThat(FilterControls<ComboBox>(dialog,"QuickMethod").Single().SelectedIndex == 0 &&
                FilterControls<ComboBox>(dialog,"QuickStatus").Single().SelectedIndex == 0, "сброс быстрых фильтров в диалоге");
            SetCondition(dialog, 0, "URL", "не содержит", "missing");
            Click(FindButton(dialog, "Добавить условие"));
            SetCondition(dialog, 1, "Хост", "не равно", "localhost");
            Click(FindButton(dialog, "Применить"));
        });
        ExpectVisible(window, alpha, TraceSession.SampleUrl);
        EditRules(dialog =>
        {
            var remove = Children<Button>(dialog).Where(b => Equals(b.Content, "Удалить")).ToArray();
            Click(remove[1]);
            SetCondition(dialog, 0, "Статус", "равно", "404");
            Click(FindButton(dialog, "Применить"));
        });
        ExpectVisible(window, missingUrl);
        EditRules(dialog => Click(FindButton(dialog,"Сбросить")));
        ExpectVisible(window, alpha, beta, TraceSession.SampleUrl, missingUrl);
        CheckThat(Equals(window.JournalFiltersButton.Content,"Фильтры…"),"сброс из диалога");
        EditRules(dialog =>
        {
            SetCondition(dialog,0,"Тело ответа","содержит","host-alpha");
            FilterControls<TextBox>(dialog,"Name")[0].Text="Ответ от alpha";
            Click(FindButton(dialog,"Добавить группу"));
            SetCondition(dialog,1,"Заголовки запроса","содержит","never-present");
            FilterControls<CheckBox>(dialog,"Enabled")[1].IsChecked=false;
            Click(FindButton(dialog,"Применить"));
        });
        ExpectVisible(window,alpha);
        var persisted = OpenSavedSettings(data, "saved-filters", settings, "journal-preferences.json");
        try
        {
            InModal("Фильтры журнала",()=>Click(persisted.JournalFiltersButton),dialog=>{
                CheckThat(FilterControls<TextBox>(dialog,"Name")[0].Text=="Ответ от alpha" &&
                    FilterControls<CheckBox>(dialog,"Enabled")[1].IsChecked==false,"имя, группы и выключенное условие после перезапуска");
                Click(FindButton(dialog,"Отмена"));
            });
        }finally{persisted.Close();await WaitUntil(()=>!persisted.IsLoaded);}
        ContextMenu OpenQuickSets()
        {
            Click(window.FilterSetsButton);
            var menu = window.FilterSetsButton.ContextMenu;
            CheckThat(menu.IsOpen && menu.PlacementTarget == window.FilterSetsButton, "список открыт под шевроном");
            return menu;
        }
        var emptySets = OpenQuickSets();
        CheckThat(emptySets.Items.Count == 1 && emptySets.Items[0] is MenuItem { Header: "Без набора", IsEnabled: true }, "снятие фильтров доступно без сохранённых наборов");
        emptySets.IsOpen = false;
        void SaveSet(Window dialog, string name) =>
            InModal("Название набора фильтров", () => Click(FindButton(dialog, "Сохранить как…")), prompt =>
            {
                Children<TextBox>(prompt).Single().Text = name;
                Click(FindButton(prompt, "Сохранить"));
            });
        EditRules(dialog =>
        {
            SaveSet(dialog, "Ответ alpha");
            FilterControls<CheckBox>(dialog, "Enabled")[0].IsChecked = false;
            FilterControls<ComboBox>(dialog, "QuickMethod").Single().SelectedItem = "POST";
            SaveSet(dialog, "Только POST");
            Click(FindButton(dialog, "Отмена"));
        });
        ExpectVisible(window, alpha);
        EditRules(dialog =>
        {
            var picker = FilterControls<ComboBox>(dialog, "Preset").Single();
            CheckThat(Equals(picker.SelectedItem, "Ответ alpha") && picker.Items.Count == 2, "два независимых сохранённых набора");
            picker.SelectedItem = "Только POST";
            Click(FindButton(dialog, "Применить"));
        });
        ExpectVisible(window, beta);
        foreach (var (prior, next, row) in new[] { ("Только POST", "Ответ alpha", alpha), ("Ответ alpha", "Только POST", beta) })
        {
            var quick = OpenQuickSets();
            var items = quick.Items.OfType<MenuItem>().ToArray();
            CheckThat(items.Length == 3 && Equals(items.Single(i => i.IsChecked).Header, prior), "шеврон показывает применённый набор");
            InvokeMenu(items.Single(i => Equals(i.Header, next)));
            quick.IsOpen = false;
            ExpectVisible(window, row);
            CheckThat(window.FilterTags.Items.Count > 0, "теги видны после быстрого выбора набора");
        }
        window.Search.Text = "host-alpha";
        await WaitUntil(() => window.Journal.Items.Count == 0);
        var clearSet = OpenQuickSets();
        InvokeMenu((MenuItem)clearSet.Items[0]);
        clearSet.IsOpen = false;
        ExpectVisible(window, alpha);
        CheckThat(window.Search.Text == "host-alpha" && window.FilterTags.Items.Count == 0, "Без набора снимает только условия набора");
        var chooseAgain = OpenQuickSets();
        CheckThat(((MenuItem)chooseAgain.Items[0]).IsChecked, "Без набора отмечен после снятия фильтров");
        InvokeMenu(chooseAgain.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Только POST")));
        chooseAgain.IsOpen = false;
        Click(window.ClearUrlSearch);
        ExpectVisible(window, beta);
        var reloaded = OpenSavedSettings(data, "saved-presets", settings, "journal-preferences.json");
        try
        {
            InModal("Фильтры журнала", () => Click(reloaded.JournalFiltersButton), dialog =>
            {
                var picker = FilterControls<ComboBox>(dialog, "Preset").Single();
                CheckThat(Equals(picker.SelectedItem, "Только POST"), "выбранный набор после перезапуска");
                picker.SelectedItem = "Ответ alpha";
                CheckThat(FilterControls<ComboBox>(dialog, "QuickMethod").Single().SelectedIndex == 0 &&
                    FilterControls<CheckBox>(dialog, "Enabled")[0].IsChecked == true &&
                    FilterControls<CheckBox>(dialog, "Enabled")[1].IsChecked == false &&
                    FilterControls<TextBox>(dialog, "Name")[0].Text == "Ответ от alpha",
                    "восстановление метода, групп, имени и состояния условий");
                Click(FindButton(dialog, "Отмена"));
            });
        }
        finally { reloaded.Close(); await WaitUntil(() => !reloaded.IsLoaded); }
        EditRules(dialog =>
        {
            InModal("Список наборов", () => Click(FindButton(dialog, "Список наборов")), manager =>
            {
                var list = Children<ListBox>(manager).Single();
                list.SelectedItem = "Только POST";
                InModal("Изменить набор", () => Click(FindButton(manager, "Изменить")), editor =>
                {
                    var name = (TextBox)Children<Label>(editor).Single(l => Equals(l.Content, "Название набора")).Target;
                    name.Text = "Только GET";
                    FilterControls<ComboBox>(editor, "QuickMethod").Single().SelectedItem = "GET";
                    Click(FindButton(editor, "Сохранить"));
                });
                CheckThat(Equals(list.SelectedItem, "Только GET") && !list.Items.Contains("Только POST"), "переименование сохранённого набора");
                Click(FindButton(manager, "Выбрать"));
            });
            CheckThat(Equals(FilterControls<ComboBox>(dialog, "QuickMethod").Single().SelectedItem, "GET"), "из списка загружена изменённая версия");
            Click(FindButton(dialog, "Отмена"));
        });
        Console.WriteLine("PASS WPF: два именованных набора, выбор, отмена и восстановление после перезапуска.");
        EditRules(dialog=>Click(FindButton(dialog,"Сбросить")));
        var legacyData = Directory.CreateDirectory(Path.Combine(data, "legacy-empty-filter")).FullName;
        File.WriteAllText(Path.Combine(legacyData, "journal-preferences.json"), """
            {"Method":"Все методы","Status":0,"Groups":[{"Name":"Группа 1","RequireAll":false,"Conditions":[{"Field":"URL","Operator":"равно","Value":" ","Enabled":true}]}]}
            """);
        var legacy = new MainWindow(legacyData, settings) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        legacy.Show();
        try
        {
            using var har = new MemoryStream("""{"log":{"entries":[{"request":{"method":"GET","url":"http://fixture.test/items"},"response":{"status":200}}]}}"""u8.ToArray());
            legacy.ImportJournal(har);
            CheckThat(Equals(legacy.JournalFiltersButton.Content, "Фильтры…") && legacy.Journal.Items.Count == 1,
                "пустые условия из сохранённых настроек не считаются и не скрывают строки");
            const string create = "https://fixture.test/api/%63reate";
            const string confirm = "https://fixture.test/api/c%6Fnfirm";
            const string query = "https://fixture.test/api/status?next=create";
            var imported = new[] { create, confirm, query }.Select(url => new
            {
                request = new { method = "POST", url },
                response = new { status = 200 }
            });
            using var encoded = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new { log = new { entries = imported } }));
            legacy.ImportJournal(encoded);
            void EditUrlFilter(Action<Window> edit) => InModal("Фильтры журнала", () => Click(legacy.JournalFiltersButton), edit);
            EditUrlFilter(dialog =>
            {
                SetFilterMode(dialog, "Любое условие");
                SetCondition(dialog, 0, "URL", "содержит", "CREATE");
                Click(FindButton(dialog, "Добавить условие"));
                SetCondition(dialog, 1, "URL", "содержит", "confirm");
                SaveSet(dialog, "Create + Confirm");
                Click(FindButton(dialog, "Применить"));
            });
            ExpectVisible(legacy, create, confirm, query);
            EditUrlFilter(dialog =>
            {
                SetCondition(dialog, 0, "Путь", "содержит", "create");
                SetCondition(dialog, 1, "Путь", "содержит", "confirm");
                Click(FindButton(dialog, "Применить"));
            });
            ExpectVisible(legacy, create, confirm);
            EditUrlFilter(dialog =>
            {
                var picker = FilterControls<ComboBox>(dialog, "Preset").Single();
                picker.SelectedItem = "Create + Confirm";
                Click(FindButton(dialog, "Применить"));
            });
            ExpectVisible(legacy, create, confirm, query);
            legacy.Search.Text = "fixture.test/api/create";
            await WaitUntil(() => legacy.Journal.Items.Count == 1);
            ExpectVisible(legacy, create);
            Console.WriteLine("PASS WPF: URL filters and search match encoded and normalized URLs, including saved presets.");
        }
        finally { legacy.Close(); await WaitUntil(() => !legacy.IsLoaded); }
        Click(window.StopButton);
        await WaitUntil(() => window.StartButton.IsEnabled);
        Console.WriteLine("PASS WPF: выбор нескольких хостов, сворачивание и восстановление ширины, условия И/ИЛИ, исключения, быстрые фильтры, отмена и сброс.");
    }

    private static T[] FilterControls<T>(Window dialog, string suffix) where T : FrameworkElement
    {
        dialog.UpdateLayout();
        return Children<T>(dialog).Where(control =>
            AutomationProperties.GetAutomationId(control) == "JournalFilter" + suffix).ToArray();
    }

    private static void SetFilterMode(Window dialog, string mode) =>
        FilterControls<ComboBox>(dialog, "Mode").Single().SelectedItem = mode;

    private static void SetCondition(Window dialog, int index, string field, string op, string value)
    {
        FilterControls<ComboBox>(dialog, "Field")[index].SelectedItem = field;
        FilterControls<ComboBox>(dialog, "Operator")[index].SelectedItem = op;
        FilterControls<TextBox>(dialog, "Value")[index].Text = value;
    }

    private static void ExpectVisible(MainWindow window, params string[] expected)
    {
        window.UpdateLayout();
        var actual = window.Journal.Items.Cast<Exchange>().Select(item => item.Request.Url).Order().ToArray();
        CheckThat(actual.SequenceEqual(expected.Order()), $"строки после фильтра: ожидаются [{string.Join(", ", expected)}], показаны [{string.Join(", ", actual)}]");
    }
}
