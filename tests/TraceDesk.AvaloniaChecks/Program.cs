using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using TraceDesk.Core;

AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .SetupWithoutStarting();
AvaloniaSynchronizationContext.InstallIfNeeded();

var directory = Directory.CreateTempSubdirectory("tracedesk-ui-check-");
File.WriteAllText(Path.Combine(directory.FullName, "window.json"), """{"Port":18123}""");
var proxy = SystemProxyConnection.Create(directory.FullName);
var owner = new MainWindow(directory.FullName, proxy);
owner.Show();
try
{
    Call(owner, "OpenTour", null, new RoutedEventArgs());
    var tour = owner.OwnedWindows.Single(w => w.Title == "Знакомство с TraceDesk");
    if (!OperatingSystem.IsMacOS())
        Check(owner.Icon != null && ReferenceEquals(tour.Icon, owner.Icon), "tour uses the TraceDesk window icon");
    Check(tour.GetVisualDescendants().OfType<TextBlock>().Any(t =>
        t.Text?.Contains("127.0.0.1:18123") == true && t.Text.Contains("Порт прослушивания")),
        "guide shows the configured port and where to change it");
    tour.Close();
    var capture = owner.FindControl<Button>("CaptureButton")!;
    capture.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    var modes = (MenuFlyout)Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout(capture)!;
    var modesOffered = modes.Items.OfType<MenuItem>().Select(AutomationProperties.GetName).ToArray();
    Check(modes.IsOpen && owner.FindControl<TextBlock>("CaptureLabel")!.Text == "Начать захват"
        && !Field<TraceSession>(owner, "session").Running && modesOffered.Contains("Начать ручной захват")
        && (proxy == null ? modesOffered.Length == 1 : modesOffered.Contains($"Подключить прокси {proxy.PlatformName}")),
        "start capture opens the applicable modes without starting the listener");
    modes.Hide();
    var responseInspector = owner.FindControl<PacketInspector>("ResponseInspector")!;
    var timingTab = responseInspector.FindControl<TabItem>("TimingTab")!;
    Check(timingTab.IsVisible && !owner.FindControl<PacketInspector>("RequestInspector")!.FindControl<TabItem>("TimingTab")!.IsVisible,
        "timings tab belongs to the response inspector");
    Check(Field<TraceSession>(owner, "session").Timings == TimingMode.Basic, "existing preferences default to basic timings");
    responseInspector.FindControl<TabControl>("Tabs")!.SelectedItem = timingTab;
    responseInspector.Show(new Exchange { Request = new() { Url = "http://localhost/" }, Response = new(),
        Timings = new([new(TimingStage.Headers, 1600)], true, new(null, null, null, true)) });
    Check(responseInspector.FindControl<StackPanel>("TimingRows")!.Children.OfType<TextBlock>()
        .Any(t => t.Text?.Contains("использовано открытое") == true), "warm connection is identified");
    responseInspector.Show(null);
    Check(responseInspector.FindControl<StackPanel>("TimingRows")!.Children.Count == 0, "selection clears timings");
    foreach (var mode in new[] { TimingMode.Diagnostic, TimingMode.Off, TimingMode.Basic })
    {
        Call(owner, "EditGeneralSettings", null, new RoutedEventArgs());
        var dialog = owner.OwnedWindows.Single(w => w.Title == "Общие настройки");
        dialog.GetVisualDescendants().OfType<ComboBox>().Single().SelectedIndex = (int)mode;
        dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Сохранить"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(() => Field<TraceSession>(owner, "session").Timings == mode);
        using var preferences = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "window.json")));
        Check(preferences.RootElement.GetProperty("Timings").GetInt32() == (int)mode, $"saved timing mode: {mode}");
    }
    CheckAppearanceMenu(owner);
    CheckHostUpdates(owner);
    CheckComparison(owner);
    CheckEvictedPair(owner);
    CheckSearchIndex();
}
finally
{
    owner.Close();
    Wait(() => !owner.IsVisible);
    directory.Delete(true);
}

