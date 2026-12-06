using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

internal sealed partial class ApiCatalogWindow : Window
{
    private sealed record CatalogNode(ApiCatalogDocument Document, ApiCatalogMethod? Method = null);
    private sealed class PathBranch
    {
        internal readonly SortedDictionary<string, PathBranch> Children = new(StringComparer.Ordinal);
        internal readonly List<ApiCatalogMethod> Methods = [];
    }

    private static readonly (ApiCatalogFileFormat Format, string Title, string Extension)[] Formats =
    [
        (ApiCatalogFileFormat.OpenApiYaml, "OpenAPI (.yaml)", "yaml"),
        (ApiCatalogFileFormat.OpenApiJson, "OpenAPI (.json)", "json"),
        (ApiCatalogFileFormat.TraceDeskJson, "TraceDesk (.tracedesk.json)", "tracedesk.json")
    ];
    private readonly ApiCatalogStore store;
    private readonly TextBox search = Input("", "Поиск по названию, методу и пути");
    private readonly TreeView tree = new() { SelectionMode = SelectionMode.Multiple };
    private readonly ContentControl details = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock feedback = Note();
    private readonly Button import = Button("Импортировать описания…", null, icon: "Import");
    private readonly Button export = Button("Экспорт выбранных…", null, icon: "Export");
    private readonly Button clearSearch = Button("Сбросить поиск", null);
    private readonly TextBlock empty = Note();
    private bool rebuilding;
    private bool busy;
    private bool applyingImport;
    internal event Action? CatalogChanged;

