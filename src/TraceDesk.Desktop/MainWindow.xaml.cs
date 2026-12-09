using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using Microsoft.Win32;
using TraceDesk.Core;

namespace TraceDesk.Desktop;

public partial class MainWindow : Window
{
    private readonly TraceSession session;
    private sealed class JournalEntries : ObservableCollection<Exchange>
    {
        internal void AddBatch(List<Exchange> batch, HashSet<long>? removed)
        {
            if (removed != null)
            {
                var retained = Items.Where(row => !removed.Contains(row.Id)).ToArray();
                Items.Clear();
                foreach(var row in retained) Items.Add(row);
            }
            else if (batch.Count<256) { foreach(var row in batch) Add(row); return; }
            foreach (var row in batch) Items.Add(row);
            OnPropertyChanged(new(nameof(Count)));
            OnPropertyChanged(new("Item[]"));
            OnCollectionChanged(new(System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
        }
    }
    private readonly JournalEntries entries = [];
    private readonly Dictionary<long,Exchange> displayedRows = [];
    private readonly Dictionary<string,int> hostCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<JournalSource,int> applicationCounts = new(JournalSource.Comparer);
    private readonly ICollectionView view;
    private readonly DispatcherTimer journalSizeTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private (long? Bytes, int Limit)? displayedJournalSize;
    private readonly DispatcherTimer urlSearchTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
    private string appliedUrlSearch = "";
    private readonly HashSet<string> pinnedHosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly string directory;
    private readonly ResourceLocation resources;
    private int port = 8888;
    private bool side, initialized, closing;
    private Task? stopping;
    private readonly HashSet<string> selectedHosts = new(StringComparer.OrdinalIgnoreCase);
    private bool syncingHosts;
    private string? cellValue;
    private readonly TextEditor reqHeaders = HeaderEditor(), resHeaders = HeaderEditor();
    private readonly JsonTextView reqBody = new(folding: true), resBody = new(folding: true), queryResult = new(multipleValues: true);
    private readonly TextBox reqQuery = Ui.Text("", true, true), expression = Ui.Text();
    private readonly ComboBox queryMode = Ui.Choices(["JSONPath", "jq", "JMESPath"], "JSONPath");
    private Window? queueWindow;
    private ListBox? queueList;
    private Exchange? Selected => Journal.SelectedItem as Exchange;
    private object? selectedDetails;

    private void UpdateToolTags()
    {
        var rules = session.Rules.Read();
        BreakpointTag.Visibility = rules.BreakpointsEnabled && rules.Breakpoints.Any(r => r.Enabled) ? Visibility.Visible : Visibility.Collapsed;
        MapTag.Visibility = rules.MapsEnabled && rules.Maps.Any(r => r.Enabled) ? Visibility.Visible : Visibility.Collapsed;
        ScriptTag.Visibility = rules.ScriptsEnabled && rules.Scripts.Any(r => r.Enabled) ? Visibility.Visible : Visibility.Collapsed;
    }

    public MainWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TraceDesk")) { }

    internal MainWindow(string dataDirectory, IUserProxySettings? systemSettings = null)
    {
        guideMarker = Path.Combine(dataDirectory, "welcome-seen");
        resources = new ResourceLocation(dataDirectory);
        directory = resources.Active;
        ThemeManager.Load(directory);
        InitializeComponent();
        LoadDurationSettings();
        SetupThemeMenu();
        session = new TraceSession(directory, systemSettings, dataDirectory);
        session.JournalWriteFailed += error => Dispatcher.InvokeAsync(() => Feedback.Text = "Не удалось записать обмен. " + error);
        LoadHostLayout(); LoadPreferences();
        appliedUrlSearch = Search.Text;
        urlSearchTimer.Tick += (_, _) => ApplyUrlSearch();
        var savedLayout = Path.Combine(directory, "journal-layout.txt");
        side = File.Exists(savedLayout) && File.ReadAllText(savedLayout).Trim() == "right";
        if (File.Exists(Path.Combine(directory, "listener-port.txt")) &&
            int.TryParse(File.ReadAllText(Path.Combine(directory, "listener-port.txt")), out var previousPort) && previousPort is >=1 and <=65535) port = previousPort;
        int updateQueued = 0;
        session.Recorded += _ =>
        {
            if (Interlocked.Exchange(ref updateQueued, 1) != 0) return;
            Dispatcher.InvokeAsync(() => { Interlocked.Exchange(ref updateQueued, 0); RefreshEntries(); }, DispatcherPriority.Background);
        };
        session.Rules.PendingChanged += () => Dispatcher.InvokeAsync(UpdateQueue);
        session.Rules.RulesChanged += () => Dispatcher.InvokeAsync(UpdateToolTags);
        UpdateToolTags();
        view = CollectionViewSource.GetDefaultView(entries);
        view.Filter = Filter;
        Journal.ItemsSource = view;
        Journal.ContextMenu = new ContextMenu();
        Journal.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(JournalRightClick), true);
        CommandManager.AddPreviewCanExecuteHandler(Journal, CanCopyJournalCell);
        CommandManager.AddPreviewExecutedHandler(Journal, CopyJournalCell);
        InitializeJournalColumns();
        view.SortDescriptions.Add(new SortDescription(nameof(Exchange.Started), ListSortDirection.Descending));
        view.SortDescriptions.Add(new SortDescription(nameof(Exchange.Id), ListSortDirection.Descending));
        journalColumns[nameof(Exchange.Started)].SortDirection = ListSortDirection.Descending;
        SetupInspectors();
        SetupShortcuts();
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Help, (_, e) => { ShowGuide(false); e.Handled = true; }));
        ArrangeLayout(); RefreshHosts(); initialized = true; UpdateCapture(); UpdateQueue(); RefreshEntries();
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Find, (_, e) =>
        {
            Search.Focus();
            Search.SelectAll();
            e.Handled = true;
        }));
        journalSizeTimer.Tick += (_,_) => { if (IsVisible && WindowState != WindowState.Minimized) UpdateJournalSize(); };
        Loaded += (_,_) =>
        {
            UpdateJournalSize();
            journalSizeTimer.Start();
            if (resources.Warning != null) Feedback.Text = resources.Warning;
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            if (session.SystemProxy.HasRecovery && MessageBox.Show(this, "Восстановить настройки системного прокси после предыдущего запуска?", "TraceDesk", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                Run(() => { session.SystemProxy.Restore(); UpdateCapture(); });
        };
        Closing += OnClosing;
    }

    private Style JournalTextStyle(bool code = false, Binding? tooltip = null)
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(6, 0, 4, 0)));
        style.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(TextBlock.ToolTipProperty, tooltip ?? new Binding("Text") { RelativeSource = RelativeSource.Self }));
        if (code) style.Setters.Add(new Setter(TextBlock.FontFamilyProperty, FindResource("CodeFont")));
        return style;
    }
    private void SetupInspectors()
    {
        foreach (var box in new Control[] { reqHeaders, resHeaders, reqBody, resBody, reqQuery, queryResult })
        {
            box.Margin = new Thickness(0);
            box.Padding = new Thickness(8);
            box.BorderThickness = new Thickness(0);
            box.FontSize = 12.5;
        }
        AddHeaderTab(RequestTabs, reqHeaders);
        RequestTabs.Items.Add(Tab("Параметры", reqQuery));
        AddBodyTab(RequestTabs, reqBody); RequestTabs.Items.Add(JsonTree(false));
        AddHeaderTab(ResponseTabs, resHeaders);
        var queryPanel = new StackPanel { Margin = new Thickness(6, 0, 6, 5) };
        var actions = new WrapPanel();
        actions.Children.Add(queryMode);
        actions.Children.Add(Ui.Button("Примеры jq",()=>{var menu=new ContextMenu();foreach(var example in JqExamples)AddMenu(menu,example,()=>{queryMode.SelectedItem="jq";expression.Text=example;});menu.IsOpen=true;}));
        var execute = Ui.AsyncButton(IconKind.Play, "Выполнить", async () =>
        {
            var entry = Selected ?? throw new InvalidOperationException("Выберите ответ в журнале.");
            if (entry.ResponseTruncated) throw new InvalidOperationException("Для поиска требуется полное тело ответа.");
            string result;
            try { result = await JsonQueries.RunAsync(entry.Response.Text, queryMode.Text, expression.Text); }
            catch(Exception ex) { result = ex.Message; }
            if (ReferenceEquals(Selected, entry)) queryResult.Text = result;
        });
        actions.Children.Add(execute);
        actions.Children.Add(Ui.Button(IconKind.Copy, "Копировать результат",()=>Copy(queryResult.Text)));
        expression.ToolTip="Выражение JSONPath, jq или JMESPath";
        System.Windows.Automation.AutomationProperties.SetName(expression,"Выражение для поиска в JSON");
        expression.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || !execute.IsEnabled) return;
            execute.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            e.Handled = true;
        };
        queryPanel.Children.Add(expression);
        queryPanel.Children.Add(actions);
        queryResult.MinHeight=80; queryResult.MaxHeight=320;
        queryPanel.Children.Add(queryResult);

        AddBodyTab(ResponseTabs, resBody); ResponseTabs.Items.Add(JsonTree(true)); ResponseTabs.Items.Add(Tab("Поиск",queryPanel));
        SetupSocketTab();
        RequestTabs.Items.Add(RawTab(false));
        ResponseTabs.Items.Add(RawTab(true));
        SetupImageTab();
        foreach(var (tabs,isResponse) in new[]{(RequestTabs,false),(ResponseTabs,true)})
        {
            var action=Ui.Button(IconKind.Transform,"Преобразовать JSON",()=>OpenTransform(isResponse));
            IconGlyph.SetIconOnly(action,true);action.ToolTip="Преобразовать JSON";action.Padding=new Thickness(3,0,3,0); action.MinHeight=20;
            tabs.Items.Add(new TabItem{Header=action,Focusable=false});
        }
        ResponseTabs.SelectedIndex = 1;
    }
    internal static readonly string[] JqExamples=[".",".[]","keys",".items[] | select(.status == \"error\")","map(.id)","sort_by(.id)","group_by(.status)"];
    private static void AddBodyTab(TabControl tabs, JsonTextView editor)
    {
        var tab = Tab("Тело", editor);
        tabs.Items.Add(tab);
        editor.InstallBodySearch(tab);
    }
    private static void AddHeaderTab(TabControl tabs, TextEditor editor)
    {
        var tab = Tab("Заголовки", editor);
        tabs.Items.Add(tab);
        JsonTextView.InstallTextSearch(editor, tab);
    }

    private static TextEditor HeaderEditor()
    {
        var editor = new TextEditor { IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        editor.SetResourceReference(FontFamilyProperty, "CodeFont");
        editor.SetResourceReference(ForegroundProperty, "Ink");
        editor.SetResourceReference(BackgroundProperty, "Surface");
        editor.SetResourceReference(TextEditor.WordWrapProperty, "DataWrapEnabled");
        editor.SetResourceReference(TextEditor.HorizontalScrollBarVisibilityProperty, "DataHorizontalScroll");
        return editor;
    }
    private void OpenTransform(bool response)
    {
        if (Selected is not { } entry) return;
        Run(() =>
        {
            if (entry.IsTunnel || (response ? entry.ResponseTruncated : entry.RequestTruncated))
                throw new InvalidOperationException("Для преобразования требуется полное доступное тело JSON.");
            string json = (response ? entry.Response : entry.Request).Text;
            if (string.IsNullOrWhiteSpace(json)) throw new InvalidOperationException("Тело пусто.");
            var dialog = new JsonTransformWindow(this, json,
                $"{(response ? "Ответ" : "Запрос")}  #{entry.Id}  ·  {entry.Request.Method}  {entry.Request.Url}");
            dialog.Show();
        });
    }
    internal static TabItem Tab(string name, UIElement content) => new(){Header=name, Content=content};
    private void Copy(string? text) { if(!string.IsNullOrEmpty(text)) Run(()=>Clipboard.SetText(text)); }
    private void Run(Action action) { try{action();} catch(Exception ex){Ui.Error(this,ex.Message);} }
    private async Task Guard(Func<Task> action) { try{await action();}catch(Exception ex){Ui.Error(this,ex.Message);} }

    private void UpdateCapture()
    {
        bool running = session.Running;
        Listener.Text = $"127.0.0.1:{(running ? session.Port : port)}";
        CaptureState.Text = running ? "Захват включён" : "Захват остановлен";
        CaptureLight.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, running ? "Live" : "Muted");
        StartButton.IsEnabled = !running && stopping == null;
        StopButton.IsEnabled = running && stopping == null;
        SystemProxyButton.IsEnabled = stopping == null;
        StartButton.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        StopButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (initialized) UpdateConnectionUi(refreshRouting: true);
    }
    private void StartCapture(object s, RoutedEventArgs e) => Run(() =>
    {
        StartListener();
        UpdateCapture();
    });
    private async void StopCapture(object s, RoutedEventArgs e)
    {
        if (stopping != null || !session.Running) return;
        StopButton.IsEnabled = SystemProxyButton.IsEnabled = false;
        stopping = session.StopAsync();
        try { await Guard(() => stopping); }
        finally { stopping = null; UpdateCapture(); }
    }
    private void MinimizeClicked(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void MaximizeClicked(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
    private void CloseClicked(object sender, RoutedEventArgs e) => Close();

    private async void OnClosing(object? sender,CancelEventArgs e)
    {
        e.Cancel = true;
        if (closing) return;
        RememberUrlSearch();
        closing = true;
        foreach (var workspace in WorkTabs.Items.OfType<TabItem>().Select(tab => tab.Tag).OfType<IDisposable>())
            workspace.Dispose();
        mcpStop?.Cancel();
        journalSizeTimer.Stop();
        IsEnabled = false;
        SavePreferences();
        urlSearchTimer.Stop();
        await System.Windows.Threading.Dispatcher.Yield();
        try
        {
            try { if (stopping != null) await stopping; }
            finally { await session.DisposeAsync(); }
        }
        catch(Exception ex){Ui.Error(this,ex.Message);}
        Closing -= OnClosing;
        Close();
    }

    private void JournalAutoScrollClicked(object sender, RoutedEventArgs e)
    {
        SavePreferences();
        if (JournalAutoScroll.IsChecked == true && entries.LastOrDefault(item => view.Contains(item)) is { } latest)
            Journal.ScrollIntoView(latest);
    }

    private void RefreshEntries()
    {
        if (closing) return;
        bool wasEmpty = entries.Count == 0;
        bool follow = JournalAutoScroll.IsChecked == true;
        var scroll = Journal.Template?.FindName("DG_ScrollViewer", Journal) as ScrollViewer;
        int topIndex = (int)(scroll?.VerticalOffset ?? 0);
        var anchor = !follow && scroll != null && topIndex < Journal.Items.Count ? Journal.Items[topIndex] : null;
        Exchange? newest = null;
        var changes=session.TakeViewChanges();
        var removed=changes.Removed;
        if (changes.Reset && entries.Count>0)
        {
            var ids=changes.Added.Select(x=>x.Id).ToHashSet();
            removed=displayedRows.Keys.Where(id=>!ids.Contains(id)).ToArray();
        }
        var selected=Selected;
        var bulkRemoval=removed.Length>=256 ? removed.ToHashSet() : null;
        if (changes.Reset && changes.Added.Length==0)
        {
            entries.Clear(); displayedRows.Clear(); hostCounts.Clear(); applicationCounts.Clear(); pinnedTrees.Clear();
            bulkRemoval=null;
        }
        else foreach (long id in removed)
        {
            if (!displayedRows.Remove(id,out var old)) continue;
            TrackPinnedPath(old,-1);
            TrackCount(hostCounts,old.Host,-1);
            TrackCount(applicationCounts,old.Source,-1);
            if (bulkRemoval==null) entries.Remove(old);
        }
        var batch=new List<Exchange>();
        foreach(var item in changes.Added) if(displayedRows.TryAdd(item.Id,item))
        {
            item.Alias = ResolveAlias(item);
            item.EndpointColor = endpointColors.GetValueOrDefault(item.EndpointKey, "");
            batch.Add(item);
            TrackCount(hostCounts,item.Host,1);
            TrackCount(applicationCounts,item.Source,1);
            TrackPinnedPath(item, 1);
            if (follow && Filter(item)) newest = item;
        }
        entries.AddBatch(batch,bulkRemoval);
        if ((batch.Count>=256 || bulkRemoval!=null) && selected!=null && view.Contains(selected)) Journal.SelectedItem=selected;
        RefreshHosts();
        RefreshApplications();
        if (wasEmpty && Selected == null && !view.IsEmpty) Journal.SelectedIndex = 0;
        if (newest != null) Journal.ScrollIntoView(newest);
        else if (anchor != null && scroll != null)
        {
            int index = Journal.Items.IndexOf(anchor);
            if (index >= 0 && index != topIndex) scroll.ScrollToVerticalOffset(index);
        }
        UpdateJournalView();
        if (initialized) UpdateConnectionUi();
    }
    private static void TrackCount<TKey>(Dictionary<TKey,int> counts,TKey key,int delta) where TKey : notnull
    {
        int count=counts.GetValueOrDefault(key)+delta;
        if (count==0) counts.Remove(key); else counts[key]=count;
    }
    private bool Filter(object obj)
    {
        try { return obj is Exchange entry && MatchesJournalView(entry, appliedUrlSearch, selectedHosts,
            selectedPaths, selectedApplications, methodPaused ? null : journalMethod, statusPaused ? 0 : journalStatusClass, filterGroups); }
        catch (JournalEntryExpiredException) { return false; }
    }

    private static bool MatchesJournalView(Exchange entry, string search, HashSet<string> hosts, Dictionary<string, string> paths,
        HashSet<JournalSource> applications, string? method, int status, FilterGroup[] groups) =>
        entry.UrlContains(search)
        && MatchesHostSelection(entry, hosts, paths)
        && (applications.Count == 0 || applications.Contains(entry.Source))
        && MatchJournalFilters(entry, method, status, groups);
    private void UrlSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!initialized || closing) return;
        urlSearchTimer.Stop();
        UpdateClearFilterButton();
        if (!string.Equals(Search.Text, appliedUrlSearch, StringComparison.OrdinalIgnoreCase))
            urlSearchTimer.Start();
    }
    private void ClearUrlSearchClicked(object sender, RoutedEventArgs e)
    {
        Search.Clear();
        if (appliedUrlSearch.Length != 0) ApplyUrlSearch();
        Search.Focus();
    }
    private void ApplyUrlSearch()
    {
        urlSearchTimer.Stop();
        appliedUrlSearch = Search.Text;
        view.Refresh();
        UpdateJournalView();
    }
    private void UpdateJournalView()
    {
        int visible = Journal.Items.Count;
        UpdateClearFilterButton();
        CountLabel.Text = visible == entries.Count ? $"Записей: {visible}" : $"Показано {visible} из {entries.Count}";
        FilteredEmpty.Visibility = entries.Count > 0 && visible == 0 ? Visibility.Visible : Visibility.Collapsed;
        SetInspectorVisibility();
    }
    private void UpdateJournalSize()
    {
        long? bytes;
        try
        {
            var wal = new FileInfo(session.JournalPath + "-wal");
            bytes = new FileInfo(session.JournalPath).Length + (wal.Exists ? wal.Length : 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { bytes=null; }
        int limit=session.JournalLimits.Megabytes;
        if (displayedJournalSize==(bytes,limit)) return;
        displayedJournalSize=(bytes,limit);
        var culture=System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
        var used=bytes.HasValue ? (bytes.Value/1_000_000m).ToString("N2",culture) : "—";
        JournalSizeLabel.Text=$"{used} / {limit.ToString("N0",culture)} МБ";
        JournalSizeLabel.ToolTip=bytes.HasValue
            ? $"Журнал на диске: {bytes.Value.ToString("N0",culture)} байт. Лимит: {limit} МБ.\nНастройки → Общие… → Журнал на диске"
            : "Размер файла журнала временно недоступен.";
    }
    private void UpdateClearFilterButton() => ClearJournalFiltersButton.IsEnabled =
        Search.Text.Length > 0 || appliedUrlSearch.Length > 0 || FilterTags.HasItems;

    private void ResetFilters(object sender, RoutedEventArgs e)
    {
        selectedHosts.Clear();
        selectedPaths.Clear();
        selectedApplications.Clear();
        RefreshApplications();
        SyncHostSelection();
        ClearJournalFilters(sender, e);
    }
    private void ClearJournalFilters(object sender, RoutedEventArgs e)
    {
        ClearJournalConditions();
        Search.Clear();
        ApplyUrlSearch();
        SavePreferences();
    }
    private sealed record HostItem(string Label, string? Value, string? Path = null, int Depth = 0, bool Expandable = false, bool Expanded = false, bool Pinned = false)
    {
        public Thickness Indent => new(Math.Min(Depth, 12) * 12, 0, 0, 0);
        public Visibility ToggleVisibility => Expandable ? Visibility.Visible : Value is { Length: > 0 } ? Visibility.Hidden : Visibility.Collapsed;
        public bool IsHost => Value is { Length: > 0 } && Path == null;
        public string PinHint => (Pinned ? "Открепить " : "Закрепить ") + Value;
        public string RemoveHint => "Снять выбор: " + Label;
        public string? Hint => Value + Path;
        public string ToggleHint => (Expanded ? "Свернуть " : "Развернуть ") + Label;
        public override string ToString() => Label;
    }
    private void HostSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!initialized) return;
        ClearHostSearch.Visibility = HostSearch.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RefreshHosts();
    }
    private void ClearHostSearchClicked(object sender, RoutedEventArgs e)
    {
        HostSearch.Clear();
        HostSearch.Focus();
    }
    private void RefreshHosts()
    {
        var query = HostSearch.Text.Trim();
        bool Matches(string host) => host.Contains(query, StringComparison.OrdinalIgnoreCase);
        var all = hostCounts.Keys.Concat(pinnedHosts).Concat(selectedHosts)
            .Where(h => h.Length > 0 && Matches(h)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        var updated=new List<HostItem>{new("Все хосты","")};
        foreach (var host in all)
            if (pinnedHosts.Contains(host)) AddPinnedHost(updated, host);
            else updated.Add(new HostItem(host, host));
        if (query.Length > 0 && updated.Count == 1) updated.Add(new("Совпадений нет", null));
        if (Hosts.Items.Cast<HostItem>().SequenceEqual(updated)) return;
        syncingHosts = true;
        try { Hosts.ItemsSource = updated; }
        finally { syncingHosts = false; }
        SyncHostSelection();
    }
    private void SyncHostSelection()
    {
        var chips = selectedHosts.Order(StringComparer.OrdinalIgnoreCase)
            .Select(host => new HostItem(host + selectedPaths.GetValueOrDefault(host), host)).ToArray();
        if (!HostChips.Items.Cast<HostItem>().SequenceEqual(chips)) HostChips.ItemsSource = chips;
        HostChipArea.Visibility = chips.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        HostSelectionCount.Text = chips.Length > 0 ? $"Выбрано · {chips.Length}" : "";
        HostSelectionCount.ToolTip = $"Выбрано хостов: {selectedHosts.Count}";
        syncingHosts = true;
        try
        {
            Hosts.SelectedItems.Clear();
            foreach (HostItem item in Hosts.Items)
                if (item.Value is string value && (value.Length == 0 ? selectedHosts.Count == 0 :
                    selectedHosts.Contains(value) && item.Path == selectedPaths.GetValueOrDefault(value)))
                    Hosts.SelectedItems.Add(item);
        }
        finally { syncingHosts = false; }
    }
    private void HostSelected(object s,SelectionChangedEventArgs e)
    {
        if (syncingHosts) return;
        if (e.AddedItems.OfType<HostItem>().Any(item => item.Value == ""))
        {
            selectedHosts.Clear();
            selectedPaths.Clear();
        }
        else
        {
            foreach (HostItem item in e.RemovedItems)
                if (item.Value is { Length: > 0 } removed) { selectedHosts.Remove(removed); selectedPaths.Remove(removed); }
            foreach (HostItem item in e.AddedItems)
                if (item.Value is { Length: > 0 } added)
                {
                    selectedHosts.Add(added);
                    if (item.Path != null) selectedPaths[added] = item.Path;
                    else selectedPaths.Remove(added);
                }
        }
        SyncHostSelection();
        if(initialized){view.Refresh();UpdateJournalView();}
    }
    private void HostMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Right &&
            ItemsControl.ContainerFromElement(Hosts, e.OriginalSource as DependencyObject) is ListBoxItem)
            e.Handled = true;
    }

    private void RemoveHostChip(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is not HostItem { Value: string host }) return;
        selectedHosts.Remove(host);
        selectedPaths.Remove(host);
        SyncHostSelection();
        RefreshHosts();
        view.Refresh();
        UpdateJournalView();
        HostSearch.Focus();
    }

    private void PinHostClick(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is HostItem { Value: string host }) ToggleHostPin(host);
    }

    private void ToggleHostPin(string host)
    {
        if (pinnedHosts.Remove(host))
        {
            pinnedTrees.Remove(host);
            selectedPaths.Remove(host);
            expandedBranches.RemoveWhere(key => key.Host.Equals(host, StringComparison.OrdinalIgnoreCase));
        }
        else pinnedHosts.Add(host);
        RefreshHosts(); view.Refresh(); UpdateJournalView(); SavePreferences();
    }

    private void HostMenu(object s,MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Right) return;
        var item=ItemsControl.ContainerFromElement(Hosts,e.OriginalSource as DependencyObject) as ListBoxItem;
        if(item?.Content is not HostItem {Value:{Length:>0} host})return;
        e.Handled = true;
        var menu = new ContextMenu { PlacementTarget = item, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        AddMenu(menu,IconKind.Pin,pinnedHosts.Contains(host)?"Открепить хост":"Закрепить хост",()=>ToggleHostPin(host));
        menu.Items.Add(new Separator());
        AddMenu(menu, IconKind.Eye, "Добавить в список включения", () => SetJournalHost(host, true));
        AddMenu(menu, IconKind.EyeOff, "Добавить в список исключения", () => SetJournalHost(host, false));
        menu.Items.Add(new Separator());
        bool decrypt = session.InspectHosts.Contains(host.Trim('[', ']'));
        AddMenu(menu, decrypt ? IconKind.Lock : IconKind.Unlock,
            decrypt ? "Выключить расшифровку HTTPS" : "Включить расшифровку HTTPS",
            () => Run(() => session.SetInspectHost(host, !decrypt)));
        item.ContextMenu = menu;
        menu.Closed += (_, _) => { if (item.ContextMenu == menu) item.ContextMenu = null; };
        menu.IsOpen = true;
    }
    private void ArrangeLayout()
    {
        var g=ContentArea; g.RowDefinitions.Clear();g.ColumnDefinitions.Clear();
        if(side)
        {
            foreach(var size in new[]{new GridLength(1,GridUnitType.Star),new GridLength(5),new GridLength(1.25,GridUnitType.Star)})g.ColumnDefinitions.Add(new ColumnDefinition{Width=size});
        }
        else
        {
            foreach(var size in new[]{new GridLength(1.1,GridUnitType.Star),new GridLength(5),new GridLength(1,GridUnitType.Star)})g.RowDefinitions.Add(new RowDefinition{Height=size});
        }
        Grid.SetRow(Divider,side?0:1);Grid.SetRow(Inspector,side?0:2);
        Grid.SetColumn(Divider,side?1:0);Grid.SetColumn(Inspector,side?2:0);
        Divider.ResizeDirection=side?GridResizeDirection.Columns:GridResizeDirection.Rows;
        Divider.ResizeBehavior=GridResizeBehavior.PreviousAndNext;
        LayoutButton.Content=side?"Детали снизу":"Детали справа";
        IconGlyph.SetKind(LayoutButton, side ? IconKind.LayoutBottom : IconKind.LayoutRight);
        SetInspectorVisibility();
    }
    private void SetInspectorVisibility()
    {
        bool show = Selected != null;
        Inspector.Visibility = Divider.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRowSpan(JournalRegion, !side && !show ? 3 : 1);
        Grid.SetColumnSpan(JournalRegion, side && !show ? 3 : 1);
        SelectedMapButton.IsEnabled = show && !Selected!.IsTunnel && Selected.Socket == null && Selected.Request.Method!="WSS";
    }
    private void ToggleLayout(object s,RoutedEventArgs e)
    {
        side=!side; ArrangeLayout();
        Run(() => File.WriteAllText(Path.Combine(directory,"journal-layout.txt"), side ? "right" : "bottom"));
    }
    internal static string HeaderText(Packet p)=>string.Join(Environment.NewLine,p.Headers.Select(h=>$"{h.Name}: {h.Value}"));
    private void SelectionChanged(object s,SelectionChangedEventArgs e)
    {
        var x=Selected;
        try { selectedDetails=x?.RetainDetails(); }
        catch (JournalEntryExpiredException) { Journal.SelectedItem=null; return; }
        queryResult.Clear();SetInspectorVisibility();
        ExchangeTitle.Text=x is null?"Выберите запрос в журнале":$"#{x.Id}   {x.Request.Method}   {x.Response.Status}   {x.Request.Url}   {x.Note}" + (x.ParentId is long id ? $"   · исходный #{id}" : "");
        reqHeaders.Text=x==null?"":HeaderText(x.Request);resHeaders.Text=x==null?"":HeaderText(x.Response);
        reqQuery.Text=x!=null && Uri.TryCreate(x.Request.Url,UriKind.Absolute,out var u)?string.Join(Environment.NewLine,ParseQuery(u).Select(pair=>$"{pair.Key} = {pair.Value}")):"";
        reqBody.Text=x==null?"":Body(x.Request,x.RequestTruncated,x.IsTunnel);
        bool image = x != null && !x.IsTunnel && x.Socket == null && HttpInspectorData.IsImageResponse(x);
        resBody.Text=x==null?"":image?"Изображение доступно на вкладке «Изображение».":Body(x.Response,x.ResponseTruncated,x.IsTunnel);
        SelectSocket(x?.Socket);
        SelectImage(image ? x : null);
    }
    private static string Body(Packet p,bool truncated,bool tunnel)=>
        tunnel?"Содержимое скрыто TLS-туннелем.":(truncated?"Тело усечено лимитом журнала."+Environment.NewLine:"")+Ui.PrettyBody(p.Text);
    internal static List<KeyValuePair<string,string>> ParseQuery(Uri uri)=>uri.Query.TrimStart('?').Split('&',StringSplitOptions.RemoveEmptyEntries)
        .Select(p=>p.Split('=',2)).Select(p=>KeyValuePair.Create(System.Net.WebUtility.UrlDecode(p[0]),System.Net.WebUtility.UrlDecode(p.ElementAtOrDefault(1)??""))).ToList();
    private void OpenEntry(Exchange x)
    {
        RefreshEntries();
        if(!view.Contains(x)){Feedback.Text="Запись скрыта фильтрами журнала.";return;}
        Journal.SelectedItem=entries.FirstOrDefault(e=>e.Id==x.Id);if(Journal.SelectedItem!=null)Journal.ScrollIntoView(Journal.SelectedItem);
    }
    private void ExportAll(object s,RoutedEventArgs e)=>Export(session.Snapshot());
    private void Export(IEnumerable<Exchange> items)
    {
        var dialog=new SaveFileDialog{Filter="HTTP Archive (*.har)|*.har",FileName="tracedesk.har"};
        if(dialog.ShowDialog(this)==true)Run(()=>
        {
            string temp = dialog.FileName+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                using (var output = File.Create(temp)) CaptureTools.WriteHar(output,items);
                File.Move(temp,dialog.FileName,true);
            }
            finally { if(File.Exists(temp)) File.Delete(temp); }
        });
    }
}