static void CheckAppearanceMenu(MainWindow owner)
{
    var menu = owner.FindControl<Menu>("CaptionMenu")!;
    var settings = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "_Настройки"));
    var view = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "_Вид"));
    Check(settings.Items.Contains(owner.FindControl<MenuItem>("WrapMenu")!) &&
        view.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Шрифт и масштаб…")).Icon is IconGlyph { Kind: "Typography" },
        "wrap in Settings and typography icon in View");
    settings.IsSubMenuOpen = true;
    var wrap = owner.FindControl<MenuItem>("WrapMenu")!;
    bool original = wrap.IsChecked;
    wrap.IsChecked = true;
    Wait(() => wrap.GetVisualDescendants().OfType<ContentControl>().Any(c => c.Name == "PART_ToggleIconPresenter" && c.Bounds.Width > 0));
    var tick = wrap.GetVisualDescendants().OfType<ContentControl>().Single(c => c.Name == "PART_ToggleIconPresenter");
    var label = wrap.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().Single(c => c.Name == "PART_HeaderPresenter");
    Check(tick.IsVisible && tick.Bounds.X >= label.Bounds.Right, "wrap checkmark appears to the right of the label");
    wrap.IsChecked = false;
    Check(!tick.IsVisible, "wrap checkmark disappears when unchecked");
    wrap.IsChecked = original;
    settings.IsSubMenuOpen = false;
    var themes = owner.FindControl<MenuItem>("ThemeMenu")!.Items.OfType<MenuItem>().ToArray();
    Check(themes.Length == App.Themes.Length && themes.All(i => i.Icon is Border { Child: Border }),
        "each theme has a background and accent swatch");
    Call(owner, "EditAppearance", null, new RoutedEventArgs());
    var dialog = owner.OwnedWindows.Single(w => w.Title == "Шрифт и масштаб");
    var fonts = dialog.GetVisualDescendants().OfType<ComboBox>().Where(c => c.Items.Contains("Системный")).ToArray();
    Check(fonts.Length == 2 && fonts.All(c => c.Items.Contains("DejaVu Sans Mono") && c.Items.Contains("Monaco")),
        "both font selectors offer DejaVu Sans Mono and Monaco");
    dialog.Close();
}

static void CheckHostUpdates(MainWindow owner)
{
    var session = Field<TraceSession>(owner, "session");
    void Add(string host, string path)
    {
        session.Import([new(new Packet { Url = "https://" + host + path }, new Packet { Status = 200 }, DateTimeOffset.Now, 0)]);
        Call(owner, "RefreshJournal");
    }

    Add("a.test", "/first");
    Call(owner, "TogglePinnedHost", "a.test");
    Field<HashSet<(string, string)>>(owner, "openedPaths").Add(("a.test", ""));
    Call(owner, "PopulateHosts", false);
    var panels = Field<Dictionary<string, StackPanel>>(owner, "pathPanels");
    var original = panels["a.test"].Children.Single();
    Add("b.test", "/one");
    Add("b.test", "/two");
    Add("a.test", "/first");
    Check(ReferenceEquals(original, panels["a.test"].Children.Single()), "unrelated traffic and duplicate paths preserve the expanded tree");
    Add("a.test", "/second");
    Check(panels["a.test"].Children.Count == 2, "new path in open host appears");
    session.Remove(session.Snapshot().Single(x => x.Path == "/second").Id);
    Call(owner, "RefreshJournal");
    Check(panels["a.test"].Children.Count == 1, "last removed path disappears");
}

