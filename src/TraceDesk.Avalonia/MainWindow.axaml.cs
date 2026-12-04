using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System.Collections.ObjectModel;
using System.Text.Json;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow : Window
{
    private sealed record Preferences(int Port = 8888, bool InspectorOnRight = false, bool Wrap = false, bool AutoScroll = true);
    private static readonly FilePickerFileType HarFile = new("HTTP Archive") { Patterns = ["*.har"] };
    private const string UnknownApplication = "Источник неизвестен";
    private static readonly Geometry PlayIcon = Geometry.Parse("M7,4.5 L20,12 7,19.5 Z");
    private static readonly Geometry StopIcon = Geometry.Parse("M6,5.5 H18 V18.5 H6 Z");
    private static readonly Geometry RightLayoutIcon = Geometry.Parse("M3,4.5 H21 V19.5 H3 Z M14,4.5 V19.5");
    private static readonly Geometry BottomLayoutIcon = Geometry.Parse("M3,4.5 H21 V19.5 H3 Z M3,13 H21");
    private readonly string directory;
    private readonly TraceSession session;
    private readonly SystemProxyConnection? systemProxy;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Dictionary<long, Exchange> entries = [];
    private readonly Dictionary<string, int> hostCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> appCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> applications = new(StringComparer.OrdinalIgnoreCase);
    private JournalView visibleEntries = new([]);
    private CancellationTokenSource? filterWork;
    private HashSet<long>? filterUpdates;
    private bool refreshing;
    private Preferences settings = new();
    private GridLength sidebarWidth = new(190);
    private object? selectedDetails;
    private Task? captureTransition;
    private bool ready;
    private bool closing;
    private bool disposed;
    private readonly bool productionProfile;

    public MainWindow() : this(App.DataDirectory, SystemProxyConnection.Create(App.ProfileDirectory))
    {
        productionProfile = true;
        if (App.ResourceWarning is { } warning) Feedback.Text = warning;
    }

    internal MainWindow(string dataDirectory, SystemProxyConnection? systemProxy)
    {
        InitializeComponent();
        directory = dataDirectory;
        this.systemProxy = systemProxy;
        using var icon = typeof(App).Assembly.GetManifestResourceStream("TraceDesk.WindowIcon");
        if (icon != null && !OperatingSystem.IsMacOS()) Icon = new WindowIcon(icon);
        if (OperatingSystem.IsWindows())
        {
            ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
            ExtendClientAreaTitleBarHeightHint = 32;
            ExtendClientAreaToDecorationsHint = true;
            if (icon != null)
            {
                icon.Position = 0;
                CaptionIcon.Source = new Bitmap(icon);
            }
            Opened += (_, _) =>
            {
                CaptionBrand.IsVisible = CaptionDragArea.IsVisible = CaptionButtons.IsVisible = IsExtendedIntoWindowDecorations;
                UpdateCaptionMaximizeButton();
            };
            PropertyChanged += (_, change) =>
            {
                if (change.Property == WindowStateProperty || change.Property == CanResizeProperty)
                    UpdateCaptionMaximizeButton();
            };
        }
        bool newJournal = !File.Exists(Path.Combine(directory, "journal.sqlite"));
        session = new TraceSession(directory, backgroundIndex: !newJournal);
        if (newJournal)
            Run(() =>
            {
                string path = Path.Combine(directory, "journal-limits.json");
                if (File.Exists(path) && JsonSerializer.Deserialize<JournalLimits>(File.ReadAllText(path)) is { } limits)
                    session.ConfigureJournal(limits);
            });
        session.JournalWriteFailed += OnJournalError;
        LoadPreferences();

        ThemeMenu.ItemsSource = App.Themes.Select(theme =>
        {
            var item = new MenuItem { Header = theme.Label };
            item.Click += (_, _) => Run(() =>
            {
                ((App)Application.Current!).ApplyTheme(theme.Key);
                File.WriteAllText(Path.Combine(directory, "theme.txt"), theme.Key);
                UpdateCaptureStatus();
                ApplyFilters();
                comparisonPage?.UpdatePalette();
            });
            return item;
        }).ToArray();

        RequestInspector.Configure(false);
        ResponseInspector.Configure(true);
        Journal.ContextMenu = CreateJournalMenu();
        StartJournalActions();
        StartRuleTools();
        Journal.AddHandler(KeyDownEvent, JournalShortcuts, RoutingStrategies.Tunnel);
        MethodFilter.ItemsSource = new[] { "Все методы", "GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "CONNECT", "WSS" };
        StatusFilter.ItemsSource = new[] { "Все статусы", "1xx", "2xx", "3xx", "4xx", "5xx" };
        StartJournalConfiguration();
        AutoScroll.IsChecked = settings.AutoScroll;
        AutoScroll.IsCheckedChanged += (_, _) => SavePreferences();
        UpdateWrap();
        UpdateCaptureStatus();

        timer.Tick += (_, _) =>
        {
            RefreshJournal();
            ResponseInspector.RefreshSocket();
        };
        ready = true;
        RefreshJournal();
        ArrangeInspector();
        timer.Start();
        Closing += CloseSession;
    }

    private void CaptionPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
        if (e.ClickCount == 2 && CanResize)
            ToggleMaximizedWindow(this, e);
        else
            BeginMoveDrag(e);
        e.Handled = true;
    }

    private void MinimizeWindow(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void ToggleMaximizedWindow(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseWindow(object? sender, RoutedEventArgs e) => Close();

    private void UpdateCaptionMaximizeButton()
    {
        bool maximized = WindowState == WindowState.Maximized;
        string label = maximized ? "Восстановить размер окна" : "Развернуть окно";
        CaptionMaximizeIcon.Kind = maximized ? "RestoreSize" : "Maximize";
        CaptionMaximizeButton.IsEnabled = CanResize || maximized;
        ToolTip.SetTip(CaptionMaximizeButton, label);
        AutomationProperties.SetName(CaptionMaximizeButton, label);
    }

    private void LoadPreferences()
    {
        try
        {
            string path = Path.Combine(directory, "window.json");
            if (File.Exists(path) && JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path)) is { } saved
                && saved.Port is >= 1 and <= 65535)
                settings = saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Feedback.Text = ex.Message;
        }
    }

    private void SavePreferences() => Run(() =>
    {
        settings = settings with { AutoScroll = AutoScroll.IsChecked == true };
        var path = Path.Combine(directory, "window.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(settings));
        File.Move(path + ".tmp", path, true);
    });

    private async void CloseSession(object? sender, WindowClosingEventArgs e)
    {
        if (disposed) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        await Task.Yield();
        try
        {
            if (captureTransition != null) await captureTransition;
            await RestoreOwnedSystemProxy();
        }
        catch (Exception ex)
        {
            Feedback.Text = ex.Message;
            bool exit = await Dialog("Восстановление системного прокси", new TextBlock
            {
                Text = $"Не удалось восстановить прежние настройки. {ex.Message}\n\nПри выходе их можно будет восстановить кнопкой «Восстановить прокси» при следующем запуске.",
                TextWrapping = TextWrapping.Wrap, MaxWidth = 460
            }, "Закрыть TraceDesk");
            if (!exit)
            {
                closing = false;
                return;
            }
        }
        timer.Stop();
        filterWork?.Cancel();
        urlDebounce.Stop();
        StopRuleTools();
        foreach (var tab in workTabs.ToArray()) CloseWorkspace(tab.Page);
        Journal.ItemsSource = null;
        selectedDetails = null;
        session.JournalWriteFailed -= OnJournalError;
        try
        {
            await StopMcpJournal();
            await session.DisposeAsync();
        }
        catch (Exception ex) { Feedback.Text = ex.Message; }
        finally
        {
            systemProxy?.Dispose();
            disposed = true;
            Close();
        }
    }

    private void OnJournalError(string message) => Dispatcher.UIThread.Post(() => Feedback.Text = message);

    private void Run(Action operation)
    {
        try { operation(); }
        catch (Exception ex) { Feedback.Text = ex.Message; }
    }

    private async void ToggleCapture(object? sender, RoutedEventArgs e) => await RunCaptureAction(async () =>
    {
        if (session.Running)
        {
            await RestoreOwnedSystemProxy();
            await session.StopAsync();
        }
        else session.Start(settings.Port);
    });

    private async Task RunCaptureAction(Func<Task> action)
    {
        if (closing || captureTransition != null) return;
        captureTransition = ChangeCapture(action);
        try { await captureTransition; }
        finally { captureTransition = null; }
    }

    private async Task ChangeCapture(Func<Task> action)
    {
        CaptureButton.IsEnabled = SystemProxyButton.IsEnabled = false;
        try
        {
            Feedback.Text = "";
            await action();
        }
        catch (Exception ex) { Feedback.Text = ex.Message; }
        finally
        {
            UpdateCaptureStatus();
            CaptureButton.IsEnabled = SystemProxyButton.IsEnabled = true;
        }
    }

    private string Address => $"127.0.0.1:{(session.Running ? session.Port : settings.Port)}";

    private void UpdateCaptureStatus()
    {
        bool running = session.Running;
        string label = running ? "Остановить захват" : "Начать захват";
        CaptureLabel.Text = label;
        CaptureIcon.Data = running ? StopIcon : PlayIcon;
        AutomationProperties.SetName(CaptureButton, label);
        CaptureButton.Classes.Set("primary", !running);
        CaptureState.Text = running ? "Захват включён" : "Захват остановлен";
        CaptureLight.Fill = Application.Current!.Resources[running ? "Live" : "Muted"] as IBrush;
        Listener.Content = Address;
        UpdateHttpsState();
        UpdateSystemProxyState();
    }

    private async void RefreshJournal()
    {
        if (refreshing || closing || !session.IndexReady.IsCompleted) return;
        if (session.IndexReady.IsFaulted)
        {
            Feedback.Text = session.IndexReady.Exception!.GetBaseException().Message;
            return;
        }
        var changes = session.TakeViewChanges();
        if (!changes.Reset && changes.Added.Length == 0 && changes.Removed.Length == 0) return;
        refreshing = true;
        try
        {
            bool sourcesChanged = changes.Reset;
            if (changes.Reset)
            {
                filterWork?.Cancel();
                entries.Clear();
                hostCounts.Clear();
                appCounts.Clear();
            }

            foreach (long id in changes.Removed)
                if (entries.Remove(id, out var item))
                {
                    filterUpdates?.Add(id);
                    visibleEntries.RemoveSorted(item);
                    sourcesChanged |= TrackSource(item, -1);
                }
            int processed = 0;
            foreach (var item in changes.Added)
            {
                filterUpdates?.Add(item.Id);
                if (entries.TryGetValue(item.Id, out var previous))
                {
                    visibleEntries.RemoveSorted(previous);
                    sourcesChanged |= TrackSource(previous, -1);
                }
                entries[item.Id] = item;
                ApplyAlias(item);
                sourcesChanged |= TrackSource(item, 1);
                if (changes.Reset && ++processed % 512 == 0)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                    if (closing) return;
                }
            }

            if (changes.Reset) ApplyFilters();
            else
            {
                var matches = CreateFilter();
                foreach (var item in changes.Added.Where(matches))
                    visibleEntries.InsertSorted(item);
                UpdateCounts();
            }
            if (sourcesChanged || openedPaths.Count > 0) RefreshSources();
            if (AutoScroll.IsChecked == true && changes.Added.Length > 0 && visibleEntries.FirstOrDefault() is { } latest)
                Journal.ScrollIntoView(latest, null);
        }
        finally { refreshing = false; }
    }

    private bool TrackSource(Exchange item, int delta) =>
        ChangeCount(hostCounts, item.Host, delta) | ChangeCount(appCounts, item.ClientApplication ?? UnknownApplication, delta);

    private static bool ChangeCount(Dictionary<string, int> counts, string key, int delta)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        int previous = counts.GetValueOrDefault(key);
        int next = previous + delta;
        if (next == 0) counts.Remove(key);
        else counts[key] = next;
        return previous == 0 || next == 0;
    }

    private Func<Exchange, bool> CreateFilter()
    {
        var hostNames = new HashSet<string>(hosts, hosts.Comparer);
        var paths = selectedPaths.ToArray();
        var apps = new HashSet<string>(applications, applications.Comparer);
        var groups = filterGroups;
        string? method = MethodFilter.SelectedIndex > 0 ? MethodFilter.SelectedItem as string : null;
        int status = StatusFilter.SelectedIndex;
        string search = UrlSearch.Text?.Trim() ?? "";
        return item =>
        {
            try
            {
                return (hostNames.Count == 0 && paths.Length == 0 || hostNames.Contains(item.Host) ||
                    paths.Any(path => path.Host.Equals(item.Host, StringComparison.OrdinalIgnoreCase) &&
                        (item.Path == path.Path || item.Path.StartsWith(path.Path + "/", StringComparison.Ordinal)))) &&
                    (apps.Count == 0 || apps.Contains(item.ClientApplication ?? UnknownApplication)) &&
                    (method == null || method == item.Request.Method ||
                        method == "WSS" && item.Socket != null) &&
                    (status <= 0 || status == item.StatusClass) &&
                    (search.Length == 0 || item.UrlContains(search)) &&
                    groups.All(group => group.Matches(item));
            }
            catch (JournalEntryExpiredException) { return false; }
        };
    }

    private async void ApplyFilters()
    {
        if (!ready || closing) return;
        filterWork?.Cancel();
        using var operation = new CancellationTokenSource();
        filterWork = operation;
        var updates = filterUpdates = new HashSet<long>();
        var matches = CreateFilter();
        var snapshot = entries.Values.ToArray();
        var token = operation.Token;
        JournalView Build()
        {
            var result = new List<Exchange>();
            foreach (var item in snapshot)
            {
                token.ThrowIfCancellationRequested();
                if (matches(item)) result.Add(item);
            }
            result.Sort(JournalView.Order);
            return new JournalView(result);
        }
        try
        {
            var view = snapshot.Length > 512 ? await Task.Run(Build, token) : Build();
            if (token.IsCancellationRequested || closing) return;
            if (updates.Count > 0)
            {
                view = new JournalView(view.Where(row => !updates.Contains(row.Id)));
                foreach (long id in updates)
                    if (entries.TryGetValue(id, out var added) && matches(added)) view.InsertSorted(added);
            }
            var selected = Journal.SelectedItems.OfType<Exchange>().ToArray();
            visibleEntries = view;
            Journal.ItemsSource = view;
            foreach (var row in selected)
                if (view.ContainsSorted(row)) Journal.SelectedItems.Add(row);
            UpdateCounts();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) Feedback.Text = ex.Message; }
        finally
        {
            if (ReferenceEquals(filterWork, operation)) { filterWork = null; filterUpdates = null; }
        }
    }

    private void UpdateCounts()
    {
        CountLabel.Text = $"Показано {visibleEntries.Count:N0} из {entries.Count:N0}";
        EmptyJournal.Text = entries.Count == 0 ? "Журнал пока пуст" : "Нет запросов с такими фильтрами";
        EmptyJournal.IsVisible = visibleEntries.Count == 0;
        long length = FileLength(session.JournalPath) + FileLength(session.JournalPath + "-wal");
        SizeLabel.Text = $"{JournalFormat.FormatBytes(length)} / {session.JournalLimits.Megabytes:N0} МБ";
    }

    private static long FileLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (FileNotFoundException) { return 0; }
    }

    private void RefreshSources()
    {
        if (!ready) return;
        PopulateHosts();
        PopulateApplications();
        Applications.IsVisible = appCounts.Count != 0 || applications.Count != 0;
    }

    private void PopulateApplications()
    {
        var panel = ApplicationChoices;
        var selection = applications;
        panel.Children.Clear();
        var all = appCounts.Keys.Concat(selection).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => item, StringComparer.OrdinalIgnoreCase).ToArray();
        if (selection.Count > 0) AddGroup("Выбранные", all.Where(selection.Contains));
        AddGroup("В журнале", all.Where(item => !selection.Contains(item)));

        void AddGroup(string label, IEnumerable<string> sources)
        {
            var group = sources.ToArray();
            if (group.Length == 0) return;
            panel.Children.Add(new TextBlock { Text = label, Classes = { "muted" }, FontSize = 11, Margin = new Thickness(5, 6, 0, 0) });
            foreach (string source in group)
            {
                var name = new TextBlock { Text = source, TextTrimming = TextTrimming.CharacterEllipsis };
                var choice = new CheckBox { Content = name, IsChecked = selection.Contains(source), MinHeight = 29 };
                ToolTip.SetTip(choice, source);
                choice.IsCheckedChanged += (_, _) =>
                {
                    if (choice.IsChecked == true) selection.Add(source);
                    else selection.Remove(source);
                    ApplyFilters();
                    Dispatcher.UIThread.Post(RefreshSources, DispatcherPriority.Background);
                };
                panel.Children.Add(choice);
            }
        }
    }

    private void HostSearchChanged(object? sender, TextChangedEventArgs e) => RefreshSources();
    private void UrlSearchChanged(object? sender, TextChangedEventArgs e) => ScheduleUrlSearch();
    private void ClearUrlSearch(object? sender, RoutedEventArgs e) => UrlSearch.Clear();
    private void SimpleFilterChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!ready || loadingFilters) return;
        FinishFilterChange();
    }

    private void ClearSimpleFilters(object? sender, RoutedEventArgs e)
    {
        MethodFilter.SelectedIndex = StatusFilter.SelectedIndex = 0;
        filterGroups = [];
        UrlSearch.Clear();
        FinishFilterChange();
    }

    private void ClearHosts(object? sender, RoutedEventArgs e)
    {
        hosts.Clear();
        selectedPaths.Clear();
        ApplyFilters();
        RefreshSources();
    }

    private void ToggleSidebar(object? sender, RoutedEventArgs e)
    {
        var frame = (Grid)HostSidebar.Parent!;
        bool collapse = HostSearch.IsVisible;
        if (collapse) sidebarWidth = frame.ColumnDefinitions[0].Width;
        frame.ColumnDefinitions[0].Width = collapse ? new GridLength(42) : sidebarWidth;
        HostHeading.IsVisible = HostSearch.IsVisible = SourcesScroll.IsVisible = SidebarSplitter.IsVisible = !collapse;
        HostToggle.Content = collapse ? "›" : "‹";
        string label = collapse ? "Развернуть панель хостов" : "Свернуть панель хостов";
        ToolTip.SetTip(HostToggle, label);
        AutomationProperties.SetName(HostToggle, label);
    }

    private void JournalSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!ready || closing) return;
        var entry = Journal.SelectedItem as Exchange;
        try
        {
            selectedDetails = null;
            ExchangeTitle.Text = entry is null ? "" : $"#{entry.Id}   {entry.Request.Method}   {entry.Response.Status}   {entry.Request.Url}";
            ToolTip.SetTip(ExchangeTitle, ExchangeTitle.Text);
            RequestInspector.Show(entry);
            ResponseInspector.Show(entry);
        }
        catch (JournalEntryExpiredException) { Journal.SelectedItem = null; }
        ArrangeInspector();
    }

    private void ToggleLayout(object? sender, RoutedEventArgs e)
    {
        settings = settings with { InspectorOnRight = !settings.InspectorOnRight };
        ArrangeInspector();
        SavePreferences();
    }

    private void ArrangeInspector()
    {
        bool show = Journal.SelectedItem != null;
        SelectedMapButton.IsVisible = Journal.SelectedItem is Exchange entry && CanSeedRule(entry);
        bool right = settings.InspectorOnRight;
        bool reflow = Workspace.RowDefinitions.Count != (show && !right ? 3 : 1)
            || Workspace.ColumnDefinitions.Count != (show && right ? 3 : 1)
            || PacketRegion.RowDefinitions.Count != (right ? 3 : 1);
        string label = right ? "Детали снизу" : "Детали справа";
        LayoutMenu.Header = label;
        LayoutIcon.Data = right ? BottomLayoutIcon : RightLayoutIcon;
        ToolTip.SetTip(LayoutButton, label);
        AutomationProperties.SetName(LayoutButton, label);
        Inspector.IsVisible = InspectorSplitter.IsVisible = show;
        if (!reflow) return;

        Workspace.RowDefinitions = new RowDefinitions(show && !right ? "55*,4,45*" : "*");
        Workspace.ColumnDefinitions = new ColumnDefinitions(show && right ? "52*,4,48*" : "*");
        Grid.SetRow(InspectorSplitter, show && !right ? 1 : 0);
        Grid.SetColumn(InspectorSplitter, show && right ? 1 : 0);
        Grid.SetRow(Inspector, show && !right ? 2 : 0);
        Grid.SetColumn(Inspector, show && right ? 2 : 0);
        InspectorSplitter.ResizeDirection = right ? GridResizeDirection.Columns : GridResizeDirection.Rows;
        InspectorSplitter.ResizeBehavior = GridResizeBehavior.PreviousAndNext;

        PacketRegion.RowDefinitions = new RowDefinitions(right ? "*,4,*" : "*");
        PacketRegion.ColumnDefinitions = new ColumnDefinitions(right ? "*" : "*,4,*");
        Grid.SetRow(PacketSplitter, right ? 1 : 0);
        Grid.SetColumn(PacketSplitter, right ? 0 : 1);
        Grid.SetRow(ResponseInspector, right ? 2 : 0);
        Grid.SetColumn(ResponseInspector, right ? 0 : 2);
        PacketSplitter.ResizeDirection = right ? GridResizeDirection.Rows : GridResizeDirection.Columns;
        PacketSplitter.ResizeBehavior = GridResizeBehavior.PreviousAndNext;
    }

    private void ToggleWrap(object? sender, RoutedEventArgs e)
    {
        settings = settings with { Wrap = !settings.Wrap };
        UpdateWrap();
        SavePreferences();
    }

    private void UpdateWrap()
    {
        WrapMenu.IsChecked = settings.Wrap;
        RequestInspector.SetWrap(settings.Wrap);
        ResponseInspector.SetWrap(settings.Wrap);
        if (Application.Current is { } app) app.Resources["ToolWordWrap"] = settings.Wrap;
    }

    private ContextMenu CreateJournalMenu()
    {
        var copy = new MenuItem { Header = "Копировать URL" };
        copy.Click += CopySelectedUrl;
        var delete = new MenuItem { Header = "Удалить из журнала" };
        delete.Click += (_, _) => Run(() =>
        {
            session.Remove(Journal.SelectedItems.OfType<Exchange>().Select(entry => entry.Id).ToArray());
            RefreshJournal();
        });
        var compare = new MenuItem { Header = "Добавить в сравнение", InputGesture = new KeyGesture(Key.D) };
        compare.Click += (_, _) => CompareJournalSelection(fromShortcut: false);
        var comparePair = new MenuItem { IsVisible = false };
        comparePair.Click += (_, _) =>
        {
            if (comparisonPage?.Left is { } first && Journal.SelectedItem is Exchange second && first.Id != second.Id)
                ComparePair(first, second);
        };
        var tools = CreateJournalRuleMenu();
        var commands = new List<MenuItem> { copy, compare, comparePair, tools };
        var extra = RequestCommands();
        commands.AddRange(extra.Select(command => command.Item));
        commands.Add(delete);
        var menu = new ContextMenu { ItemsSource = commands };
        menu.Opening += (_, _) =>
        {
            int count = Journal.SelectedItems.Count;
            tools.IsVisible = count == 1 && Journal.SelectedItem is Exchange toolEntry && CanSeedRule(toolEntry);
            copy.IsVisible = count > 0;
            copy.Header = count > 1 ? "Копировать URL выбранных запросов" : "Копировать URL";
            delete.IsEnabled = compare.IsEnabled = count > 0;
            delete.InputGesture = gestures.GetValueOrDefault("delete");
            compare.InputGesture = gestures.GetValueOrDefault("compare");
            compare.Header = count > 1 ? "Сравнить запросы" : "Добавить в сравнение";
            var first = comparisonPage?.Left;
            comparePair.IsVisible = count == 1 && first != null && Journal.SelectedItem is Exchange entry && entry.Id != first.Id;
            comparePair.Header = first == null ? "" : $"Сравнить с #{first.Id}";
            foreach (var command in extra) command.Item.IsVisible = command.Visible(count, Journal.SelectedItem as Exchange);
        };
        return menu;
    }

    private async void CopySelectedUrl(object? sender, RoutedEventArgs e)
    {
        await CopyText(string.Join(Environment.NewLine, Journal.SelectedItems.OfType<Exchange>().Select(entry => entry.Request.Url)));
    }

    private async void CopyAddress(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is { } clipboard)
            try { await clipboard.SetTextAsync(Address); }
            catch (Exception ex) { Feedback.Text = ex.Message; }
    }

    private async void ClearJournal(object? sender, RoutedEventArgs e)
    {
        if (entries.Count == 0) return;
        if (await Dialog("Очистить журнал", new TextBlock { Text = "Удалить все записи журнала?" }, "Очистить"))
            Run(() => { session.Clear(); RefreshJournal(); });
    }

    private async void ImportHar(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Загрузить HAR", FileTypeFilter = [HarFile], AllowMultiple = false
            });
            if (files.FirstOrDefault() is not { } file) return;
            await using var stream = await file.OpenReadAsync();
            await Task.Run(() => session.Import(JournalImport.ReadHar(stream)));
            RefreshJournal();
        }
        catch (Exception ex) { Feedback.Text = ex.Message; }
    }

    private async void ExportHar(object? sender, RoutedEventArgs e) => await ExportHarRows(null);

    private async Task ExportHarRows(Exchange[]? selected)
    {
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Экспорт HAR", SuggestedFileName = "tracedesk.har", DefaultExtension = "har", FileTypeChoices = [HarFile]
            });
            if (file is null) return;
            string path = file.TryGetLocalPath() ?? throw new IOException("Выберите локальный файл для экспорта.");
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await Task.Run(() =>
                {
                    using var archive = File.Create(temp);
                    CaptureTools.WriteHar(archive, selected ?? session.Snapshot());
                });
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception ex) { Feedback.Text = ex.Message; }
    }

    private async void ShowCaptureHelp(object? sender, RoutedEventArgs e) =>
        await Dialog("Как начать захват", new TextBlock
        {
            Text = (systemProxy == null ? "" : $"Нажмите «Подключить {systemProxy.PlatformName}» для захвата приложений с системным прокси.\n\n")
                + $"Для ручного подключения нажмите «Начать захват» и укажите {Address} в тестовом клиенте.",
            TextWrapping = TextWrapping.Wrap, MaxWidth = 420
        });

    private Task<bool> Dialog(string title, Control content, string? action = null, Window? owner = null, Func<bool>? validate = null)
    {
        var close = new Button { Content = action == null ? "Закрыть" : "Отмена", Classes = { "tool" }, IsCancel = true };
        var buttons = new StackPanel { Orientation = global::Avalonia.Layout.Orientation.Horizontal, Spacing = 6, Children = { close } };
        var dialog = new Window
        {
            Title = title, CanResize = false, MinWidth = 310, SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(14), Spacing = 12, Children = { content, buttons } }
        };
        close.Click += (_, _) => dialog.Close(false);
        if (action != null)
        {
            var confirm = new Button { Content = action, Classes = { "tool", "primary" }, IsDefault = true };
            confirm.Click += (_, _) => { if (validate?.Invoke() != false) dialog.Close(true); };
            buttons.Children.Add(confirm);
        }
        return dialog.ShowDialog<bool>(owner ?? this);
    }
}
