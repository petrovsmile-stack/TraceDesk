using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System.Collections.ObjectModel;
using System.Text.Json;
using TraceDesk.Core;
using static TraceDesk.Avalonia.JournalFilters;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow : Window
{
    private sealed record Preferences(int Port = 8888, bool InspectorOnRight = false, bool Wrap = false,
        bool AutoScroll = true, TimingMode Timings = TimingMode.Basic, string? NetworkAddress = null,
        string? ProxyPlatform = null, bool CaptureLocalhost = false);
    private static readonly FilePickerFileType HarFile = new("HTTP Archive") { Patterns = ["*.har"] };
    private readonly string directory;
    private readonly string profileDirectory;
    private readonly CertificatePasswordStore? certificatePasswords;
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
    private readonly InspectorLayoutState rightInspectorState = new();
    private readonly InspectorLayoutState bottomInspectorState = new();
    private InspectorLayoutState? activeInspectorState;
    private PacketInspector? expandedPacket;
    private (GridLength Request, GridLength Response) packetSplit;
    private object? selectedDetails;
    private Task? captureTransition;
    private Task<bool>? pendingDialogSave;
    private bool ready;
    private bool closing;
    private bool disposed;
    private readonly bool productionProfile;

    public MainWindow() : this(App.DataDirectory, SystemProxyConnection.Create(App.SystemProxyDirectory), App.ProfileDirectory, App.Storage)
    {
        productionProfile = true;
        if (App.ResourceWarning is { Length: > 0 } warning) Feedback.Text = warning;
    }

    internal MainWindow(string dataDirectory, SystemProxyConnection? systemProxy, string? profile = null, ProfileStorage? storage = null)
    {
        InitializeComponent();
        sidebarWidth = JournalWorkspace.ColumnDefinitions[0].Width;
        directory = dataDirectory;
        profileDirectory = profile ?? directory;
        string storageDirectory = storage?.DirectoryPath ?? profileDirectory;
        certificatePasswords = CertificatePasswordStore.Create(storageDirectory, storage?.CertificateAccount ?? storageDirectory);
        BrowserTrust = CreateBrowserTrust(storageDirectory);
        this.systemProxy = systemProxy;
        if (OperatingSystem.IsWindows())
        {
            WindowChrome.Attach(this);
            UpdateCaptionHeightHint(1);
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
        bool newJournal = !File.Exists(Path.Combine(storageDirectory, "journal.sqlite"));
        session = new TraceSession(directory, systemDirectory: storageDirectory, backgroundIndex: !newJournal);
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
            var item = new MenuItem
            {
                Classes = { "themeChoice" },
                Icon = new ThemePreview(theme.Key),
                StaysOpenOnClick = true,
                // The native menu reads the full header, including the current theme's status.
                HeaderTemplate = new FuncDataTemplate<string>((_, _) => new TextBlock { Text = theme.Label })
            };
            item.Bind(MenuItem.HeaderProperty, app.GetObservable(App.CurrentThemeKeyProperty, key =>
            {
                bool current = key == theme.Key;
                item.Classes.Set("current", current);
                return current ? $"{theme.Label} (текущая)" : theme.Label;
            }));
            item.Click += (_, _) => Run(() =>
            {
                WriteTheme(theme.Key);
                ApplyTheme(theme.Key);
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
        RequestInspector.PacketCaption.Click += (_, _) => TogglePacketExpansion(RequestInspector);
        ResponseInspector.PacketCaption.Click += (_, _) => TogglePacketExpansion(ResponseInspector);
        Inspector.SizeChanged += (_, _) => UpdateExchangeHeader();
        ResponseInspector.TlsCertificateSettings.Click += OpenHttpsCertificates;
        RequestInspector.TreeWrapClicked += ToggleWrap;
        ResponseInspector.TreeWrapClicked += ToggleWrap;
        Journal.ContextMenu = CreateJournalMenu();
        HostSidebar.ContextMenu = CreateHostSidebarMenu();
        StartJournalActions();
        ShowScopeOnFocus(JournalTab);
        EnableJournalTabRename(JournalTab, null);
        StartRuleTools();
        Journal.AddHandler(KeyDownEvent, JournalShortcuts, RoutingStrategies.Tunnel);
        StartFilterTagScrolling();
        FilterTagRegion.SizeChanged += (_, _) => UpdateFilterOverflow();
        CaptureLabel.PropertyChanged += (_, e) =>
        {
            if (e.Property == FontSizeProperty || e.Property == FontFamilyProperty) ApplyJournalToolbarLayout();
        };
        UrlSearch.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsKeyboardFocusWithinProperty) UpdateUrlSearchLayout();
        };
        StartJournalConfiguration();
        StartJournalColors();
        ApplyJournalToolbarLayout();
        StartApiHints();
        AutoScroll.IsChecked = settings.AutoScroll;
        AutoScroll.IsCheckedChanged += (_, _) =>
        {
            ClearNewJournalRows();
            if (!switchingJournal) SavePreferences();
        };
        Journal.Sorting += (_, _) => ClearNewJournalRows();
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

    internal void UpdateCaptionHeightHint(double scale) =>
        ExtendClientAreaTitleBarHeightHint = CaptionMenu.MinHeight * scale;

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
        settings = settings with { AutoScroll = journalPane != null && primaryJournalState != null
            ? primaryJournalState.AutoScroll : AutoScroll.IsChecked == true };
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
        if (pendingDialogSave is { } saving) await saving;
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
        helpWindow?.Close();
        journalSizeTimer.Stop();
        filterWork?.Cancel();
        incrementalFilterWork?.Cancel();
        await StopJournalColors();
        await StopRepeatIntervals();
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
        captureMenu?.Hide();
        if (!session.Running)
        {
            await RunCaptureAction(async () =>
            {
                CaptureLabel.Text = "Запуск…";
                if (StartWithSystemProxy) await ConnectSystemProxy(settings.CaptureLocalhost);
                else await StartCaptureWithHttps();
            });
            return;
        }
        await RunCaptureAction(async () =>
        {
            CaptureLabel.Text = "Остановка…";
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
        CaptureButton.IsEnabled = CaptureOptionsButton.IsEnabled = EmptyJournalAction.IsEnabled = false;
        helpWindow?.RefreshCapture(busy: true);
        try
        {
            Feedback.Text = "";
            await action();
        }
        catch (Exception ex)
        {
            Feedback.Text = ex.Message;
            helpWindow?.ShowCaptureError(ex.Message);
        }
        finally
        {
            UpdateCaptureStatus();
            CaptureButton.IsEnabled = CaptureOptionsButton.IsEnabled = EmptyJournalAction.IsEnabled = true;
        }
    }

    private string Address => $"127.0.0.1:{(session.Running ? session.Port : settings.Port)}";

    private string? NetworkProxyAddress => session.Running && session.NetworkAddress is { } address
        ? $"{address}:{session.Port}" : null;

    private bool IsJournalToolbarCompact => JournalToolbar.Bounds.Width > 0 &&
        JournalToolbar.Bounds.Width < 980 + 16 * Math.Max(0, CaptureLabel.FontSize - 13);

    private bool compactFooter;
    private string footerCount = "";
    private (long Used, int Limit) footerSize;

    private void UpdateFooterLayout(object? sender, SizeChangedEventArgs e)
    {
        double width = FooterContent.Bounds.Width;
        double font = CountLabel.FontSize;
        double tools = ToolIndicators.DesiredSize.Width;
        double capture = CaptureSummary.DesiredSize.Width;
        double statistics = AutoScroll.DesiredSize.Width + JournalStatistics.DesiredSize.Width;
        // Reserve room for the full labels even while their shorter versions are displayed.
        double expanded = capture + statistics + tools + (tools > 0 ? 23 : 0) +
            (compactFooter && JournalStatistics.IsVisible ? 8 * font : 0);
        bool compact = width < Math.Max(72 * font, expanded + 4 * font);
        if (compactFooter != compact)
        {
            compactFooter = compact;
            DisplayFooterStatistics();
        }
        if (systemProxy?.ActiveTarget is { } target) ShowProxyStatus(target);

        bool separateStats = compact && width < capture + statistics + 10;
        bool separateTools = compact && tools > 0 && width < tools + 12 * font;
        FooterDivider.IsVisible = compact;
        ToolDivider.IsVisible = !compact && tools > 0 && JournalStatistics.IsVisible;
        Grid.SetColumnSpan(CaptureSummary, separateStats ? 5 : 1);
        Grid.SetRow(AutoScroll, separateStats ? 1 : 0);
        Grid.SetRow(JournalStatistics, separateStats ? 1 : 0);
        Grid.SetRow(Feedback, compact ? 3 : 0);
        Grid.SetColumn(Feedback, compact ? 0 : 1);
        Grid.SetColumnSpan(Feedback, compact ? 5 : 1);
        Feedback.Margin = compact ? new Thickness(0, 0, separateTools || tools == 0 ? 0 : tools + 10, 0) : new Thickness(10, 0);
        Grid.SetRow(ToolGroup, compact ? (separateTools ? 4 : 3) : 0);
        Grid.SetColumn(ToolGroup, compact ? 0 : 3);
        Grid.SetColumnSpan(ToolGroup, compact ? 5 : 1);
        ToolGroup.MinHeight = compact ? 23 : 0;
    }

    private void DisplayFooterStatistics()
    {
        CountLabel.Text = compactFooter ? footerCount : $"Показано {footerCount}";
        if (footerSize.Limit == 0) return;
        string used = JournalFormat.FormatBytes(footerSize.Used);
        if (compactFooter && used.EndsWith(" МБ", StringComparison.Ordinal)) used = used[..^3];
        SizeLabel.Text = $"{used} / {footerSize.Limit:N0} МБ";
    }

    private void UpdateJournalToolbarLayout(object? sender, SizeChangedEventArgs e) => ApplyJournalToolbarLayout();

    private void ApplyJournalToolbarLayout()
    {
        var toolbar = CurrentToolbarSettings;
        bool separate = toolbar.SeparateRow;
        Grid.SetRow(JournalFilterRegion, separate ? 1 : 0);
        Grid.SetColumn(JournalFilterRegion, separate ? 0 : 2);
        Grid.SetColumnSpan(JournalFilterRegion, separate ? JournalToolbar.ColumnDefinitions.Count : 1);
        Grid.SetColumn(FilterCommands, separate ? 0 : 2);
        JournalFilterRegion.Margin = separate ? new Thickness(0, 0, 0, 6) : default;
        FilterTagRegion.Margin = new Thickness(separate ? 8 : 0, 0, 8, 0);

        // At high interface scales the minimum window can be narrower than the command groups.
        // Keep the search, filter count and overflow button reachable. Extra commands remain in More.
        double width = JournalToolbar.Bounds.Width;
        bool showLeft = separate || width is <= 0 or >= 620;
        bool showRight = width <= 0 || width >= (separate ? 620 : 760);
        var buttons = toolbar.Buttons;
        HostToggle.IsVisible = showLeft && buttons.Hosts;
        ReproductionStepsButton.IsVisible = showLeft && buttons.Steps;
        JournalColorButton.IsVisible = showRight && buttons.Palette;
        if (JournalColorTogglesRegion.IsVisible && !(showRight && buttons.Colors))
            JournalColorTogglesButton.Dismiss();
        JournalColorTogglesRegion.IsVisible = showRight && buttons.Colors;
        LayoutButton.IsVisible = showRight && buttons.Layout;
        JournalModeButton.IsVisible = showRight && buttons.View;
        bool compact = IsJournalToolbarCompact;
        StepsLabel.IsVisible = separate && !compact;
        LayoutCaptureButton(compact);
        FilterLabel.IsVisible = separate || !compact;
        UpdateUrlSearchLayout();
    }

    private void UpdateCaptureStatus()
    {
        bool running = session.Running;
        string label = running ? StopProxyLabel : StartProxyLabel;
        CaptureIcon.IsVisible = !running;
        CaptureStopIcon.IsVisible = running;
        CaptureLabel.Text = label;
        UpdateSystemProxyState(running);
        CaptureButton.Classes.Set("active", running);
        CaptureLight.Fill = Application.Current!.Resources[running ? "Live" : "Muted"] as IBrush;
        UpdateEmptyJournal();
        var networkAddress = NetworkProxyAddress;
        Listener.Content = networkAddress ?? Address;
        ToolTip.SetTip(Listener, networkAddress == null ? "Скопировать адрес прокси" :
            $"Скопировать адрес для устройств в сети\nЛокальный прокси: {Address}");
        helpWindow?.RefreshCapture();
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
                deviceCounts.Clear();
                ClearSourceCounts();
            }

            foreach (long id in changes.Removed)
                if (entries.Remove(id, out var item))
                {
                    unseenJournalRows.Remove(id);
                    ForgetJournalColor(id);
                    filterUpdates?.Add(id);
                    visibleEntries.RemoveSorted(item);
                    sourcesChanged |= TrackSource(item, -1);
                }
            HashSet<long>? replacements = null;
            int processed = 0;
            foreach (var item in changes.Added)
            {
                filterUpdates?.Add(item.Id);
                if (entries.TryGetValue(item.Id, out var previous))
                {
                    (replacements ??= []).Add(item.Id);
                    unseenJournalRows.Remove(item.Id);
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
            bool devicesChanged = sourcesChanged && (changes.Reset || changes.Removed.Length > 0) && PruneDeviceSelection();
            if (sourcesChanged) RefreshSources(incremental: !changes.Reset && !devicesChanged);
            else
            {
                foreach (var (id, label) in deviceBadges) label.Text = deviceCounts.GetValueOrDefault(id).ToString("N0");
                foreach (var (source, label) in applicationBadges) label.Text = appCounts.GetValueOrDefault(source).ToString("N0");
            }
            RefreshChangedPaths();
            PreviewJournalChanged?.Invoke(changes.Reset, changes.Added, changes.Removed);
            ObserveRepeatChanges(changes.Reset, changes.Added, changes.Removed);
            if (changes.Reset || devicesChanged)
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
                    InsertJournalRows(matching, replacements);
                }
                catch (OperationCanceledException) when (operation.IsCancellationRequested) { return; }
                catch (Exception ex) { Feedback.Text = ex.Message; }
                finally { incrementalFilterWork = null; }
            }
            else
            {
                InsertJournalRows(changes.Added.Where(matches), replacements);
            }
            UpdateCounts();
            if (changes.Added.Length != 0) ScrollToLatestEntry();
        }
        finally { refreshing = false; }
    }

    private void InsertJournalRows(IEnumerable<Exchange> rows, HashSet<long>? replacements)
    {
        using var additions = rows.GetEnumerator();
        if (!additions.MoveNext()) return;

        var page = CaptureJournalTop();
        var primary = Journal.SelectedItem as Exchange;
        var selected = primary == null ? [] : Journal.SelectedItems.OfType<Exchange>().ToArray();
        // DataGrid can replace the selection when an insertion shifts the current item's index.
        // Preserve an empty selection too so new rows cannot reopen the inspector.
        preservingJournalSelection = true;
        try
        {
            do
            {
                var row = additions.Current;
                visibleEntries.InsertSorted(row);
                if (page is { } before && replacements?.Contains(row.Id) != true)
                    TrackNewJournalRow(before, row);
            }
            while (additions.MoveNext());

            if (!ReferenceEquals(Journal.SelectedItem, primary)) Journal.SelectedItem = primary;
            if (page is { AtTop: true } top) RestoreJournalTop(top);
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
        var id = item.DeviceId ?? "";
        bool changed = ChangeCount<string>(deviceCounts, id, delta);
        if (!MatchesDevice(id)) return changed;
        changed |= TrackSelectedSource(item, delta);
        UpdateHostBadge(item.Host);
        return changed;
    }

    private bool TrackSelectedSource(Exchange item, int delta)
    {
        TrackPath(item, delta);
        bool hostsChanged = ChangeCount(hostCounts, item.Host, delta);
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

        var predicate = CreatePredicate(draft ?? CurrentFilter(), new(hosts, hosts.Comparer), selectedPaths.ToArray(),
            new(applications, applications.Comparer), UrlSearch.Text?.Trim() ?? "", throwOnExpired);
        if (selectedDevices.Count == 0) return predicate;
        var devices = selectedDevices.ToHashSet();
        return item => devices.Contains(item.DeviceId ?? "") && predicate(item);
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
        string scope = DescribeJournalScope();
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
            var restore = pendingJournalRestore;
            var sort = restore?.Sort ?? Journal.CollectionView?.SortDescriptions.ToArray() ?? [];
            ClearNewJournalRows();
            visibleEntries = view;
            PublishJournalScope(scope);
            reproductionStepViewReady = viewedReproductionStep != null;
            ReplaceJournalRows(view, sort);
            UpdateCounts();
            if (restore != null)
            {
                pendingJournalRestore = null;
                RestoreJournalPosition(restore);
            }
            else if (scrollToLatest) ScrollToLatestEntry();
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

    private void ReplaceJournalRows(JournalView view, DataGridSortDescription[] sort)
    {
        var primary = Journal.SelectedItem as Exchange;
        var selected = Journal.SelectedItems.OfType<Exchange>().ToArray();
        preservingJournalSelection = true;
        try
        {
            Journal.ItemsSource = view;
            if (Journal.CollectionView is { } collection && !collection.SortDescriptions.SequenceEqual(sort))
            {
                using var sortChange = collection.DeferRefresh();
                collection.SortDescriptions.Clear();
                foreach (var description in sort) collection.SortDescriptions.Add(description);
            }

            // Reapplying a sort can select the grid's current row. Keep only the user's selection.
            Journal.SelectedItems.Clear();
            if (primary != null && view.ContainsSorted(primary)) Journal.SelectedItems.Add(primary);
            foreach (var row in selected)
                if (row != primary && view.ContainsSorted(row)) Journal.SelectedItems.Add(row);
        }
        finally
        {
            preservingJournalSelection = false;
            if (!ReferenceEquals(Journal.SelectedItem, primary) || Journal.SelectedItems.Count != selected.Length)
                UpdateJournalSelection();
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
        RefreshTrafficSummary();
        footerCount = $"{visibleEntries.Count:N0} из {entries.Count:N0}";
        DisplayFooterStatistics();
        UpdateReproductionStepRows();
        UpdateEmptyJournal();
        int sourceCount = selectedDevices.Count == 0 ? entries.Count : selectedDevices.Sum(id => deviceCounts.GetValueOrDefault(id));
        AllHostsCount.Text = sourceCount.ToString("N0");
    }

    private async Task RefreshJournalSize()
    {
        if (closing || refreshingJournalSize) return;
        refreshingJournalSize = true;
        try
        {
            var (usedBytes, diskBytes, limitMegabytes) = await Task.Run(session.ReadJournalStorage);
            if (closing) return;
            footerSize = (usedBytes, limitMegabytes);
            DisplayFooterStatistics();
            journalDiskSizeTip.Text = $"На диске: {JournalFormat.FormatBytes(diskBytes)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            if (closing) return;
            footerSize = (-1, session.JournalLimits.Megabytes);
            DisplayFooterStatistics();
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
        bool hasSources = hosts.Count != 0 || selectedPaths.Count != 0 || applications.Count != 0 || selectedDevices.Count != 0;
        EmptyJournalState.IsVisible = visibleEntries.Count == 0;
        EmptyJournalIcon.Kind = noTraffic ? "Wave" : "Filter";
        EmptyJournal.Text = noTraffic ? "Журнал пуст" : "Нет записей по текущему отбору";
        EmptyJournalHint.Text = noTraffic ? "Записи появятся, когда пойдёт трафик через прокси." :
            EmptyJournalState.IsVisible ? DescribeJournalRestrictions() : "";
        ToolTip.SetTip(EmptyJournalHint, noTraffic ? null : EmptyJournalHint.Text);
        EmptyJournalAction.IsVisible = noTraffic ? !session.Running : hasSearch || hasSources || HasJournalConditions;
        EmptyJournalAction.Content = noTraffic ? AutomationProperties.GetName(CaptureButton) : "Показать весь журнал";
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
        if (selectedDevices.Count > 0) limits.Add(DescribeDevices());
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
        PopulateDevices();
        PopulateApplications();
        Applications.IsVisible = appCounts.Count != 0 || applications.Count != 0;
    }

    private void PopulateApplications()
    {
        var panel = ApplicationChoices;
        var selection = applications;
        SelectedApplicationsCount.Text = selection.Count.ToString();
        SelectedApplicationsBadge.IsVisible = selection.Count > 0;
        ToolTip.SetTip(SelectedApplicationsBadge, $"Выбрано приложений — {selection.Count}");
        applicationBadges.Clear();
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
                var count = applicationBadges[source] = SourceCount(appCounts.GetValueOrDefault(source));
                var choice = SourceChoice(source.DisplayName, selection.Contains(source), count, showFileIcon: source.IsFile,
                    symbol: SourceIcons.ForApplication(source));
                choice.Margin = new Thickness(SourceRowInset, 0, 0, 0);
                ToolTip.SetTip(choice, source.IsFile ? $"Фильтровать запросы из файла «{source.DisplayName}»"
                    : $"Фильтровать запросы приложения «{source.DisplayName}»");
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

    private void HostSearchChanged(object? sender, TextChangedEventArgs e)
    {
        ClearHostSearchButton.IsVisible = !string.IsNullOrEmpty(HostSearch.Text);
        if (ready) PopulateHosts();
    }

    private void ClearHostSearch(object? sender, RoutedEventArgs e)
    {
        HostSearch.Clear();
        HostSearch.Focus();
    }

    private void UrlSearchChanged(object? sender, TextChangedEventArgs e)
    {
        UpdateSearchCommands();
        ScheduleUrlSearch();
    }
    private void ClearUrlSearch(object? sender, RoutedEventArgs e)
    {
        FocusUrlSearch(sender, e);
        UrlSearch.Clear();
    }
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
        if (includeApplications)
        {
            applications.Clear();
            SetDevices([]);
        }
        RefreshSources();
    }

    private void ToggleSidebar(object? sender, RoutedEventArgs e)
    {
        bool show = !HostSidebar.IsVisible;
        var columns = JournalWorkspace.ColumnDefinitions;
        if (!show) sidebarWidth = columns[0].Width;
        columns[0].Width = show ? sidebarWidth : new GridLength(0);
        columns[1].Width = new GridLength(show ? 4 : 0);
        HostSidebar.IsVisible = SidebarSplitter.IsVisible = show;
        HostToggleIcon.Kind = show ? "SidebarOpen" : "SidebarClosed";
        IconGlyph.SetMenuIcon(HostPanelMenu, HostToggleIcon.Kind);
        string label = show ? "Скрыть панель хостов" : "Показать панель хостов";
        HostPanelMenu.Header = label;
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
        ScheduleTimeline();
        int selectedCount = Journal.SelectedItems.Count;
        JournalSelectionBar.IsVisible = selectedCount > 1;
        JournalSelectionCount.Text = $"Выбрано: {selectedCount:N0}";
        var entry = Journal.SelectedItem as Exchange;
        try
        {
            selectedDetails = null;
            ExchangeTitle.Text = entry is null ? "" : $"#{entry.Id}";
            bool tlsEvent = entry?.IsTlsFailure == true;
            ExchangeUrl.Text = tlsEvent ? null : entry?.Request.Url;
            ExchangeUrl.IsVisible = !tlsEvent;
            ConnectionAddress.Text = tlsEvent ? entry?.JournalAddress : null;
            ConnectionAddress.IsVisible = tlsEvent;
            ToolTip.SetTip(ExchangeTitle, entry == null ? null : $"#{entry.Id} · {entry.Request.Method} · {entry.JournalStatus}");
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
        if (journalConfig.Presentation == JournalPresentation.Table)
        {
            settings = settings with { InspectorOnRight = !settings.InspectorOnRight };
            SavePreferences();
        }
        else
        {
            journalConfig = journalConfig.Presentation == JournalPresentation.Feed
                ? journalConfig with { FeedInspectorOnRight = !journalConfig.FeedInspectorOnRight }
                : journalConfig with { TimelineInspectorOnRight = !journalConfig.TimelineInspectorOnRight };
            SaveJournalConfiguration();
        }
        ArrangeInspector();
    }

    private void UpdateExchangeHeader()
    {
        bool twoLines = Inspector.Bounds.Width < 550;
        Grid.SetRow(ExchangeAddressBar, twoLines ? 1 : 0);
        Grid.SetColumn(ExchangeAddressBar, twoLines ? 0 : 2);
        Grid.SetColumnSpan(ExchangeAddressBar, twoLines ? 6 : 1);
        ExchangeStats.IsVisible = Inspector.Bounds.Width > 26 * FontSize;
    }

    private void ArrangeInspector()
    {
        bool show = Journal.SelectedItem != null;
        SelectedMapButton.IsVisible = Journal.SelectedItem is Exchange entry && CanSeedRule(entry);
        bool right = journalConfig.Presentation switch
        {
            JournalPresentation.Feed => journalConfig.FeedInspectorOnRight,
            JournalPresentation.Timeline => journalConfig.TimelineInspectorOnRight,
            _ => settings.InspectorOnRight
        };
        string label = right ? "Показать запрос и ответ снизу" : "Показать запрос и ответ справа";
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
        var state = right ? rightInspectorState : bottomInspectorState;
        if (activeInspectorState != state)
        {
            if (activeInspectorState != null)
            {
                activeInspectorState.RequestTab = RequestInspector.Tabs.SelectedItem as TabItem;
                activeInspectorState.ResponseTab = ResponseInspector.Tabs.SelectedItem as TabItem;
                // Restore the old axis before changing which pair of grid lengths the splitter controls.
                if (expandedPacket != null) SetPacketExpansion(null);
            }
            activeInspectorState = state;
            PacketSplitter.ResizeDirection = right ? GridResizeDirection.Rows : GridResizeDirection.Columns;
            PacketSplitter.ResizeBehavior = GridResizeBehavior.PreviousAndNext;
            if (state.RequestTab is { IsVisible: true }) RequestInspector.Tabs.SelectedItem = state.RequestTab;
            if (state.ResponseTab is { IsVisible: true }) ResponseInspector.Tabs.SelectedItem = state.ResponseTab;
        }
        var target = Journal.SelectedItem is Exchange { IsTlsFailure: true } ? null : state.Expanded;
        if (expandedPacket != target) SetPacketExpansion(target);
    }

    private sealed class InspectorLayoutState
    {
        public PacketInspector? Expanded;
        public TabItem? RequestTab;
        public TabItem? ResponseTab;
    }

    private void TogglePacketExpansion(PacketInspector packet)
    {
        if (activeInspectorState == null) return;
        activeInspectorState.Expanded = expandedPacket == packet ? null : packet;
        SetPacketExpansion(activeInspectorState.Expanded);
    }

    private void SetPacketExpansion(PacketInspector? packet)
    {
        bool stacked = PacketSplitter.ResizeDirection == GridResizeDirection.Rows;
        var rows = PacketRegion.RowDefinitions;
        var columns = PacketRegion.ColumnDefinitions;
        if (expandedPacket == null && packet != null)
            packetSplit = stacked ? (rows[0].Height, rows[2].Height) : (columns[0].Width, columns[2].Width);

        var collapsed = stacked ? GridLength.Auto : new GridLength(36);
        var request = packet == null ? packetSplit.Request : packet == RequestInspector ? GridLength.Star : collapsed;
        var response = packet == null ? packetSplit.Response : packet == ResponseInspector ? GridLength.Star : collapsed;
        if (stacked)
            (rows[0].Height, rows[2].Height) = (request, response);
        else
            (columns[0].Width, columns[2].Width) = (request, response);

        expandedPacket = packet;
        PacketSplitter.IsEnabled = packet == null;
        RequestInspector.SetExpansion(packet, stacked);
        ResponseInspector.SetExpansion(packet, stacked);
    }

    private void ToggleWrap(object? sender, RoutedEventArgs e)
    {
        settings = settings with { Wrap = !settings.Wrap };
        UpdateWrap();
        SavePreferences();
    }

    private void UpdateWrap()
    {
        WrapMenu.Header = settings.Wrap ? "Выключить перенос строк" : "Включить перенос строк";
        IconGlyph.SetMenuIcon(WrapMenu, settings.Wrap ? "Unwrap" : "Wrap");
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
            var files = await this.OpenFilePickerAsync(new FilePickerOpenOptions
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
            var file = await this.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Экспорт HAR", SuggestedFileName = "tracedesk.har", DefaultExtension = "har", FileTypeChoices = [HarFile]
            });
            if (file is null) return;
            string path = file.TryGetLocalPath() ?? throw new IOException("Выберите локальный файл для экспорта.");
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                int skipped = await Task.Run(() =>
                {
                    using var archive = File.Create(temp);
                    return session.WriteHar(archive, selected?.Select(row => row.Id).ToArray());
                });
                File.Move(temp, path, true);
                if (skipped > 0) Feedback.Text = $"HAR сохранён. Пропущено событий TLS без HTTP-запроса: {skipped}.";
            }
            finally { File.Delete(temp); }
        }
        catch (Exception ex) { Feedback.Text = ex.Message; }
    }

    private Task<bool> Dialog(string title, Control content, string? action = null, Window? owner = null,
        Func<bool>? validate = null, Func<object?>? draft = null, Action<Action>? watch = null, Func<Task<bool>>? saveAsync = null)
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
            if (saveAsync != null)
                dialog.Closing += (_, e) => { if (!dialog.IsEnabled) e.Cancel = true; };
            confirm.Click += async (_, _) =>
            {
                if (!dialog.IsEnabled || !confirm.IsEnabled || validate?.Invoke() == false) return;
                if (saveAsync != null)
                {
                    dialog.IsEnabled = false;
                    try
                    {
                        pendingDialogSave = saveAsync();
                        if (!await pendingDialogSave) return;
                    }
                    finally
                    {
                        pendingDialogSave = null;
                        dialog.IsEnabled = true;
                    }
                }
                dialog.Close(true);
            };
            buttons.Children.Add(confirm);
        }
        return WindowChrome.ShowDialog<bool>(dialog, owner ?? this);
    }
}