static void CheckComparison(MainWindow owner)
{
    var loads = new int[150];
    var entries = Enumerable.Range(0, loads.Length).Select(i => new Exchange
    {
        Id = i + 1, Request = new Packet { Url = "https://example.test/items" },
        Response = new Packet { Status = 200, Text = $"first{i}\n" + string.Join('\n', Enumerable.Range(1, 200).Select(n => $"same {n}")) + $"\nlast{i}" },
        LoadDetails = () =>
        {
            if (Dispatcher.UIThread.CheckAccess()) throw new Exception("Journal detail loading ran on the UI thread");
            Interlocked.Increment(ref loads[i]);
            return i == loads.Length - 1 ? throw new JournalEntryExpiredException() : new object();
        }
    }).ToArray();
    var compare = new ExchangeComparison(owner);
    var window = new Window { Width = 1000, Height = 500, Content = compare };
    window.Show();
    try
    {
        compare.AddEntries(entries);
        var next = compare.FindControl<Button>("NextDifference")!;
        var position = compare.FindControl<TextBlock>("DifferencePosition")!;
        Wait(() => compare.FindControl<StackPanel>("DifferenceNavigation")!.IsVisible);
        Check(loads.Take(2).All(n => n == 1) && loads.Skip(2).All(n => n == 0), "150 candidates load only the active pair");
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click(next);
        Check(position.Text == "Изменение 1 из 2", "first difference selected");
        Click(compare.FindControl<Button>("LeftSearchButton")!);
        var box = compare.GetVisualDescendants().OfType<TextBox>().Single(x => AutomationProperties.GetName(x) == "Найти слева");
        box.Text = "first";
        box.Text = "same 199";
        Wait(() => compare.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == "1 из 1"));
        Check(position.Text == "Изменение 1 из 2", "search inside a folded block preserves the difference");
        Click(next);
        Check(position.Text == "Изменение 2 из 2", "next difference continues from the original selection");
        compare.AddEntries([entries[^1]], selectRight: true);
        Wait(() => compare.FindControl<TextBlock>("Summary")!.Text?.Contains("удалены из журнала") == true);
        Check(loads[^1] == 1, "expired candidate is reported when selected");
    }
    finally { compare.Stop(); window.Close(); }
}

static void CheckEvictedPair(MainWindow owner)
{
    var session = Field<TraceSession>(owner, "session");
    session.Import(Enumerable.Range(1, 3).Select(i => new JournalImport.Entry(
        new Packet { Url = "https://retention.test/" + i }, new Packet { Status = 200, Text = $"item {i}" }, DateTimeOffset.Now, 0)));
    var rows = session.Snapshot().Where(row => row.Host == "retention.test").ToArray();
    var compare = new ExchangeComparison(owner);
    try
    {
        compare.AddEntries(rows);
        var differences = compare.FindControl<StackPanel>("DifferenceNavigation")!;
        Wait(() => differences.IsVisible);
        foreach (var row in rows) session.Remove(row.Id);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        compare.AddEntries([rows[0]]);
        Wait(() => differences.IsVisible);
        Check(rows[0].Response.Text != rows[1].Response.Text, "active pair remains readable after eviction and collection");
        compare.AddEntries([rows[2]], selectRight: true);
        Wait(() => compare.FindControl<TextBlock>("Summary")!.Text?.Contains("удалены из журнала") == true);
        Console.WriteLine("PASS unselected body is released after eviction");
    }
    finally { compare.Stop(); }
}

static void CheckSearchIndex()
{
    var rows = new[] { new ComparedLine(1, "no hits", 1, ""), new ComparedLine(2, new string('a', 8192), 2, "aa") };
    var hits = DiffSearchResults.Find(rows, false, false, "aa", default);
    Check(hits.Count == 4096 && Enumerable.Range(0, hits.Count).All(i => hits[i] == (1, 2 * i, 2)), "all offsets across sparse search anchors");
    Check(DiffSearchResults.Find(rows, true, false, "aa", default).Count == 1, "search stays on its side");
    try { DiffSearchResults.Find(rows, false, false, "a", new CancellationToken(true)); }
    catch (OperationCanceledException) { Console.WriteLine("PASS canceled search"); return; }
    throw new Exception("Search ignored cancellation");
}

static T Field<T>(object target, string name) =>
    (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

static void Call(object target, string name, params object?[] args) =>
    target.GetType().GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
        .Single(x => x.Name == name && x.GetParameters().Length == args.Length).Invoke(target, args);

static void Wait(Func<bool> done)
{
    var watch = Stopwatch.StartNew();
    while (!done() && watch.Elapsed < TimeSpan.FromSeconds(10))
    {
        using var slice = new CancellationTokenSource(TimeSpan.FromMilliseconds(15));
        Dispatcher.UIThread.MainLoop(slice.Token);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
    }
    if (!done()) throw new TimeoutException("Timed out waiting for the UI");
}

static void Check(bool success, string label)
{
    if (!success) throw new Exception(label);
    Console.WriteLine("PASS " + label);
}
