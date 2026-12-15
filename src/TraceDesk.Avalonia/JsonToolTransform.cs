using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal static class JsonToolTransform
{
    private static readonly string[] Operators = ["==", "!=", "<", "<=", ">", ">=", "contains", "starts_with", "ends_with"];

    private sealed class FieldCheckBox : CheckBox
    {
        protected override Type StyleKeyOverride => typeof(CheckBox);
        protected override void Toggle() => SetCurrentValue(IsCheckedProperty, IsChecked != true);
    }

    private static bool? UpdateSelection(ItemCollection nodes, CheckBox clicked, bool? select = null)
    {
        bool any = false, all = true;
        foreach (var node in nodes.OfType<TreeViewItem>())
        {
            var box = (CheckBox)node.Header!;
            if (select.HasValue) box.IsChecked = select;
            if (node.Items.Count > 0)
                box.IsChecked = UpdateSelection(node.Items, clicked, box == clicked ? box.IsChecked : select);
            any |= box.IsChecked != false;
            all &= box.IsChecked == true;
        }
        return all ? true : any ? null : false;
    }

    internal static Task<string?> Show(Window owner, string source, bool allowApply = true, string? caption = null, string? url = null)
    {
        var dialog = new Window
        {
            Title = "Преобразование JSON · TraceDesk", Width = 960, Height = 650, MinWidth = 690, MinHeight = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var result = new ToolTextEditor("Результат преобразования", editable: false, wordWrap: true);
        var languages = Choices(["JMESPath", "jq"], "JMESPath", "Язык запроса");
        var manual = new CheckBox { Content = "Ручной ввод" };
        var wrap = new ToggleButton
        {
            Content = new IconGlyph { Kind = "Wrap", Width = 14, Height = 14 },
            Classes = { "transformWrap" }, IsChecked = true
        };
        const string wrapLabel = "Перенос строк";
        AutomationProperties.SetName(wrap, wrapLabel);
        ToolTip.SetTip(wrap, wrapLabel);
        wrap.IsCheckedChanged += (_, _) => result.WordWrap = wrap.IsChecked == true;
        if (owner is MainWindow main)
        {
            dialog.Activated += (_, _) => ToolTip.SetTip(wrap, $"{wrapLabel} ({main.WrapShortcut})");
            dialog.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (!main.WrapShortcut.Matches(e) || (e.KeyModifiers == KeyModifiers.None &&
                    e.Source is TextBox or AvaloniaEdit.Editing.TextArea)) return;
                wrap.IsChecked = wrap.IsChecked != true;
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
        }
        var expression = Input("@", "Выражение JMESPath");
        expression.IsReadOnly = true;
        expression.AcceptsReturn = true;
        expression.MinHeight = 75;
        expression.VerticalContentAlignment = VerticalAlignment.Top;
        var status = Note();
        string completeResult = "";
        var apply = Button("Применить к телу", () => dialog.Close(completeResult), primary: true);
        apply.IsVisible = allowApply;
        var copyResult = IconButton("Copy", "Копировать результат", async () =>
        {
            if (TopLevel.GetTopLevel(result)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(completeResult);
        });
        copyResult.IsEnabled = false;
        apply.IsEnabled = false;
        var choice = Choices(["Корневое значение"], "Корневое значение", "Массив");
        const int choiceLimit = 256;
        string[] paths = [];
        bool pathsLimited = false;
        var sort = Choices(["Исходный порядок"], "Исходный порядок", "Сортировка");
        var direction = Choices(["По возрастанию", "По убыванию"], "По возрастанию", "Порядок сортировки");
        var filterRows = new StackPanel { Spacing = 5 };
        var filters = new List<(ComboBox Field, ComboBox Comparison, TextBox Value, Control Row)>();
        var fieldsPanel = new TreeView { Classes = { "denseTree" } };
        ScrollViewer.SetVerticalScrollBarVisibility(fieldsPanel, ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(fieldsPanel, ScrollBarVisibility.Disabled);
        var fields = new Dictionary<string, (CheckBox Box, TreeViewItem Node, CheckBox? Parent)>(StringComparer.Ordinal);
        var fieldSearch = Input("", "Поиск по полям");
        fieldSearch.Watermark = "Найти поле";
        var all = new FieldCheckBox { Content = "Все поля", IsChecked = true };
        var nothingFound = Note("Поля не найдены.");
        var builderLimit = Note("В списках показано до 256 элементов. В ручном выражении доступны все пути и поля.");
        var expansions = new Dictionary<TreeViewItem, bool>();
        bool rebuilding = false;
        bool closed = false;
        int fieldVersion = 0;
        int previewVersion = 0;
        CancellationTokenSource? activeQuery = null;
        var timer = new global::Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        var addFilter = Button("Условие", AddFilter, icon: "Add");
        direction.HorizontalAlignment = HorizontalAlignment.Stretch;
        direction.IsEnabled = false;
        var side = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Panel(new StackPanel
                {
                    Spacing = 7, Children = { Field("Массив", choice), Field("Фильтр", filterRows), addFilter,
                        Field("Сортировка", sort), direction }
                }),
                Panel(new StackPanel
                {
                    Spacing = 5, Children = { Label("Поля результата"), fieldSearch, all, fieldsPanel, nothingFound, builderLimit }
                })
            }
        };
        var jqExamples = Button("Примеры jq", async () =>
        {
            var examples = new Window
            {
                Title = "Примеры jq", SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false
            };
            examples.Content = new StackPanel
            {
                Margin = new Thickness(12), Spacing = 6, Children =
                {
                    Label(".  —  весь JSON"), Label(".items  —  поле items"),
                    Label("[.[] | select(.id == 1)]  —  отбор элементов массива"),
                    Button("Закрыть", examples.Close)
                }
            };
            await WindowChrome.ShowDialog(examples, dialog, "JsonBraces");
        });
        jqExamples.IsVisible = false;
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 7 };
        Add(top, Row(languages, jqExamples), 0);
        Add(top, Row(manual, wrap), 0, 1);
        Grid.SetColumnSpan(expression, 2);
        Add(top, expression, 1);
        var resultTitle = Label("Результат");
        resultTitle.FontWeight = FontWeight.SemiBold;
        var resultBar = Row(resultTitle, IconButton("Search", "Поиск в результате", result.Find),
            IconButton("FoldAll", "Свернуть всё", () => result.FoldAll(true), iconSize: 20),
            IconButton("UnfoldAll", "Развернуть всё", () => result.FoldAll(false), iconSize: 20), copyResult);
        resultBar.Classes.Add("transformResultActions");
        var right = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), RowSpacing = 8 };
        Add(right, Panel(top), 0);
        Add(right, resultBar, 1);
        Add(right, result, 2);
        Add(right, Footer(status, Button(allowApply ? "Отмена" : "Закрыть", () => dialog.Close(null)), apply), 3);
        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("264,*"), ColumnSpacing = 12, Margin = new Thickness(12) };
        Add(root, new ScrollViewer
        {
            Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        }, 0);
        Add(root, right, 0, 1);
        if (caption is null) dialog.Content = root;
        else
        {
            var title = new StackPanel { Margin = new Thickness(12, 8, 12, 0), Spacing = 3, Children = { Label(caption) } };
            if (!string.IsNullOrEmpty(url)) title.Children.Add(new UrlPreview { Text = url });
            var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
            Add(layout, title, 0);
            Add(layout, root, 1);
            dialog.Content = layout;
        }

        timer.Tick += async (_, _) => { timer.Stop(); await Evaluate(); };
        dialog.Closed += (_, _) => { closed = true; timer.Stop(); activeQuery?.Cancel(); };
        void QueuePreview()
        {
            if (rebuilding) return;
            previewVersion++;
            activeQuery?.Cancel();
            apply.IsEnabled = copyResult.IsEnabled = false;
            timer.Stop();
            timer.Start();
        }

        async Task Evaluate()
        {
            int current = ++previewVersion;
            activeQuery?.Cancel();
            using var work = new CancellationTokenSource();
            activeQuery = work;
            try
            {
                if (manual.IsChecked != true)
                {
                    var selected = filters.Where(row => row.Field.SelectedIndex > 0).Select(row =>
                        new TransformFilter((string)row.Field.SelectedItem!, (string)row.Comparison.SelectedItem!, row.Value.Text ?? "")).ToArray();
                    if (all.IsChecked == false && fields.Count > 0) throw new FormatException("Выберите поля результата.");
                    // A fully selected object already includes its descendants.
                    var projection = all.IsChecked == true ? null : fields
                        .Where(field => field.Value.Box.IsChecked == true && field.Value.Parent?.IsChecked != true)
                        .Select(field => field.Key).ToArray();
                    expression.Text = JsonTransform.Build(choice.SelectedIndex < 0 ? "@" : paths[choice.SelectedIndex],
                        selected, sort.SelectedIndex > 0 ? sort.SelectedItem as string : null,
                        direction.SelectedIndex == 1, projection);
                }
                string query = expression.Text ?? "";
                string language = (string)languages.SelectedItem!;
                string output = await JsonQueries.RunAsync(source, language, query, work.Token);
                if (closed || current != previewVersion) return;
                const int previewLimit = 120_000;
                completeResult = output;
                result.Text = output.Length > previewLimit ? output[..previewLimit] : output;
                copyResult.IsEnabled = true;
                apply.IsEnabled = output != "Нет совпадений";
                Message(status, output.Length > previewLimit
                    ? $"Предпросмотр: {previewLimit:N0} из {output.Length:N0} символов"
                    : "");
            }
            catch (OperationCanceledException) when (work.IsCancellationRequested) { }
            catch (Exception ex) when (IsEditableError(ex) || ex is TimeoutException)
            {
                if (closed || current != previewVersion) return;
                result.Text = "";
                completeResult = "";
                apply.IsEnabled = copyResult.IsEnabled = false;
                Message(status, ex.Message, "Error");
            }
            finally { if (ReferenceEquals(activeQuery, work)) activeQuery = null; }
        }

        void AddFilter()
        {
            var field = Choices(["Без фильтра", .. fields.Keys], "Без фильтра", "Поле фильтра");
            var op = Choices(Operators, Operators[0], "Оператор сравнения");
            var value = Input("", "Значение фильтра");
            field.HorizontalAlignment = HorizontalAlignment.Stretch;
            var card = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto"), RowSpacing = 4 };
            var fieldsRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
            var remove = IconButton("Close", "Удалить условие", () =>
            {
                filters.RemoveAll(item => item.Row == card);
                filterRows.Children.Remove(card);
                QueuePreview();
            });
            Add(fieldsRow, field, 0);
            Add(fieldsRow, remove, 0, 1);
            var valuesRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 4 };
            Add(valuesRow, op, 0);
            Add(valuesRow, value, 0, 1);
            Add(card, fieldsRow, 0);
            Add(card, valuesRow, 1);
            filters.Add((field, op, value, card));
            filterRows.Children.Add(card);
            valuesRow.IsEnabled = false;
            field.SelectionChanged += (_, _) => { valuesRow.IsEnabled = field.SelectedIndex > 0; QueuePreview(); };
            op.SelectionChanged += (_, _) => QueuePreview();
            value.TextChanged += (_, _) => QueuePreview();
        }

        async Task LoadFields()
        {
            int current = ++fieldVersion;
            previewVersion++;
            activeQuery?.Cancel();
            timer.Stop();
            apply.IsEnabled = copyResult.IsEnabled = false;
            rebuilding = true;
            fields.Clear();
            fieldsPanel.Items.Clear();
            expansions.Clear();
            filters.Clear();
            filterRows.Children.Clear();
            all.IsChecked = true;
            var available = Array.Empty<string>();
            if (choice.SelectedIndex >= 0 && choice.SelectedIndex < paths.Length)
            {
                Message(status, "Чтение полей…");
                string path = paths[choice.SelectedIndex];
                try { available = await Task.Run(() => JsonTransform.Fields(source, path).Take(choiceLimit + 1).ToArray()); }
                catch (FormatException ex)
                {
                    if (closed || current != fieldVersion) return;
                    Message(status, ex.Message, "Error");
                }
            }
            if (closed || current != fieldVersion) return;
            foreach (string key in available.Take(choiceLimit))
            {
                string? parent = fields.Keys.Where(path => key.StartsWith(path + ".", StringComparison.Ordinal))
                    .MaxBy(path => path.Length);
                var box = new FieldCheckBox { Content = parent == null ? key : key[(parent.Length + 1)..], IsChecked = true };
                box.Tag = key;
                ToolTip.SetTip(box, key);
                box.Click += (_, _) =>
                {
                    all.IsChecked = UpdateSelection(fieldsPanel.Items, box);
                    QueuePreview();
                };
                var node = new TreeViewItem { Header = box };
                fields.Add(key, (box, node, parent == null ? null : fields[parent].Box));
                if (parent == null) fieldsPanel.Items.Add(node);
                else fields[parent].Node.Items.Add(node);
            }
            sort.ItemsSource = new[] { "Исходный порядок" }.Concat(fields.Keys).ToArray();
            sort.SelectedIndex = 0;
            all.IsEnabled = sort.IsEnabled = addFilter.IsEnabled = fields.Count > 0;
            if (addFilter.IsEnabled) AddFilter();
            builderLimit.IsVisible = pathsLimited || available.Length > choiceLimit;
            rebuilding = false;
            FilterFields();
            await Evaluate();
        }

        void FilterFields()
        {
            string query = fieldSearch.Text?.Trim() ?? "";
            if (query.Length == 0)
            {
                foreach (var field in fields.Values) field.Node.IsVisible = true;
                foreach (var (node, expanded) in expansions) node.IsExpanded = expanded;
                expansions.Clear();
                nothingFound.IsVisible = false;
                return;
            }
            bool found = false;
            foreach (var node in fieldsPanel.Items.OfType<TreeViewItem>()) found |= Match(node);
            nothingFound.IsVisible = !found;
            bool Match(TreeViewItem node)
            {
                expansions.TryAdd(node, node.IsExpanded);
                bool matchingChild = false;
                foreach (var child in node.Items.OfType<TreeViewItem>()) matchingChild |= Match(child);
                string path = (string)((CheckBox)node.Header!).Tag!;
                node.IsExpanded = matchingChild;
                node.IsVisible = matchingChild || path.Contains(query, StringComparison.OrdinalIgnoreCase);
                return node.IsVisible;
            }
        }

        all.Click += (_, _) =>
        {
            foreach (var field in fields.Values) field.Box.IsChecked = all.IsChecked == true;
            QueuePreview();
        };
        fieldSearch.TextChanged += (_, _) => FilterFields();
        choice.SelectionChanged += async (_, _) => { if (!rebuilding) await LoadFields(); };
        sort.SelectionChanged += (_, _) => { direction.IsEnabled = sort.SelectedIndex > 0; QueuePreview(); };
        direction.SelectionChanged += (_, _) => QueuePreview();
        manual.Click += (_, _) =>
        {
            expression.IsReadOnly = manual.IsChecked != true;
            side.IsEnabled = expression.IsReadOnly;
            if (!expression.IsReadOnly) expression.Focus();
            QueuePreview();
        };
        languages.SelectionChanged += (_, _) =>
        {
            string language = (string)languages.SelectedItem!;
            bool jq = language == "jq";
            jqExamples.IsVisible = jq;
            manual.IsChecked = jq || paths.Length == 0;
            manual.IsEnabled = !jq && paths.Length != 0;
            expression.IsReadOnly = manual.IsChecked != true;
            side.IsEnabled = expression.IsReadOnly;
            AutomationProperties.SetName(expression, "Выражение " + language);
            expression.Text = jq ? "." : "@";
            QueuePreview();
        };
        expression.TextChanged += (_, _) => { if (!expression.IsReadOnly) QueuePreview(); };
        builderLimit.IsVisible = nothingFound.IsVisible = false;
        dialog.Opened += async (_, _) =>
        {
            choice.IsEnabled = false;
            try
            {
                var choices = await Task.Run(() => JsonTransform.ArrayPaths(source).Take(choiceLimit + 1).ToArray());
                if (closed) return;
                pathsLimited = choices.Length > choiceLimit;
                paths = choices.Take(choiceLimit).ToArray();
            }
            catch (FormatException) { }
            if (closed) return;
            rebuilding = true;
            choice.ItemsSource = paths.Length == 0 ? ["Корневое значение"] :
                paths.Select(path => path == "@" ? "Корневой массив" : path).ToArray();
            choice.SelectedIndex = paths.Length == 0 ? -1 : 0;
            choice.IsEnabled = paths.Length != 0;
            if (paths.Length == 0 && languages.SelectedIndex == 0)
            {
                manual.IsChecked = true;
                manual.IsEnabled = false;
                expression.IsReadOnly = false;
                side.IsEnabled = false;
            }
            await LoadFields();
        };
        if (allowApply) return WindowChrome.ShowDialog<string?>(dialog, owner, "JsonBraces");
        WindowChrome.Show(dialog, owner, "JsonBraces");
        return Task.FromResult<string?>(null);
    }
}
