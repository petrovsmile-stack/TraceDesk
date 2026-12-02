using System.IO;
using System.Text;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Documents;
using System.Windows.Input;
using System.Net.Sockets;
using System.Windows.Media.Imaging;
using ICSharpCode.AvalonEdit.Search;
using TraceDesk.Core;
using TraceDesk.Desktop;

internal static partial class Program
{
    private static async Task CheckMapBodyTools(MainWindow window, MenuItem open, string file, string saved)
    {
        var app = System.Windows.Application.Current;
        var editor = OpenMapEditor(window, () => InvokeMenu(open));
        try
        {
            var body = Children<JsonTextView>(editor).Single();
            body.Text = """{"items":[{"id":19},{"id":25}]}""";
            Click(FindButton(editor, "Форматировать JSON"));
            await WaitUntil(() => body.Folds!.AllFoldings.Count() >= 4);
            var fold = body.Folds!.AllFoldings.First();
            fold.IsFolded = true;
            CheckThat(fold.IsFolded, "сворачивание JSON в локальной подмене");
            fold.IsFolded = false;
            ApplicationCommands.Find.Execute(null, body.TextArea);
            editor.UpdateLayout();
            var search = Children<SearchPanel>(editor).Single(p => !p.IsClosed);
            search.UseRegex = true;
            search.SearchPattern = "id";
            var buttons = Children<Button>(search).ToArray();
            foreach (var (command, glyph) in new[] { (SearchCommands.FindPrevious, IconKind.ArrowUp),
                         (SearchCommands.FindNext, IconKind.ArrowDown), (SearchCommands.CloseSearchPanel, IconKind.Close) })
                CheckThat(Children<IconGlyph>(buttons.Single(b => b.Command == command)).Any(i => i.IsVisible && i.Kind == glyph),
                    "значок поиска в редакторе подмены: " + glyph);
            search.Close();
            var draft = body.Text;
            var transform = app.Dispatcher.InvokeAsync(async () =>
            {
                var tool = app.Windows.OfType<JsonTransformWindow>().Single();
                try
                {
                    await WaitUntil(() => tool.CopyResult.IsEnabled);
                    tool.Expression.Text = "items[1].id";
                    await WaitUntil(() => tool.ApplyResult.IsEnabled && tool.Preview.Text == "25");
                    Click(tool.ApplyResult);
                }
                finally { if (tool.IsLoaded) tool.Close(); }
            }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Click(FindButton(editor, "Преобразовать JSON"));
            await transform.Task.Unwrap();
            CheckThat(body.Text == "25" && File.ReadAllText(file) == saved, "преобразован только текущий черновик подмены");
            CheckThat(body.Undo() && body.Text == draft, "отмена преобразования одной правкой");
            Click(FindButton(editor, "Отмена"));
        }
        finally { window.CloseWorkspace(editor); }
        CheckThat(File.ReadAllText(file) == saved, "отмена редактора сохраняет исходный файл");
        Console.WriteLine("PASS WPF: сворачивание, поиск и преобразование текущего тела локальной подмены.");
    }

    private static async Task CheckHttpPreview(string directory, int serverPort, IUserProxySettings settings)
    {
        Directory.CreateDirectory(directory);
        int port = AvailablePort();
        File.WriteAllText(Path.Combine(directory, "listener-port.txt"), port.ToString());
        var window = new MainWindow(directory, settings) { Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        static TabItem Page(TabControl tabs, string title) => tabs.Items.OfType<TabItem>().Single(t => Equals(t.Header, title));
        async Task<string> Capture(string path, string body = "")
        {
            string url = $"http://127.0.0.1:{serverPort}/{path}";
            using var client = new TcpClient();
            await client.ConnectAsync("127.0.0.1", port);
            var stream = client.GetStream();
            string message = $"{(body.Length > 0 ? "POST" : "GET")} {url} HTTP/1.0\r\nHost: 127.0.0.1:{serverPort}\r\nX-Test:\t original  \r\nContent-Length: {body.Length}\r\n\r\n{body}";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(message));
            using var reader = new StreamReader(stream, Encoding.Latin1);
            string reply = await reader.ReadToEndAsync();
            await WaitUntil(() => window.Journal.Items.Cast<Exchange>().Any(x => x.Request.Url == url));
            window.Journal.SelectedItem = window.Journal.Items.Cast<Exchange>().Single(x => x.Request.Url == url);
            window.UpdateLayout();
            return reply;
        }
        try
        {
            Click(window.StartButton);
            await WaitUntil(() => window.StopButton.IsEnabled);
            string payload = "{  \"n\" : 12  }" + new string(' ', 600) + string.Concat(Enumerable.Repeat("\r\n", 80));
            string reply = await Capture("raw-input", payload);
            TextBox OpenRaw(TabControl tabs)
            {
                var tab = Page(tabs, "Raw");
                tabs.SelectedItem = tab;
                window.UpdateLayout();
                return Children<TextBox>((DockPanel)tab.Content).Single();
            }
            var req = OpenRaw(window.RequestTabs);
            var res = OpenRaw(window.ResponseTabs);
            CheckThat(req.Text.StartsWith("POST http://") && req.Text.Contains("HTTP/1.0\r\n") &&
                req.Text.Contains("X-Test:\t original  \r\n") && req.Text.EndsWith(payload), "исходные запрос, пробелы и заголовок");
            CheckThat(res.Text == reply, "Raw ответа совпадает с полученным клиентом");
            CheckScrollBarSize(req, Orientation.Horizontal);
            CheckScrollBarSize(req, Orientation.Vertical);
            CheckScrollBarSize(res, Orientation.Horizontal);
            var wrap = window.InputBindings.OfType<KeyBinding>().Single(b => b.Key == Key.Z && b.Modifiers == ModifierKeys.Alt);
            ((RoutedCommand)wrap.Command).Execute(null, req);
            CheckThat(req.TextWrapping == System.Windows.TextWrapping.Wrap && res.TextWrapping == req.TextWrapping, "Alt+Z для обоих Raw");
            InModal("Горячие клавиши", () => InvokeMenu(window.ShortcutsMenu), dialog =>
            {
                var fields = Children<TextBox>(dialog).ToArray();
                fields[0].Text = fields[1].Text;
                Click(FindButton(dialog, "Сохранить сочетания"));
                CheckThat(wrap.Key == Key.Z, "конфликт сочетаний не применяется");
                fields[0].Text = "Alt+W";
                Click(FindButton(dialog, "Сохранить сочетания"));
                CheckThat(wrap.Key == Key.W && window.WrapMenu.InputGestureText == "Alt+W", "переназначение горячей клавиши и подпись в меню");
                dialog.Close();
            });
            window.ResponseTabs.SelectedItem = Page(window.ResponseTabs, "Тело");
            await Capture("preview-test.png");
            var imageTab = Page(window.ResponseTabs, "Изображение");
            CheckThat(imageTab.IsSelected, "открытие изображения из журнала");
            var image = Children<Image>((DockPanel)imageTab.Content).Single();
            await WaitUntil(() => image.Source is BitmapSource { PixelWidth: 1, PixelHeight: 1 });
            CheckThat(OpenRaw(window.ResponseTabs).Text.Contains("iVBOR"), "двоичное тело в Raw");
            window.ResponseTabs.SelectedItem = imageTab;
            await Capture("broken-image");
            await WaitUntil(() => Children<TextBlock>((DockPanel)imageTab.Content).Any(t => t.Text.Contains("Не удалось")));
            CheckThat(image.Source == null, "повреждённое изображение не показывает предыдущий кадр");
            await Capture("cached.jpg");
            CheckThat(imageTab.IsSelected && image.Source == null &&
                Children<TextBlock>((DockPanel)imageTab.Content).Any(t => t.Text.Contains("HTTP 304")), "ответ из кэша без тела");
        }
        finally { window.Close(); await WaitUntil(() => !window.IsLoaded); }
        var restored = new MainWindow(directory, settings) { Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
        restored.Show();
        try
        {
            var editor = (JsonTextView)Page(restored.RequestTabs, "Тело").Content;
            CheckThat(editor.WordWrap && restored.InputBindings.OfType<KeyBinding>().Any(b => b.Key == Key.W), "настройки клавиш и переноса после перезапуска");
        }
        finally { restored.Close(); await WaitUntil(() => !restored.IsLoaded); }
        Console.WriteLine("PASS WPF: live raw HTTP, PNG preview, damaged image, wrap and persistent shortcut settings.");
    }
    private static async Task CheckInspectorFeatures(string data, IUserProxySettings settings)
    {
        string directory = Path.Combine(data, "inspector");
        var window = new MainWindow(directory, settings) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        window.Show();
        const string har = """
        {"log":{"entries":[{"request":{"method":"GET","url":"wss://example.test/api/events"},"response":{"status":101},
          "_webSocketMessages":[{"opcode":1,"type":"send","time":1700000000,"data":"{}"},
          {"opcode":1,"type":"receive","time":1700000001,"data":"{\"name\":\"пример [}\\\"\",\"data\":[1,2]}"}]}]}}
        """;
        try
        {
            window.ImportJournal(new MemoryStream(Encoding.UTF8.GetBytes(har)));
            window.Journal.SelectedIndex = 0;
            window.UpdateLayout();
            var entry = (Exchange)window.Journal.SelectedItem;
            var tab = (TabItem)window.ResponseTabs.SelectedItem;
            CheckThat(window.Journal.Items.Count == 1 && Equals(tab.Header, "WebSocket"), "одна строка и вкладка соединения");
            var table = Children<DataGrid>(tab.Content as Grid ?? throw new Exception()).Single();
            CheckThat(table.Items.Count == 2, "оба сообщения в одном соединении");
            CheckThat(table.Columns.Select(c => c.Header).SequenceEqual(new string?[] { "Время", null, "Данные" }), "компактная колонка направления без заголовка");
            foreach (var (index, kind, label) in new[] { (0, IconKind.ArrowUp, "К серверу"), (1, IconKind.ArrowDown, "От сервера") })
            {
                var content = table.Columns[1].GetCellContent(table.Items[index]);
                var icon = Children<IconGlyph>(content).Single();
                var color = ((System.Windows.Media.SolidColorBrush)TextElement.GetForeground(icon)).Color;
                CheckThat(kind == IconKind.ArrowUp ? color.G > color.B && color.G > color.R : color.B > color.G && color.B > color.R,
                    "цвет стрелки " + label);
                CheckThat(icon.IsVisible && icon.Kind == kind && Children<Border>(content).Any(b => Equals(b.ToolTip, label)),
                    "стрелка и подсказка направления " + label);
            }
            table.SelectedIndex = 1;
            var preview = Children<JsonTextView>((Grid)tab.Content).Single();
            var ranges = preview.Folds!.AllFoldings.ToArray();
            CheckThat(ranges.Length == 2 && preview.Text.Contains("пример"), "JSON выбранного сообщения и диапазоны сворачивания");
            string text = preview.Text;
            ranges[1].IsFolded = true;
            CheckThat(ranges[1].IsFolded && preview.Text == text, "сворачивание сохраняет исходный текст");
            ranges[1].IsFolded = false;
            InModal("Правила алиасов", () => window.EditAliasRules(window, new()), dialog =>
            {
                Click(FindButton(dialog, "Добавить"));
                var rules = Children<DataGrid>(dialog).Single();
                var rule = (AliasRule)rules.Items[0];
                rule.Path = "/api/*";
                rule.Template = "{host} · {last-1}/{last}";
                Click(FindButton(dialog, "Сохранить"));
            });
            CheckThat(entry.Alias == "example.test · api/events", "автоалиас для существующей строки");
            var offsets = new AliasRule { Template = "{last-3}|{last-2}|{last-1}|{last}" };
            string? Alias(string path) => offsets.Generate(new Exchange { Request = new Packet { Url = "https://example.test" + path } });
            CheckThat(Alias("/a/b/c/d/?q=x") == "a|b|c|d" && Alias("/one") == "|||one" && Alias("/") == "|||/",
                "смещения сегментов, завершающий слеш, параметры, короткий и корневой пути");
            var restored = new MainWindow(directory, settings) { Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
            restored.Show();
            try { CheckThat(restored.ResolveAlias(entry) == entry.Alias, "сохранение правил алиасов"); }
            finally { restored.Close(); await WaitUntil(() => !restored.IsLoaded); }
            await CheckTreeHighlighting(window, directory);
            Console.WriteLine("PASS WPF: импорт диалога WebSocket, выбор сообщения, вложенное сворачивание JSON и правила автоалиасов.");
        }
        finally { window.Close(); await WaitUntil(() => !window.IsLoaded); }
    }

    private static async Task CheckTreeHighlighting(MainWindow window, string directory)
    {
        const string har = """
        {"log":{"entries":[{"request":{"method":"POST","url":"http://example.test/items","postData":{"text":"{\"name\":\"MOEX\"}"}},
        "response":{"status":200,"content":{"text":"[{\"price\":2.50,\"open\":true,\"closed\":false,\"missing\":null,\"empty\":{}},[]]"}}}]}}
        """;
        window.ImportJournal(new MemoryStream(Encoding.UTF8.GetBytes(har)));
        window.Journal.SelectedItem = window.Journal.Items.Cast<Exchange>().Single(x => x.Request.Method == "POST");
        var title = window.ExchangeTitle;
        title.SelectAll();
        CheckThat(title.IsReadOnly && title.SelectedText.Contains("http://example.test/items") &&
            ApplicationCommands.Copy.CanExecute(null, title), "копирование строки запроса");
        foreach (var tabs in new[] { window.RequestTabs, window.ResponseTabs })
        {
            var headers = tabs.Items.OfType<TabItem>().Single(t => Equals(t.Header, "Заголовки"));
            tabs.SelectedItem = headers;
            window.UpdateLayout();
            var headerEditor = (ICSharpCode.AvalonEdit.TextEditor)headers.Content;
            CheckThat(!Children<Button>(headerEditor).Any(button => Equals(button.Content, "Найти")),
                "у заголовков нет отдельной панели с кнопкой поиска");
            ApplicationCommands.Find.Execute(null, headerEditor.TextArea);
            window.UpdateLayout();
            var headerFind = Children<SearchPanel>(headerEditor).Single(p => !p.IsClosed);
            var headerTerm = Children<TextBox>(headerFind).Single(t => t.IsVisible);
            var searchFrame = Children<Border>(headerFind).First();
            double inputWidth = headerTerm.ActualWidth, toolbarWidth = searchFrame.ActualWidth;
            headerFind.SearchPattern = "очень длинная строка поиска, которой нет в заголовках";
            var headerStatus = Children<TextBlock>(headerFind).Single(b => AutomationProperties.GetAutomationId(b) == "BodySearchStatus");
            await WaitUntil(() => headerStatus.Text == "Нет совпадений");
            window.UpdateLayout();
            CheckThat(headerTerm.ActualWidth == inputWidth && searchFrame.ActualWidth == toolbarWidth,
                "ширина поиска не меняется при вводе строки и появлении статуса");
            SearchCommands.CloseSearchPanel.Execute(null, headerEditor.TextArea);
            await WaitUntil(() => headerFind.IsClosed);

            var bodyTab = tabs.Items.OfType<TabItem>().Single(t => Equals(t.Header, "Тело"));
            tabs.SelectedItem = bodyTab;
            window.UpdateLayout();
            var editor = (JsonTextView)bodyTab.Content;
            ApplicationCommands.Find.Execute(null, editor.TextArea);
            window.UpdateLayout();
            var find = Children<SearchPanel>(window).Single(p => !p.IsClosed);
            var term = Children<TextBox>(find).First(t => t.IsVisible);
            find.SearchPattern = "купить";
            window.UpdateLayout();
            var caret = term.GetRectFromCharacterIndex(1);
            CheckThat(term.Padding.Top == 0 && !caret.IsEmpty && caret.Bottom <= term.ActualHeight,
                "текст поля поиска полностью помещается по высоте");
            var buttons = Children<Button>(find).ToArray();
            Button SearchButton(RoutedCommand command, IconKind kind)
            {
                var button = buttons.Single(b => b.Command == command);
                var glyph = Children<IconGlyph>(button).Single(g => g.Kind == kind);
                CheckThat(glyph.IsVisible && glyph.ActualWidth >= 12 && glyph.ActualHeight >= 12, $"видимый значок {kind}");
                return button;
            }
            static void Press(Button button) => ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
            var previousMatch = SearchButton(SearchCommands.FindPrevious, IconKind.ArrowUp);
            var nextMatch = SearchButton(SearchCommands.FindNext, IconKind.ArrowDown);
            var close = SearchButton(SearchCommands.CloseSearchPanel, IconKind.Close);
            var status = Children<TextBlock>(find).Single(b => AutomationProperties.GetAutomationId(b) == "BodySearchStatus");
            await WaitUntil(() => status.Text == "Нет совпадений");
            var options = Children<ToggleButton>(find).ToArray();
            CheckThat(options.Length == 3 && options.All(option => option.IsVisible), "параметры поиска видны без выпадающего списка");
            options.Single(option => Equals(option.Content, "Aa")).IsChecked = true;
            CheckThat(find.MatchCase, "переключатель регистра");
            options.Single(option => Equals(option.Content, ".*")).IsChecked = true;
            CheckThat(find.UseRegex, "переключатель регулярных выражений");
            editor.CaretOffset = 0;
            find.SearchPattern = @"\w+";
            await WaitUntil(() => editor.SelectionLength > 0);
            int total = tabs == window.RequestTabs ? 2 : 10;
            await WaitUntil(() => status.Text == $"1 из {total}");
            var first = editor.SelectionStart;
            Press(nextMatch);
            await WaitUntil(() => editor.SelectionLength > 0 && editor.SelectionStart > first && status.Text == $"2 из {total}");
            Press(previousMatch);
            await WaitUntil(() => editor.SelectionStart == first && status.Text == $"1 из {total}");
            Press(previousMatch);
            await WaitUntil(() => status.Text == $"{total} из {total}");
            Press(nextMatch);
            await WaitUntil(() => editor.SelectionStart == first && status.Text == $"1 из {total}");
            Press(close);
            await WaitUntil(() => find.IsClosed);
        }
        Console.WriteLine("PASS WPF: visible body search arrows and close icon, regex navigation in request and response");
        TreeViewItem OpenTree(TabControl tabs)
        {
            var tab = tabs.Items.OfType<TabItem>().Single(t => Equals(t.Header, "Дерево"));
            tabs.SelectedItem = tab;
            window.UpdateLayout();
            return (TreeViewItem)((TreeView)tab.Content).Items[0];
        }
        var request = OpenTree(window.RequestTabs);
        var response = OpenTree(window.ResponseTabs);
        var nested = (TreeViewItem)response.Items[0];
        nested.IsExpanded = true;
        var children = nested.Items.Cast<TreeViewItem>().ToArray();
        var previous = ThemeManager.CurrentId;
        try
        {
            foreach (var theme in ThemeManager.Themes)
            {
                ThemeManager.Select(theme.Id, directory);
                window.UpdateLayout();
                void Check(TreeViewItem node, string label, string text, string brush)
                {
                    var runs = ((TextBlock)node.Header).Inlines.OfType<Run>().ToArray();
                    CheckThat(runs[0].Text == label && runs[0].Foreground.Equals(window.FindResource("TreeKey")) &&
                        runs[^1].Text == text && runs[^1].Foreground.Equals(window.FindResource(brush)), $"дерево JSON · {theme.Name} · {label}");
                }
                Check((TreeViewItem)request.Items[0], "name", "\"MOEX\"", "TreeString");
                Check(response, "$", "[]  элементов: 2", "Muted");
                Check(nested, "[0]", "{}  полей: 5", "Muted");
                Check(children[0], "price", "2.50", "TreeScalar");
                Check(children[1], "open", "true", "TreeScalar");
                Check(children[2], "closed", "false", "TreeScalar");
                Check(children[3], "missing", "null", "JsonNull");
                CheckThat(!children[4].HasItems && !((TreeViewItem)response.Items[1]).HasItems, "пустые контейнеры без стрелки");
            }
        }
        finally { ThemeManager.Select(previous, directory); }
        Console.WriteLine("PASS WPF: подсветка дерева запроса и ответа и вложенные узлы во всех темах.");
    }
}