    internal ApiCatalogWindow(ApiCatalogStore store)
    {
        this.store = store;
        Title = "Описание API";
        Width = 1040;
        Height = 680;
        MinWidth = 640;
        MinHeight = 430;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        search.Watermark = "Название, метод или путь";
        search.TextChanged += (_, _) => RefreshTree();
        AutomationProperties.SetName(tree, "Каталог методов API");
        ScrollViewer.SetHorizontalScrollBarVisibility(tree, global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        tree.SelectionChanged += (_, _) => { if (!rebuilding) ShowSelection(); };
        tree.DoubleTapped += (_, e) =>
        {
            if (Current?.Method == null) return;
            ShowSelection(focus: true);
            e.Handled = true;
        };
        tree.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Current?.Method == null) return;
            ShowSelection(focus: true);
            e.Handled = true;
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Closing += (_, e) => { if (applyingImport) e.Cancel = true; };
        import.Click += async (_, _) => await RunBusy(Import);
        export.Click += async (_, _) => await RunBusy(() => Export(Selected.ToArray()));
        clearSearch.Click += (_, _) => { search.Clear(); search.Focus(); };
        var actions = new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { import, export } };
        var sidebar = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = 7 };
        Add(sidebar, search, 0);
        Add(sidebar, tree, 1);
        var blank = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Spacing = 8, Margin = new Thickness(12), Children = { empty, clearSearch } };
        clearSearch.HorizontalAlignment = HorizontalAlignment.Center;
        Add(sidebar, blank, 1);
        var columns = new Grid { ColumnDefinitions = new("2*,4,3*") };
        Add(columns, Panel(sidebar, "Surface"), 0);
        Add(columns, new GridSplitter { ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch }, 0, 1);
        Add(columns, Panel(new ScrollViewer { Content = details, HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }, "Surface"), 0, 2);
        var layout = new Grid { RowDefinitions = new("Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(12) };
        Add(layout, new StackPanel { Spacing = 3, Children =
        {
            actions, Note("Форматы обмена: OpenAPI (.json, .yaml) и TraceDesk (.tracedesk.json)")
        } }, 0);
        Add(layout, columns, 1);
        Add(layout, feedback, 2);
        Content = layout;
        RefreshTree();
        Opened += (_, _) => search.Focus();
    }

    private CatalogNode? Current => (tree.SelectedItem as TreeViewItem)?.Tag as CatalogNode;
    private IEnumerable<CatalogNode> Selected => tree.SelectedItems?.OfType<TreeViewItem>().Select(item => item.Tag)
        .OfType<CatalogNode>().Where(node => node.Method != null) ?? [];

    private void RefreshTree()
    {
        string query = search.Text?.Trim() ?? "";
        bool Match(string value) => value.Contains(query, StringComparison.OrdinalIgnoreCase);
        var selection = Selected.Select(row => (row.Document.Api.Identity, row.Method!.Identity)).ToHashSet();
        var selectedItems = new List<TreeViewItem>();
        rebuilding = true;
        try
        {
            tree.Items.Clear();
            foreach (var document in store.Documents.OrderBy(item => item.Api.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var matching = document.Methods.Where(method => Match(document.Api.Name) || Match(method.Name) || Match(method.Signature)).ToArray();
                if (matching.Length == 0) continue;
                var paths = new PathBranch();
                foreach (var method in matching)
                {
                    var branch = paths;
                    foreach (string segment in method.Path[1..].Split('/'))
                    {
                        if (!branch.Children.TryGetValue(segment, out var child)) branch.Children.Add(segment, child = new());
                        branch = child;
                    }
                    branch.Methods.Add(method);
                }
                var name = document.Api.Name;
                var subtitle = ApiSubtitle(document.Api);
                var label = new StackPanel { Children = { Heading(name) } };
                if (subtitle.Length > 0)
                {
                    var context = Note(subtitle);
                    context.TextWrapping = TextWrapping.NoWrap;
                    context.TextTrimming = TextTrimming.CharacterEllipsis;
                    label.Children.Add(context);
                }
                var api = new TreeViewItem { Header = label, Tag = new CatalogNode(document), IsExpanded = true };
                string accessibleName = subtitle.Length == 0 ? name : $"{name} · {subtitle}";
                AutomationProperties.SetName(api, accessibleName);
                ToolTip.SetTip(api, accessibleName);
                tree.Items.Add(api);
                AddChildren(api, paths, document, depth: 0);
            }
            foreach (var item in selectedItems) tree.SelectedItems?.Add(item);
        }
        finally { rebuilding = false; }

        bool missing = tree.Items.Count == 0;
        tree.IsVisible = !missing;
        empty.IsVisible = missing;
        empty.Text = store.Documents.Count == 0 ? "Каталог API пока пуст." : "По этому поиску нет методов.";
        clearSearch.IsVisible = missing && query.Length != 0;
        ShowSelection();

        void AddChildren(TreeViewItem parent, PathBranch branch, ApiCatalogDocument document, int depth)
        {
            foreach (var (segment, child) in branch.Children)
            {
                var segments = new List<string> { segment };
                var end = child;
                while (end.Children.Count == 1 && end.Methods.Count == 0)
                {
                    var next = end.Children.First();
                    segments.Add(next.Key);
                    end = next.Value;
                }
                string prefix = "/" + string.Join("/", segments);
                var item = new TreeViewItem { Header = new TextBlock { Text = prefix, TextTrimming = TextTrimming.CharacterEllipsis }, Tag = new CatalogNode(document),
                    IsExpanded = query.Length > 0 || depth == 0 || branch.Children.Count == 1 };
                ToolTip.SetTip(item, prefix);
                AutomationProperties.SetName(item, prefix);
                parent.Items.Add(item);
                AddChildren(item, end, document, depth + 1);
            }
            foreach (var method in branch.Methods.OrderBy(method => method.Method, StringComparer.Ordinal))
            {
                var leaf = new TreeViewItem { Header = new TextBlock { Text = $"{method.Method} · {method.Name}", TextTrimming = TextTrimming.CharacterEllipsis },
                    Tag = new CatalogNode(document, method) };
                ToolTip.SetTip(leaf, $"{method.Signature} · {method.Name}");
                AutomationProperties.SetName(leaf, $"{method.Signature} · {method.Name}");
                parent.Items.Add(leaf);
                if (selection.Contains((document.Api.Identity, method.Identity))) selectedItems.Add(leaf);
            }
        }
    }

    private void ShowSelection(bool focus = false)
    {
        export.IsEnabled = !busy && Selected.Any();
        if (Current is { Method: { } method } selected)
        {
            var view = MethodDetails(selected.Document, method);
            details.Content = view;
            if (focus) view.Focus(NavigationMethod.Tab);
        }
        else details.Content = Current is { } api ? ApiDetails(api.Document.Api) : Note("Выберите API или метод в дереве.");
    }

    private async Task RunBusy(Func<Task> operation)
    {
        if (busy) return;
        busy = true;
        import.IsEnabled = export.IsEnabled = false;
        try { await operation(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or InvalidDataException)
        { Message(feedback, ex.Message, "Error"); }
        finally
        {
            busy = false;
            import.IsEnabled = true;
            export.IsEnabled = Selected.Any();
        }
    }

    private async Task Import()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "Импорт описаний API", AllowMultiple = false, FileTypeFilter =
            [new FilePickerFileType("OpenAPI JSON/YAML или TraceDesk (.tracedesk.json)") { Patterns = ["*.yaml", "*.yml", "*.json"] }]
        });
        if (files.FirstOrDefault() is not { } file) return;
        await using var stream = await file.OpenReadAsync();
        var incoming = await ApiCatalogExchange.ReadAsync(stream);
        if (IsVisible) await PreviewImport(file.Name, incoming);
    }

    internal async Task PreviewImport(string filename, ApiCatalogImport incoming)
    {
        var plan = store.Preview(incoming);
        var rows = new ListBox { MaxHeight = 250, ItemsSource = plan.Rows.Select(row =>
            $"{row.Method.Signature} · {row.Method.Name} · {ChangeLabel(row.Change)}").ToArray() };
        AutomationProperties.SetName(rows, "Методы и результат импорта");
        var body = new StackPanel { Spacing = 8, Children =
        {
            Heading(incoming.Document.Api.Name), Note($"{filename} · {incoming.Format}")
        }};
        string destination = ApiSubtitle(incoming.Document.Api);
        if (destination.Length != 0) body.Children.Add(Note(destination));
        body.Children.Add(Note($"Новые: {plan.Rows.Count(row => row.Change == ApiCatalogChange.New)}   " +
                $"Обновления: {plan.Rows.Count(row => row.Change == ApiCatalogChange.Updated)}   " +
                $"Без изменений: {plan.Rows.Count(row => row.Change == ApiCatalogChange.Unchanged)}"));
        body.Children.Add(rows);
        if (plan.MetadataChanged && plan.Rows.All(row => row.Change != ApiCatalogChange.New))
            body.Children.Add(Note("Обновятся сведения об API."));
        if (incoming.Warnings.Length > 0)
        {
            body.Children.Add(Heading("Предупреждения импорта"));
            foreach (string warning in incoming.Warnings) body.Children.Add(Note(warning));
        }
        if (!await Confirm("Предпросмотр импорта API", body, "Применить к каталогу", plan.HasChanges)) return;
        applyingImport = true;
        try { await Task.Run(() => store.Apply(plan)); }
        finally { applyingImport = false; }
        CatalogChanged?.Invoke();
        if (!IsVisible) return;
        RefreshTree();
        Message(feedback, $"Импортировано из «{filename}».", "Live");
    }

    private static string ChangeLabel(ApiCatalogChange change) => change switch
    {
        ApiCatalogChange.New => "Новый", ApiCatalogChange.Updated => "Обновление", _ => "Без изменений"
    };

    private async Task Export(CatalogNode[] nodes)
    {
        var groups = nodes.GroupBy(node => node.Document.Api.Identity)
            .Select(group => new ApiCatalogDocument(group.First().Document.Api, group.Select(node => node.Method!).DistinctBy(method => method.Identity).ToArray()))
            .ToArray();
        if (groups.Length == 0) return;
        var groupPicker = new ComboBox { ItemsSource = groups.Select(group => $"{group.Api.Name} · {ApiSubtitle(group.Api)}").ToArray(),
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var formats = new ComboBox { ItemsSource = Formats.Select(format => format.Title).ToArray(), SelectedIndex = 0 };
        var options = new StackPanel { Spacing = 8 };
        if (groups.Length > 1) options.Children.Add(Field("API для текущего файла", groupPicker));
        var summary = Note();
        options.Children.Add(summary);
        groupPicker.SelectionChanged += (_, _) => UpdateSummary();
        UpdateSummary();
        options.Children.Add(Field("Формат файла", formats));
        if (!await Confirm("Экспорт описаний API", options, "Выбрать файл…", true)) return;
        var document = groups[groupPicker.SelectedIndex];
        var (format, title, extension) = Formats[formats.SelectedIndex];
        var file = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "Экспорт описаний API", SuggestedFileName = $"api.{extension}", DefaultExtension = extension,
            FileTypeChoices = [new FilePickerFileType(title) { Patterns = [$"*.{extension}"] }]
        });
        if (file == null) return;
        string path = file.TryGetLocalPath() ?? throw new IOException("Выберите локальный файл для экспорта.");
        await Task.Run(() => ApiCatalogStore.WriteAtomic(path, ApiCatalogExchange.Write(document, format)));
        Message(feedback, $"Сохранён файл «{file.Name}».", "Live");

        void UpdateSummary()
        {
            if (groupPicker.SelectedIndex < 0) return;
            var group = groups[groupPicker.SelectedIndex];
            var subtitle = ApiSubtitle(group.Api);
            summary.Text = group.Api.Name + (subtitle.Length == 0 ? "" : $" · {subtitle}") + $"\nМетодов: {group.Methods.Length}" +
                (group.Methods.Length == 1 ? $" · {group.Methods[0].Signature}" : "");
        }
    }

    private Task<bool> Confirm(string title, Control content, string action, bool canAccept)
    {
        var dialog = new Window { Title = title, Width = 580, MaxHeight = 680, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var cancel = Button(canAccept ? "Отмена" : "Закрыть", () => dialog.Close(false));
        cancel.IsCancel = true;
        var confirm = Button(action, () => dialog.Close(true), primary: true);
        confirm.IsDefault = canAccept;
        confirm.IsEnabled = canAccept;
        var layout = new Grid { RowDefinitions = new("*,Auto"), RowSpacing = 10, Margin = new Thickness(14) };
        Add(layout, new ScrollViewer { Content = content, HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }, 0);
        var buttons = Row(cancel, confirm);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        Add(layout, buttons, 1);
        dialog.Content = layout;
        return dialog.ShowDialog<bool>(this);
    }

    private static string ApiSubtitle(ApiCatalogApi api) => string.Join(" · ", new[] { api.Environment,
        api.Servers.Length == 0 ? api.Host : string.Join(", ", api.Servers.Select(server => server.Url)) }.OfType<string>());

    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
}
