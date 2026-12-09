using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System.Collections.ObjectModel;
using System.Text.Json;
using TraceDesk.Core;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow : Window
{
    private sealed record Preferences(int Port = 8888, bool InspectorOnRight = false, bool Wrap = false,
        bool AutoScroll = true, TimingMode Timings = TimingMode.Basic, string? NetworkAddress = null);
    private static readonly FilePickerFileType HarFile = new("HTTP Archive") { Patterns = ["*.har"] };
    private readonly string directory;
    private readonly TraceSession session;
    private readonly SystemProxyConnection? systemProxy;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer journalSizeTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly TextBlock journalDiskSizeTip = new() { Text = "На диске: —" };
    private bool refreshingJournalSize;
    private readonly Dictionary<long, Exchange> entries = [];
    private readonly Dictionary<string, int> hostCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<JournalSource, int> appCounts = new(JournalSource.Comparer);
    private readonly HashSet<string> hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<JournalSource> applications = new(JournalSource.Comparer);
    private JournalView visibleEntries = new([]);
    private CancellationTokenSource? filterWork;
    private CancellationTokenSource? incrementalFilterWork;
    private HashSet<long>? filterUpdates;
    private bool refreshing;
    private bool reconcilingFilter;
    private bool preservingJournalSelection;
    private Preferences settings = new();
    private GridLength sidebarWidth;
    private object? selectedDetails;
    private Task? captureTransition;
    private bool ready;
    private bool closing;
    private bool disposed;
    private readonly bool productionProfile;

    public MainWindow() : this(App.DataDirectory, SystemProxyConnection.Create(App.SystemProxyDirectory))
    {
        productionProfile = true;
        if (App.ResourceWarning is { } warning) Feedback.Text = warning;
    }

    internal MainWindow(string dataDirectory, SystemProxyConnection? systemProxy)
    {
        InitializeComponent();
        sidebarWidth = JournalWorkspace.ColumnDefinitions[0].Width;
        if (OperatingSystem.IsMacOS()) SearchShortcutHint.Text = "⌘ K";
        directory = dataDirectory;
        this.systemProxy = systemProxy;
        if (OperatingSystem.IsWindows())
        {
            ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
            ExtendClientAreaTitleBarHeightHint = 44;
            ExtendClientAreaToDecorationsHint = true;
            Opened += (_, _) =>
            {
                CaptionDragArea.IsVisible = CaptionButtons.IsVisible = IsExtendedIntoWindowDecorations;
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
        session.Timings = Enum.IsDefined(settings.Timings) ? settings.Timings : TimingMode.Basic;

        var app = (App)Application.Current!;
        ThemeMenu.ItemsSource = App.Themes.Select(theme =>
        {
            var palette = App.Palettes[theme.Key];
            var swatch = new Border
            {
                Width = 15, Height = 15, CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(palette["Canvas"]), BorderThickness = new Thickness(1),
                Child = new Border { Margin = new Thickness(3), CornerRadius = new CornerRadius(5),
                    Background = new SolidColorBrush(palette["Accent"]) }
            };
            swatch.Bind(Border.BorderBrushProperty, new global::Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Line"));
            var item = new MenuItem { Header = theme.Label, Icon = swatch, ToggleType = MenuItemToggleType.CheckBox,
                Classes = { "themeChoice" } };
            item.Bind(MenuItem.IsCheckedProperty, app.GetObservable(App.CurrentThemeKeyProperty, key => key == theme.Key));
            item.Click += (_, _) => Run(() =>
            {
                app.ApplyTheme(theme.Key);
                item.SetCurrentValue(MenuItem.IsCheckedProperty, true);
                File.WriteAllText(Path.Combine(directory, "theme.txt"), theme.Key);
                UpdateCaptureStatus();
                ApplyFilters();
                comparisonPage?.UpdatePalette();
            });
            return item;
        }).ToArray();

        if (OperatingSystem.IsMacOS())
        {
            NativeMenu.SetMenu(this, CreateNativeCaptionMenu());
            CaptionMenu.Bind(IsVisibleProperty, this.GetObservable(NativeMenu.IsNativeMenuExportedProperty, exported => !exported));
        }

        RequestInspector.Configure(false, journal: true);
        ResponseInspector.Configure(true, journal: true);
        RequestInspector.TreeWrapClicked += ToggleWrap;
        ResponseInspector.TreeWrapClicked += ToggleWrap;
        Journal.ContextMenu = CreateJournalMenu();
        HostSidebar.ContextMenu = CreateHostSidebarMenu();
        StartJournalActions();
        StartRuleTools();
        Journal.AddHandler(KeyDownEvent, JournalShortcuts, RoutingStrategies.Tunnel);
        FilterTagStrip.AddHandler(PointerWheelChangedEvent, ScrollFilterTags, RoutingStrategies.Tunnel);
        StartJournalConfiguration();
        StartJournalColors();
        StartApiHints();
        AutoScroll.IsChecked = settings.AutoScroll;
        AutoScroll.IsCheckedChanged += (_, _) => SavePreferences();
        UpdateWrap();
        UpdateCaptureStatus();

        timer.Tick += (_, _) =>
        {
            RefreshJournal();
            ResponseInspector.RefreshSocket();
        };
        ToolTip.SetTip(SizeLabel, journalDiskSizeTip);
        journalSizeTimer.Tick += (_, _) => _ = RefreshJournalSize();
        ready = true;
        RefreshJournal();
        _ = RefreshJournalSize();
        ArrangeInspector();
        timer.Start();
        journalSizeTimer.Start();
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
        WritePreferences(settings);
    });

    private void WritePreferences(Preferences value)
    {
        var path = Path.Combine(directory, "window.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value));
        File.Move(path + ".tmp", path, true);
    }

    private async void CloseSession(object? sender, WindowClosingEventArgs e)
    {
        if (disposed) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        await Task.Yield();
        if (pendingProfileImport is { } importing)
        {
            try { await importing; }
            catch (Exception ex) { Feedback.Text = $"Импорт Proxyman: {ex.Message}"; }
        }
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
                installUpdateOnClose = false;
                closing = false;
                return;
            }
        }
        if (!await FinishUpdateOnCloseAsync())
        {
            closing = false;
            return;
        }
        timer.Stop();
        journalSizeTimer.Stop();
        filterWork?.Cancel();
        incrementalFilterWork?.Cancel();
        await StopJournalColors();
        await ResponseInspector.StopSocketUpdates();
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

    private async void ToggleCapture(object? sender, RoutedEventArgs e)
    {
        if (!session.Running)
        {
            OpenCaptureOptions(sender, e);
            return;
        }
        await RunCaptureAction(async () =>
        {
            await RestoreOwnedSystemProxy();
            await session.StopAsync();
        });
    }

    private async Task RunCaptureAction(Func<Task> action)
    {
        if (closing || captureTransition != null) return;
        captureTransition = ChangeCapture(action);
        try { await captureTransition; }
        finally { captureTransition = null; }
    }

    private async Task ChangeCapture(Func<Task> action)
    {
        CaptureButton.IsEnabled = CaptureOptionsButton.IsEnabled = false;
        try
        {
            Feedback.Text = "";
            await action();
        }
        catch (Exception ex) { Feedback.Text = ex.Message; }
        finally
        {
            UpdateCaptureStatus();
            CaptureButton.IsEnabled = CaptureOptionsButton.IsEnabled = true;
        }
    }

    private string Address => $"127.0.0.1:{(session.Running ? session.Port : settings.Port)}";

    private string? NetworkProxyAddress => session.Running && session.NetworkAddress is { } address
        ? $"{address}:{session.Port}" : null;

    private void UpdateJournalToolbarLayout(object? sender, SizeChangedEventArgs e)
    {
        bool showLabels = JournalToolbar.Bounds.Width >= 980;
        CaptureLabel.IsVisible = FilterLabel.IsVisible = showLabels;
        SearchShortcutBadge.IsVisible = showLabels && JournalSearchRegion.Bounds.Width >= 170;
    }

    private void UpdateCaptureStatus()
    {
        bool running = session.Running;
        string label = running ? "Остановить захват" : "Начать захват";
        CaptureIcon.IsVisible = !running;
        CaptureStopIcon.IsVisible = running;
        CaptureModeChevron.IsVisible = !running;
        CaptureLabel.Text = label;
        ToolTip.SetTip(CaptureButton, running ? label : "Выбрать способ захвата");
        AutomationProperties.SetName(CaptureButton, label);
        CaptureButton.Classes.Set("active", running);
        CaptureState.Text = running ? "Захват включён · Вручную" : "Захват остановлен";
        CaptureLight.Fill = Application.Current!.Resources[running ? "Live" : "Muted"] as IBrush;
        UpdateEmptyJournal();
        var networkAddress = NetworkProxyAddress;
        Listener.Content = networkAddress ?? Address;
        ToolTip.SetTip(Listener, networkAddress == null ? "Скопировать адрес прокси" :
            $"Скопировать адрес для устройств в сети\nЛокальный прокси: {Address}");
        UpdateSystemProxyState();
    }

    private async void RefreshJournal()
    {
        if (refreshing || reconcilingFilter || closing || !session.IndexReady.IsCompleted) return;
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
                ClearJournalColors();
                entries.Clear();
                hostCounts.Clear();
                pathCounts.Clear();
                changedPathHosts.Clear();
                appCounts.Clear();
            }

            foreach (long id in changes.Removed)
                if (entries.Remove(id, out var item))
                {
                    ForgetJournalColor(id);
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
                    ForgetJournalColor(item.Id);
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

            ScheduleJournalColorWork();
            if (sourcesChanged) RefreshSources(incremental: !changes.Reset);
            RefreshChangedPaths();
            if (changes.Reset)
            {
                ApplyFilters(scrollToLatest: changes.Added.Length != 0);
                return;
            }
            if (filterWork != null)
            {
                UpdateCounts();
                return;
            }

            var matches = CreateFilter();
            if (FilterReadsDetails && changes.Added.Length != 0)
            {
                using var operation = new CancellationTokenSource();
                incrementalFilterWork = operation;
                try
                {
                    var matching = await Task.Run(() => MatchRows(changes.Added, matches, operation.Token), operation.Token);
                    if (operation.IsCancellationRequested || closing) return;
                    InsertJournalRows(matching);
                }
                catch (OperationCanceledException) when (operation.IsCancellationRequested) { return; }
                catch (Exception ex) { Feedback.Text = ex.Message; }
                finally { incrementalFilterWork = null; }
            }
            else
            {
                InsertJournalRows(changes.Added.Where(matches));
            }
            UpdateCounts();
            if (changes.Added.Length != 0) ScrollToLatestEntry();
        }
        finally { refreshing = false; }
    }

    private void InsertJournalRows(IEnumerable<Exchange> rows)
    {
        using var additions = rows.GetEnumerator();
        if (!additions.MoveNext()) return;

        var primary = Journal.SelectedItem as Exchange;
        var selected = primary == null ? [] : Journal.SelectedItems.OfType<Exchange>().ToArray();
        // DataGrid can replace the selection when an insertion shifts the current item's index.
        preservingJournalSelection = primary != null;
        try
        {
            do visibleEntries.InsertSorted(additions.Current);
            while (additions.MoveNext());

            if (primary == null) return;
            if (!ReferenceEquals(Journal.SelectedItem, primary)) Journal.SelectedItem = primary;
            if (Journal.SelectedItems.Count != selected.Length)
            {
                var retained = Journal.SelectedItems.OfType<Exchange>().ToHashSet();
                foreach (var row in selected)
                    if (!retained.Contains(row)) Journal.SelectedItems.Add(row);
            }
        }
        finally
        {
            preservingJournalSelection = false;
            if (primary != null && (!ReferenceEquals(Journal.SelectedItem, primary) || Journal.SelectedItems.Count != selected.Length))
                UpdateJournalSelection();
        }
    }

    private bool TrackSource(Exchange item, int delta)
    {
        TrackPath(item, delta);
        bool hostsChanged = ChangeCount(hostCounts, item.Host, delta);
        UpdateHostBadge(item.Host);
        return hostsChanged | ChangeCount(appCounts, item.Source, delta);
    }

    private static bool ChangeCount(Dictionary<string, int> counts, string key, int delta) =>
        !string.IsNullOrWhiteSpace(key) && ChangeCount<string>(counts, key, delta);

    private static bool ChangeCount<TKey>(Dictionary<TKey, int> counts, TKey key, int delta) where TKey : notnull
    {
        int previous = counts.GetValueOrDefault(key);
        int next = previous + delta;
        if (next == 0) counts.Remove(key);
        else counts[key] = next;
        return previous == 0 || next == 0;
    }

    private Func<Exchange, bool> CreateFilter(JournalFilterSet? draft = null, bool throwOnExpired = false)
    {
        if (draft == null && viewedReproductionStep is { } step) return step.Contains;

        var hostNames = new HashSet<string>(hosts, hosts.Comparer);
        var paths = selectedPaths.ToArray();
        var apps = new HashSet<JournalSource>(applications, applications.Comparer);
        var filter = draft ?? CurrentFilter();
        var groups = filter.Groups.Where(group => group.Conditions.Any(condition => condition.Active)).ToArray();
        bool anyGroup = filter.MatchAnyGroup;
        int method = filter.ActiveMethod;
        var statuses = filter.ReadActiveStatuses();
        var protocols = filter.ReadActiveProtocols();
        var resourceTypes = filter.ReadActiveResourceTypes();
        string search = UrlSearch.Text?.Trim() ?? "";
        int searchStatus = search.Length == 3 && int.TryParse(search, out int code) && code is >= 100 and <= 599 ? code : 0;
        int searchStatusClass = Array.FindIndex(FilterStatuses, 1, status => status.Equals(search, StringComparison.OrdinalIgnoreCase));
        return item =>
        {
            try
            {
                return (hostNames.Count == 0 && paths.Length == 0 || hostNames.Contains(item.Host) ||
                    paths.Any(path => path.Host.Equals(item.Host, StringComparison.OrdinalIgnoreCase) &&
                        (item.Path == path.Path || item.Path.StartsWith(path.Path + "/", StringComparison.Ordinal)))) &&
                    (apps.Count == 0 || apps.Contains(item.Source)) &&
                    (method == 0 || FilterMethods[method] == item.Request.Method ||
                        FilterMethods[method] == "WSS" && item.Socket != null) &&
                    (protocols.Length == 0 || protocols.Contains(ProtocolOf(item))) &&
                    (statuses.Length == 0 || statuses.Contains(item.StatusClass)) &&
                    (search.Length == 0 || item.UrlContains(search) ||
                        item.Request.Method.Equals(search, StringComparison.OrdinalIgnoreCase) ||
                        searchStatus != 0 && item.Response.Status == searchStatus ||
                        searchStatusClass > 0 && item.StatusClass == searchStatusClass) &&
                    (resourceTypes.Length == 0 || resourceTypes.Contains(item.ResourceType)) &&
                    (groups.Length == 0 || (anyGroup ? groups.Any(group => group.Matches(item)) : groups.All(group => group.Matches(item))));
            }
            catch (JournalEntryExpiredException) when (!throwOnExpired) { return false; }
        };
    }

    private async void ApplyFilters(bool scrollToLatest = false)
    {
        if (!ready || closing) return;
        filterWork?.Cancel();
        incrementalFilterWork?.Cancel();
        using var operation = new CancellationTokenSource();
        filterWork = operation;
        reconcilingFilter = false;
        var updates = filterUpdates = new HashSet<long>();
        var matches = CreateFilter();
        bool readsDetails = FilterReadsDetails;
        var snapshot = entries.Values.ToArray();
        var token = operation.Token;
        JournalView Build()
        {
            var result = MatchRows(snapshot, matches, token);
            result.Sort(JournalView.Order);
            return new JournalView(result);
        }
        try
        {
            var view = readsDetails || snapshot.Length > 512 ? await Task.Run(Build, token) : Build();
            if (token.IsCancellationRequested || closing) return;
            if (updates.Count != 0)
            {
                var candidates = new List<Exchange>(updates.Count);
                foreach (long id in updates)
                    if (entries.TryGetValue(id, out var item)) candidates.Add(item);

                List<Exchange> matching;
                if (readsDetails && candidates.Count != 0)
                {
                    // Leave subsequent changes for the next refresh while publishing this filter result.
                    reconcilingFilter = true;
                    matching = await Task.Run(() => MatchRows(candidates, matches, token), token);
                    if (token.IsCancellationRequested || closing) return;
                }
                else matching = MatchRows(candidates, matches, token);

                view = new JournalView(view.Where(row => !updates.Contains(row.Id)));
                foreach (var item in matching) view.InsertSorted(item);
                scrollToLatest |= candidates.Count != 0;
            }
            var selected = Journal.SelectedItems.OfType<Exchange>().ToArray();
            visibleEntries = view;
            reproductionStepViewReady = viewedReproductionStep != null;
            Journal.ItemsSource = view;
            foreach (var row in selected)
                if (view.ContainsSorted(row)) Journal.SelectedItems.Add(row);
            UpdateCounts();
            if (scrollToLatest) ScrollToLatestEntry();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) Feedback.Text = ex.Message; }
        finally
        {
            if (ReferenceEquals(filterWork, operation))
            {
                filterWork = null;
                filterUpdates = null;
                reconcilingFilter = false;
            }
        }
    }

    private static List<Exchange> MatchRows(IEnumerable<Exchange> rows, Func<Exchange, bool> matches, CancellationToken token)
    {
        var result = new List<Exchange>();
        foreach (var item in rows)
        {
            token.ThrowIfCancellationRequested();
            if (matches(item)) result.Add(item);
        }
        return result;
    }

    private void ScrollToLatestEntry()
    {
        if (AutoScroll.IsChecked == true && visibleEntries.FirstOrDefault() is { } latest)
            Journal.ScrollIntoView(latest, null);
    }

    private void UpdateCounts()
    {
        CountLabel.Text = $"Показано {visibleEntries.Count:N0} из {entries.Count:N0}";
        UpdateReproductionStepRows();
        UpdateEmptyJournal();
        AllHostsCount.Text = entries.Count.ToString("N0");
    }

    private async Task RefreshJournalSize()
    {
        if (closing || refreshingJournalSize) return;
        refreshingJournalSize = true;
        try
        {
            var (usedBytes, diskBytes, limitMegabytes) = await Task.Run(session.ReadJournalStorage);
            if (closing) return;
            SizeLabel.Text = $"{JournalFormat.FormatBytes(usedBytes)} / {limitMegabytes:N0} МБ";
            journalDiskSizeTip.Text = $"На диске: {JournalFormat.FormatBytes(diskBytes)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            if (closing) return;
            SizeLabel.Text = $"— / {session.JournalLimits.Megabytes:N0} МБ";
            journalDiskSizeTip.Text = "На диске: —";
        }
        finally { refreshingJournalSize = false; }
    }

    private void UpdateEmptyJournal()
    {
        if (viewedReproductionStep != null)
        {
            EmptyJournalState.IsVisible = reproductionStepViewReady && visibleEntries.Count == 0;
            EmptyJournalIcon.Kind = "Filter";
            EmptyJournal.Text = "За этот шаг запросов не найдено";
            EmptyJournalHint.Text = "Запросы этого шага появятся в подборке, когда будут записаны в журнал.";
            ToolTip.SetTip(EmptyJournalHint, null);
            EmptyJournalAction.IsVisible = ResetEmptyJournalSearch.IsVisible =
                ResetEmptyJournalFilters.IsVisible = ResetEmptyJournalSources.IsVisible = false;
            return;
        }
        bool noTraffic = entries.Count == 0;
        bool hasSearch = !string.IsNullOrWhiteSpace(UrlSearch.Text);
        bool hasSources = hosts.Count != 0 || selectedPaths.Count != 0 || applications.Count != 0;
        EmptyJournalState.IsVisible = visibleEntries.Count == 0;
        EmptyJournalIcon.Kind = noTraffic ? "Wave" : "Filter";
        EmptyJournal.Text = noTraffic ? "Журнал пуст" : "Нет записей по текущему отбору";
        EmptyJournalHint.Text = noTraffic ? "Записи появятся, когда пойдёт трафик через прокси." :
            EmptyJournalState.IsVisible ? DescribeJournalRestrictions() : "";
        ToolTip.SetTip(EmptyJournalHint, noTraffic ? null : EmptyJournalHint.Text);
        EmptyJournalAction.IsVisible = noTraffic ? !session.Running : hasSearch || hasSources || HasJournalConditions;
        EmptyJournalAction.Content = noTraffic ? "Начать захват" : "Показать весь журнал";
        ResetEmptyJournalSearch.IsVisible = !noTraffic && hasSearch;
        ResetEmptyJournalFilters.IsVisible = !noTraffic && HasJournalConditions;
        ResetEmptyJournalSources.IsVisible = !noTraffic && hasSources;
    }

    private string DescribeJournalRestrictions()
    {
        var limits = new List<string>();
        if (!string.IsNullOrWhiteSpace(UrlSearch.Text)) limits.Add($"Поиск: «{UrlSearch.Text.Trim()}»");
        string conditions = DescribeFilter(CurrentFilter());
        if (conditions.Length > 0) limits.Add($"Условия: {conditions}");
        if (hosts.Count > 0) limits.Add("Хосты: " + string.Join(", ", hosts));
        if (selectedPaths.Count > 0) limits.Add("Пути: " + string.Join(", ", selectedPaths.Select(path => path.Host + path.Path)));
        if (applications.Count > 0) limits.Add("Приложения: " + string.Join(", ", applications.Select(source => source.DisplayName)));
        return string.Join("\n", limits);
    }

    private void EmptyJournalCommand(object? sender, RoutedEventArgs e)
    {
        if (viewedReproductionStep != null) return;
        if (entries.Count == 0) ToggleCapture(sender, e);
        else
        {
            UrlSearch.Clear();
            ResetSourceSelection(includeApplications: true);
            ApplyFilterSet(new(0, 0, []));
            Journal.Focus(NavigationMethod.Tab);
        }
    }

    private void RefreshSources() => RefreshSources(incremental: false);

    private void RefreshSources(bool incremental)
    {
        if (!ready) return;
        AllHostsButton.Classes.Set("active", hosts.Count == 0 && selectedPaths.Count == 0);
        PopulateHosts(incremental);
        PopulateApplications();
        Applications.IsVisible = appCounts.Count != 0 || applications.Count != 0;
    }

    private void PopulateApplications()
    {
        var panel = ApplicationChoices;
        var selection = applications;
        panel.Children.Clear();
        var all = appCounts.Keys.Union(selection, JournalSource.Comparer)
            .OrderBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
        if (selection.Count > 0) AddGroup("Выбранные", all.Where(selection.Contains));
        AddGroup("В журнале", all.Where(item => !selection.Contains(item)));

        void AddGroup(string label, IEnumerable<JournalSource> sources)
        {
            var group = sources.ToArray();
            if (group.Length == 0) return;
            panel.Children.Add(SourceGroup(label));
            foreach (var source in group)
            {
                var choice = SourceChoice(source.DisplayName, selection.Contains(source), showFileIcon: source.IsFile);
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
    private void UrlSearchChanged(object? sender, TextChangedEventArgs e)
    {
        UpdateSearchCommands();
        ScheduleUrlSearch();
    }
    private void ClearUrlSearch(object? sender, RoutedEventArgs e) => UrlSearch.Clear();
    private void ClearSimpleFilters(object? sender, RoutedEventArgs e) => ApplyFilterSet(new(0, 0, []));

    private void ClearHosts(object? sender, RoutedEventArgs e)
    {
        ResetSourceSelection(includeApplications: false);
        ApplyFilters();
    }

    private void ClearJournalSourceSelection(object? sender, RoutedEventArgs e)
    {
        ResetSourceSelection(includeApplications: true);
        ApplyFilters();
    }

    private void ResetSourceSelection(bool includeApplications)
    {
        hosts.Clear();
        selectedPaths.Clear();
        if (includeApplications) applications.Clear();
        RefreshSources();
    }

    private void ToggleSidebar(object? sender, RoutedEventArgs e)
    {
        bool show = !HostSidebar.IsVisible;
        var columns = JournalWorkspace.ColumnDefinitions;
        if (!show) sidebarWidth = columns[0].Width;
        columns[0].Width = show ? sidebarWidth : new GridLength(0);
        columns[1].Width = new GridLength(show ? 4 : 0);
        HostSidebar.IsVisible = SidebarSplitter.IsVisible = HostPanelMenu.IsChecked = show;
        HostToggleIcon.Kind = show ? "SidebarOpen" : "SidebarClosed";
        string label = show ? "Скрыть панель хостов" : "Показать панель хостов";
        ToolTip.SetTip(HostToggle, label);
        AutomationProperties.SetName(HostToggle, label);
    }

    private void JournalSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!ready || closing || preservingJournalSelection) return;
        UpdateJournalSelection();
    }

    private void UpdateJournalSelection()
    {
        int selectedCount = Journal.SelectedItems.Count;
        JournalSelectionBar.IsVisible = selectedCount > 1;
        JournalSelectionCount.Text = $"Выбрано: {selectedCount:N0}";
        var entry = Journal.SelectedItem as Exchange;
        try
        {
            selectedDetails = null;
            ExchangeTitle.Text = entry is null ? "" : $"#{entry.Id}";
            ExchangeUrl.Text = entry?.Request.Url;
            ToolTip.SetTip(ExchangeTitle, entry == null ? null : $"#{entry.Id} · {entry.Request.Method} · {entry.Response.Status}");
            RequestInspector.Show(entry);
            ResponseInspector.Show(entry);
            RefreshApiHints(entry);
        }
        catch (JournalEntryExpiredException) { Journal.SelectedItem = null; }
        ArrangeInspector();
    }

    private async void ExportSelection(object? sender, RoutedEventArgs e) =>
        await ExportHarRows(Journal.SelectedItems.OfType<Exchange>().ToArray());

    private void DeleteSelection(object? sender, RoutedEventArgs e) => RemoveJournalRows(Journal.SelectedItems.OfType<Exchange>());

    private void ClearJournalSelection(object? sender, RoutedEventArgs e)
    {
        Journal.SelectedItems.Clear();
        Journal.Focus(NavigationMethod.Tab);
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
        string label = right ? "Детали снизу" : "Детали справа";
        LayoutMenu.Header = label;
        LayoutIcon.Kind = right ? "LayoutBottom" : "LayoutRight";
        ToolTip.SetTip(LayoutButton, label);
        AutomationProperties.SetName(LayoutButton, label);
        IconGlyph.SetMenuIcon(LayoutMenu, LayoutIcon.Kind);
        Inspector.IsVisible = InspectorSplitter.IsVisible = show;

        // Span the unused grid axis so both layouts retain their splitter proportions.
        Grid.SetRowSpan(JournalRegion, right || !show ? 3 : 1);
        Grid.SetColumnSpan(JournalRegion, !right || !show ? 3 : 1);
        Grid.SetRow(InspectorSplitter, right ? 0 : 1);
        Grid.SetColumn(InspectorSplitter, right ? 1 : 0);
        Grid.SetRowSpan(InspectorSplitter, right ? 3 : 1);
        Grid.SetColumnSpan(InspectorSplitter, right ? 1 : 3);
        Grid.SetRow(Inspector, right ? 0 : 2);
        Grid.SetColumn(Inspector, right ? 2 : 0);
        Grid.SetRowSpan(Inspector, right ? 3 : 1);
        Grid.SetColumnSpan(Inspector, right ? 1 : 3);
        InspectorSplitter.ResizeDirection = right ? GridResizeDirection.Columns : GridResizeDirection.Rows;
        InspectorSplitter.ResizeBehavior = GridResizeBehavior.PreviousAndNext;

        Grid.SetRowSpan(RequestInspector, right ? 1 : 3);
        Grid.SetColumnSpan(RequestInspector, right ? 3 : 1);
        Grid.SetRow(PacketSplitter, right ? 1 : 0);
        Grid.SetColumn(PacketSplitter, right ? 0 : 1);
        Grid.SetRowSpan(PacketSplitter, right ? 1 : 3);
        Grid.SetColumnSpan(PacketSplitter, right ? 3 : 1);
        Grid.SetRow(ResponseInspector, right ? 2 : 0);
        Grid.SetColumn(ResponseInspector, right ? 0 : 2);
        Grid.SetRowSpan(ResponseInspector, right ? 1 : 3);
        Grid.SetColumnSpan(ResponseInspector, right ? 3 : 1);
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

    private async void CopyAddress(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is { } clipboard)
            try { await clipboard.SetTextAsync(NetworkProxyAddress ?? Address); }
            catch (Exception ex) { Feedback.Text = ex.Message; }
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
            string fileName = file.Name;
            await using var stream = await file.OpenReadAsync();
            await Task.Run(() => session.Import(JournalImport.ReadHar(stream), fileName));
            RefreshJournal();
        }
        catch (Exception ex) { Feedback.Text = ex.Message; }
    }

    private async void ExportHar(object? sender, RoutedEventArgs e) =>
        await (viewedReproductionStep != null ? ExportReproductionStepRows() : ExportHarRows(null));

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

    private Task<bool> Dialog(string title, Control content, string? action = null, Window? owner = null,
        Func<bool>? validate = null, Func<object?>? draft = null, Action<Action>? watch = null)
    {
        var close = new Button { Content = action == null ? "Закрыть" : "Отмена", Classes = { "tool" }, IsCancel = true };
        var buttons = new StackPanel
        {
            Orientation = global::Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Right,
            Spacing = 6, Children = { close }
        };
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
            if (draft != null)
            {
                var initial = draft();
                void Refresh() => confirm.IsEnabled = !Equals(draft(), initial);
                content.AddHandler(TextBox.TextChangingEvent, (_, _) => Refresh(), handledEventsToo: true);
                content.AddHandler(SelectingItemsControl.SelectionChangedEvent, (_, _) => Refresh(), handledEventsToo: true);
                content.AddHandler(ToggleButton.IsCheckedChangedEvent, (_, _) => Refresh(), handledEventsToo: true);
                content.AddHandler(NumericUpDown.ValueChangedEvent, (_, _) => Refresh(), handledEventsToo: true);
                content.AddHandler(Button.ClickEvent, (_, _) => Refresh(), handledEventsToo: true);
                watch?.Invoke(Refresh);
                Refresh();
            }
            confirm.Click += (_, _) => { if (confirm.IsEnabled && validate?.Invoke() != false) dialog.Close(true); };
            buttons.Children.Add(confirm);
        }
        return WindowChrome.ShowDialog<bool>(dialog, owner ?? this);
    }
}
