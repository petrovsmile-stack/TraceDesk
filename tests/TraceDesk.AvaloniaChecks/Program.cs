using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using TraceDesk.Core;

if (args is ["--verify-nss"]) { NssTrustChecks.Run(); return; }

if (args is ["--inspect-proxyman", var profileDirectory])
{
    var profile = ProxymanProfile.Read(profileDirectory);
    Console.WriteLine($"Breakpoints={profile.Breakpoints.Count} Scripts={profile.Scripts.Count} Maps={profile.Maps.Count} " +
        $"Pinned={profile.Pinned.Count} Include={profile.Included.Count} Exclude={profile.Excluded.Count} " +
        $"HTTPS={profile.Https.Count} Port={profile.Port} Warnings={profile.Warnings.Count}");
    foreach (var group in profile.Warnings.GroupBy(w => (w.Result, w.Category)))
        Console.WriteLine($"{group.Key.Result} {group.Key.Category}: {group.Count()}");
    return;
}

DiagnosticsChecks.Run();
if (args is ["--verify-diagnostics"]) return;

if (args.Length == 0 || args is ["--verify-profile-location"]) ProfileLocationChecks.Run();
if (args is ["--verify-profile-location"]) return;

if (args.Length == 0 || args is ["--verify-updates"])
{
    await ReleaseUpdateChecks.RunAsync();
    await UpdatePackageChecks.RunAsync();
}

AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .SetupWithoutStarting();
AvaloniaSynchronizationContext.InstallIfNeeded();

if (args.Length == 0 || args is ["--verify-keyring"] or ["--verify-keyring", _])
{
    CertificatePasswordChecks.Run(Wait, args.Length == 2 ? args[1] : null);
    if (args.Length != 0) return;
}

if (args.Length == 0 || args is ["--verify-browser-trust"] or ["--verify-browser-trust", _])
{
    MacTrustChecks.Run();
    foreach (var kind in Enum.GetValues<BrowserTrustStore>())
    {
        var profile = Directory.CreateTempSubdirectory("tracedesk-browser-trust-");
        var store = new BrowserTrustChecks.Store(kind);
        var window = new MainWindow(profile.FullName, null) { BrowserTrust = store };
        try
        {
            window.Show();
            BrowserTrustChecks.Run(window, Field<TraceSession>(window, "session"), store, Wait,
                args.Length == 2 ? Path.Combine(args[1], kind.ToString()) : null);
        }
        finally
        {
            window.Close();
            Wait(() => !window.IsVisible);
            profile.Delete(true);
        }
    }
    if (args.Length != 0) return;
}

if (OperatingSystem.IsWindows() && (args.Length == 0 || args is ["--verify-caption-menu"]))
{
    var captionProfile = Directory.CreateTempSubdirectory("tracedesk-caption-check-");
    var captionWindow = new MainWindow(captionProfile.FullName, SystemProxyConnection.Create(captionProfile.FullName));
    try
    {
        captionWindow.Show();
        CheckCompactMainCaption(captionWindow);
    }
    finally
    {
        captionWindow.Close();
        Wait(() => !captionWindow.IsVisible);
        captionProfile.Delete(true);
    }
}

if (args.Length == 0 || args is ["--verify-devices"])
{
    var profile = Directory.CreateTempSubdirectory("tracedesk-devices-ui-");
    var window = new MainWindow(profile.FullName, SystemProxyConnection.Create(profile.FullName));
    try
    {
        window.Show();
        CheckDevices(window, profile.FullName);
    }
    finally
    {
        window.Close();
        Wait(() => !window.IsVisible);
        profile.Delete(true);
    }
    if (args.Length != 0) return;
}

var directory = Directory.CreateTempSubdirectory("tracedesk-ui-check-");
File.WriteAllText(Path.Combine(directory.FullName, "window.json"), """{"Port":18123}""");
if (args is ["--verify-alias-rule-order"]) AliasRuleOrderChecks.Seed(directory.FullName);
if (args is ["--verify-journal-toolbar"] or ["--verify-journal-toolbar", _])
    File.WriteAllText(Path.Combine(directory.FullName, "journal-ui.json"),
        """{"Toolbar":{"Inline":{"Hosts":true,"Steps":true,"Palette":true,"Colors":true,"Layout":true,"View":true}}}""");
if (args is ["--verify-toolbar-settings"] or ["--verify-toolbar-settings", _])
    JournalToolbarSettingsChecks.Seed(directory.FullName);
var captureTest = args is ["--verify-capture-menu"] or ["--verify-capture-menu", _];
var testSettings = captureTest ? new CaptureTestSettings() : null;
var proxy = testSettings != null ? new SystemProxyConnection(directory.FullName, new WindowsSystemProxy(testSettings)) : SystemProxyConnection.Create(directory.FullName);
var owner = new MainWindow(directory.FullName, proxy);
owner.Show();
try
{
    if (captureTest)
    {
        CheckCaptureMenu(owner, testSettings!, args.Length == 2 ? args[1] : null);
        return;
    }
    if (args is ["--verify-builder"] or ["--verify-builder", _])
    {
        CheckBuilderEditor(owner, args.Length > 1 ? args[1] : null);
        return;
    }
    if (args.Length == 0 || args is ["--verify-cache"] or ["--verify-cache", _])
    {
        CacheUiChecks.Run(owner, Field<TraceSession>(owner, "session").Rules, Wait, args.Length == 2 ? args[1] : null);
        if (args.Length != 0) return;
    }
    if (args is ["--verify-footer"] or ["--verify-footer", _])
    {
        CheckJournalFooter(owner, args.Length == 2 ? args[1] : null);
        return;
    }
    if (args.Length == 0 || args is ["--verify-pause-queue"] or ["--verify-pause-queue", _])
    {
        PauseQueueChecks.Run(owner, Field<TraceSession>(owner, "session").Rules, Wait, args.Length == 2 ? args[1] : null);
        if (args.Length != 0) return;
    }
    if (args is ["--verify-presentation"] or ["--verify-presentation", _])
    {
        JournalPresentationChecks.Run(owner, Field<TraceSession>(owner, "session"), Wait, directory.FullName,
            args.Length == 2 ? args[1] : null);
        return;
    }
    if (args is ["--verify-appearance"] or ["--verify-appearance", _])
    {
        AppearanceChecks.Run(owner, directory.FullName, Wait, args.Length == 2 ? args[1] : null);
        return;
    }
    if (args is ["--verify-settings"] or ["--verify-settings", _])
    {
        SettingsChecks.Run(owner, directory.FullName, Field<TraceSession>(owner, "session"), Wait,
            args.Length == 2 ? args[1] : null);
        CheckAppearanceMenu(owner);
        CheckThemeMenu(owner);
        CheckNativeCaptionMenu(owner);
        CheckShortcutRecording(owner);
        AppearanceChecks.Run(owner, directory.FullName, Wait, args.Length == 2 ? args[1] : null);
        return;
    }
    if (args is ["--verify-phone-help"])
    {
        CheckPhoneCertificateUi(owner);
        CheckLivePhoneHelp(owner);
        return;
    }
    if (args is ["--verify-alias-rule-order"])
    {
        AliasRuleOrderChecks.Run(owner, directory.FullName, Field<TraceSession>(owner, "session"), Wait);
        return;
    }
    if (args.Length == 0 || args is ["--verify-updates"])
    {
        ReleaseUpdateChecks.CheckStartup(owner, Wait);
        ReleaseUpdateChecks.CheckConfirmations(owner, Wait);
    }
    if (args is ["--verify-updates"]) return;

    if (args.Length == 0 || args is ["--verify-bug-report"])
    {
        CheckBugReport(owner, directory.FullName);
        if (args.Length != 0) { CheckTlsJournalRows(owner); return; }
    }
    if (args is ["--verify-api-catalog"])
    {
        ApiCatalogChecks.Run(owner, directory.FullName);
        return;
    }
    if (args is ["--verify-journal-autoscroll"] or ["--verify-journal-autoscroll", _])
    {
        CheckJournalAutoScrollSelection(owner, args.Length == 2 ? args[1] : null);
        return;
    }
    if (args is ["--verify-repeat-intervals"])
    {
        RequestRepeatUiChecks.Run(owner, directory.FullName, Field<TraceSession>(owner, "session"), Wait);
        return;
    }
    if (args.Length == 0 || args is ["--verify-request-editor"])
    {
        var app = (App)Application.Current!;
        string previousTheme = app.CurrentThemeKey;
        app.ApplyTheme("Studio");
        CheckRequestEditor(owner, replay: true);
        CheckJournalReplay(owner);
        app.ApplyTheme("Harbor");
        CheckRequestEditor(owner, replay: false);
        app.ApplyTheme(previousTheme);
        if (args.Length != 0) return;
    }
    if (args is ["--verify-method-summary"] or ["--verify-method-summary", _])
    {
        MethodSummaryChecks.Run(owner, Field<TraceSession>(owner, "session"), Wait, args.Length > 1 ? args[1] : null);
        return;
    }
    if (args is ["--verify-traffic-workspaces"])
    {
        CheckTrafficWorkspaces(owner);
        return;
    }
    if (args is ["--verify-script-examples"])
    {
        CheckExampleInsertion(owner, new Exchange { Id = 1, Request = new() { Url = "https://demo.test/items" },
            Response = new() { Status = 503, Text = """{"available":true}""", Headers = [new("Content-Type","application/json")] } });
        return;
    }
    if (args is ["--verify-proxyman-import"])
    {
        CheckProxymanImport(owner, directory.FullName);
        return;
    }
    if (args is ["--verify-reproduction-steps"])
    {
        CheckReproductionSteps(owner);
        return;
    }
    if (args is ["--verify-json-table"] or ["--verify-json-table", _])
    {
        CheckJsonTable(owner, args.Length == 2 ? args[1] : null);
        return;
    }
    if (args.Length == 0 || args is ["--verify-timings"] or ["--verify-timings", _])
    {
        TimingChecks.Run(args.Length == 2 ? args[1] : null);
        if (args.Length != 0) return;
    }
    if (args is ["--verify-inspector"] or ["--verify-inspector", _])
    {
        CheckInspectorTabs(owner);
        CheckInspectorProportions(owner, args.Length == 2 ? args[1] : null);
        CheckTransformControls(owner);
        CheckJournalInspector(owner);
        CheckRawInspectors(owner);
        CheckJournalWebSocketIndicator(owner);
        return;
    }
    if (args is ["--verify-hosts"])
    {
        CheckHostUpdates(owner);
        CheckImportedFileSources(owner);
        CheckApplicationIcons(owner);
        return;
    }
    if (args is ["--verify-toolbar-settings"] or ["--verify-toolbar-settings", _])
    {
        JournalToolbarSettingsChecks.Run(owner, directory.FullName, Field<TraceSession>(owner, "session"), Wait,
            args.Length == 2 ? args[1] : null);
        return;
    }
    if (args is ["--verify-journal-toolbar"] or ["--verify-journal-toolbar", _])
    {
        CheckCaptureIcons(owner, args.Length == 2 ? args[1] : null);
        CheckJournalToolbarSizing(owner);
        CheckJournalFilterAppearance(owner);
        CheckJournalFilterEditor(owner, args.Length == 2 ? args[1] : null);
        return;
    }
    if (args is ["--verify-journal-colors"] or ["--verify-journal-colors", _])
    {
        JournalColorChecks.Run(owner, Field<TraceSession>(owner, "session"), directory.FullName, Wait,
            args.Length == 2 ? args[1] : null);
        return;
    }
    if (args is ["--verify-caption-menu"])
    {
        CheckThemeMenu(owner);
        CheckNativeCaptionMenu(owner);
        CheckPauseQueueWindow(owner);
        return;
    }
    if (args is ["--verify-selection-actions"])
    {
        CheckJournalSelectionActions(owner);
        return;
    }
    if (args is ["--verify-journal-cells"] or ["--verify-journal-cells", _])
    {
        JournalCellChecks.Run(owner, Field<TraceSession>(owner, "session"), Wait, args.Length == 2 ? args[1] : null);
        return;
    }
    if (args is ["--verify-comparison"] or ["--verify-comparison", _])
    {
        CheckComparisonMatch(owner, args.Length == 2 ? args[1] : null);
        CheckComparisonSettings(owner);
        CheckComparisonFieldInspector(owner);
        CheckComparison(owner);
        CheckComparisonComments(owner);
        CheckComparisonInlineChanges(owner);
        CheckJsonComparisonAlignment(owner, ignoreOrder: false);
        CheckJsonComparisonAlignment(owner, ignoreOrder: true);
        CheckInlineComparison(owner, args.Length == 2 ? args[1] : null);
        CheckComparisonScroll(owner);
        return;
    }
    if (args is ["--verify-journal-cleanup"])
    {
        JournalCleanupChecks.Run(owner, Field<TraceSession>(owner, "session"), Wait);
        return;
    }

    CheckRuleEditors(owner, args is ["--verify-rule-editors", var shots] ? shots : null);
    if (args is ["--verify-rule-editors"] or ["--verify-rule-editors", _]) return;
    Call(owner, "ShowAbout", null, new RoutedEventArgs());
    var about = owner.OwnedWindows.Single(w => w.Title == "О программе");
    Check(about.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "TraceDesk"),
        "About shows the product name");
    var version = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
        .InformationalVersion.Split('+', 2)[0];
    Check(about.GetVisualDescendants().OfType<SelectableTextBlock>().Any(label => label.Text == $"Версия {version}"),
        "About shows the application release version");
    about.Close();

    Call(owner, "OpenTour", null, new RoutedEventArgs());
    var tour = owner.OwnedWindows.Single(w => w.Title == "Знакомство с TraceDesk");
    if (!OperatingSystem.IsMacOS())
        Check(owner.Icon != null && ReferenceEquals(tour.Icon, owner.Icon), "tour uses the TraceDesk window icon");
    Check(tour.GetVisualDescendants().OfType<TextBlock>().Any(t =>
        t.Text?.Contains("127.0.0.1:18123") == true && t.Text.Contains("Порт прослушивания")),
        "guide shows the configured port and where to change it");
    tour.Close();
    var capture = owner.FindControl<Button>("CaptureButton")!;
    var options = owner.FindControl<Button>("CaptureOptionsButton")!;
    Check(AutomationProperties.GetName(capture) == "Запустить прокси · Вручную" && options.IsVisible == (proxy != null),
        "first launch is manual and only supported platforms offer settings");
    if (proxy != null)
    {
        options.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var modes = Field<Flyout>(owner, "captureMenu");
        var offered = ((StackPanel)modes.Content!).Children.OfType<Button>().Select(AutomationProperties.GetName).ToArray();
        Check(modes.IsOpen && !Field<TraceSession>(owner, "session").Running && offered.Contains(proxy.PlatformName)
            && offered.Contains($"{proxy.PlatformName} + localhost") == proxy.SupportsLocalhostCapture,
            "settings offer the applicable modes without starting the listener");
        modes.Hide();
    }
    CheckCertificatePrompt(owner, directory.FullName);
    CheckPhoneCertificateUi(owner);
    var responseInspector = owner.FindControl<PacketInspector>("ResponseInspector")!;
    var timingTab = responseInspector.FindControl<TabItem>("TimingTab")!;
    Check(timingTab.IsVisible && !owner.FindControl<PacketInspector>("RequestInspector")!.FindControl<TabItem>("TimingTab")!.IsVisible,
        "timings tab belongs to the response inspector");
    Check(Field<TraceSession>(owner, "session").Timings == TimingMode.Basic, "existing preferences default to basic timings");
    responseInspector.FindControl<TabControl>("Tabs")!.SelectedItem = timingTab;
    responseInspector.Show(new Exchange { Request = new() { Url = "http://localhost/" }, Response = new(),
        Timings = new([new(TimingStage.Headers, 1600)], true, new(null, null, null, true)) });
    Check(responseInspector.FindControl<StackPanel>("TimingRows")!.Children.OfType<TextBlock>()
        .Any(t => t.Text?.Contains("Уже открыто") == true), "warm connection is identified");
    responseInspector.Show(null);
    Check(responseInspector.FindControl<StackPanel>("TimingRows")!.Children.Count == 0, "selection clears timings");
    var settingsSession = Field<TraceSession>(owner, "session");
    // Holding a second writer exposes accidental synchronous journal maintenance on Save.
    using (var competingWriter = new JournalDatabase(settingsSession.JournalPath))
    {
        competingWriter.Execute("BEGIN IMMEDIATE");
        foreach (var mode in new[] { TimingMode.Diagnostic, TimingMode.Off, TimingMode.Basic })
        {
            var settingsDialog = SettingsChecks.Open(owner, "SettingsConnection");
            var choices = settingsDialog.GetVisualDescendants().OfType<ComboBox>();
            var network = choices.Single(box => box.Name == "NetworkProxyAddress");
            Check(network.SelectedItem?.ToString() == "Только этот компьютер", "existing preferences keep capture on loopback");
            choices.Single(box => box.Name == "CaptureTimingMode").SelectedIndex = (int)mode;
            settingsDialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Сохранить"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => settingsSession.Timings == mode);
            using var preferences = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "window.json")));
            Check(preferences.RootElement.GetProperty("Timings").GetInt32() == (int)mode, $"saved timing mode: {mode}");
        }
        var dialog = SettingsChecks.Open(owner, "SettingsStorage");
        var limits = settingsSession.JournalLimits;
        dialog.GetVisualDescendants().OfType<NumericUpDown>().Single(input => input.Value == limits.Requests).Value = limits.Requests + 1;
        dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Сохранить"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(dialog.IsVisible && !dialog.IsEnabled, "UI returns while the new journal limit is waiting for SQLite");
        competingWriter.Execute("ROLLBACK");
        Wait(() => !dialog.IsVisible);
        Check(settingsSession.JournalLimits.Requests == limits.Requests + 1, "new limit is applied after the lock is released");
    }
    CheckAppearanceMenu(owner);
    CheckThemeMenu(owner);
    CheckNativeCaptionMenu(owner);
    CheckPauseQueueWindow(owner);
    CheckShortcutRecording(owner);
    CheckHostUpdates(owner);
    CheckImportedFileSources(owner);
    CheckApplicationIcons(owner);
    CheckJournalToolbarSizing(owner);
    var statusLabel = owner.FindControl<TextBlock>("CaptureState")!;
    var address = owner.FindControl<Button>("Listener")!.GetVisualDescendants().OfType<TextBlock>().Single();
    var indicator = owner.FindControl<Avalonia.Controls.Shapes.Ellipse>("CaptureLight")!;
    double CenterY(Control control) => control.TranslatePoint(new Rect(control.Bounds.Size).Center, owner)!.Value.Y;
    var hostField = owner.FindControl<TextBox>("HostSearch")!;
    var header = (Grid)owner.FindControl<TextBlock>("HostHeading")!.Parent!;
    var sources = owner.FindControl<ScrollViewer>("SourcesScroll")!;
    double Top(Control control) => control.TranslatePoint(default, owner)!.Value.Y;
    Check(hostField.Bounds.Height == 30 &&
        Top(hostField) - (Top(header) + header.Bounds.Height) == 3 &&
        Top(sources) - (Top(hostField) + hostField.Bounds.Height) == 3,
        "host search keeps its height and vertical spacing");
    Check(statusLabel.FontFamily.Equals(address.FontFamily) && statusLabel.FontSize == address.FontSize
        && Math.Abs(CenterY(address) - CenterY(statusLabel)) <= 1 && Math.Abs(CenterY(indicator) - CenterY(statusLabel)) <= 1,
        "capture indicator, status and proxy address align on the same line");
    CheckInspectorProportions(owner);
    CheckTransformControls(owner);
    CheckRawInspectors(owner);
    CheckJournalInspector(owner);
    CheckInspectorTabs(owner);
    CheckDurationEditor(owner);
    CheckJournalSelectionActions(owner);
    CheckComparisonMatch(owner);
    CheckComparisonSettings(owner);
    CheckComparison(owner);
    CheckComparisonComments(owner);
    CheckComparisonInlineChanges(owner);
    CheckJsonComparisonAlignment(owner, ignoreOrder: false);
    CheckJsonComparisonAlignment(owner, ignoreOrder: true);
    CheckInlineComparison(owner);
    CheckComparisonFieldInspector(owner);
    CheckComparisonScroll(owner);
    CheckEvictedPair(owner);
    CheckSearchIndex();
    CheckJournalFilterAppearance(owner);
    CheckJournalFilterEditor(owner);
    CheckProxymanImport(owner, directory.FullName);
    CheckJournalAutoScrollSelection(owner);
    CheckJournalWebSocketIndicator(owner);
}
finally
{
    if (owner.IsVisible) owner.Close();
    Wait(() => !owner.IsVisible);
    directory.Delete(true);
}

static void CheckJournalFilterAppearance(MainWindow owner)
{
    Call(owner, "EditAdvancedFilters", null, new RoutedEventArgs());
    var dialog = owner.OwnedWindows.Single(w => w.Title == "Фильтры журнала");
    var app = (App)Application.Current!;
    try
    {
        Wait(() => dialog.GetVisualDescendants().OfType<CheckBox>().Any());
        var method = dialog.GetVisualDescendants().OfType<ComboBox>()
            .Single(box => AutomationProperties.GetName(box) == "Метод запроса");
        var quickFilters = dialog.GetVisualDescendants().OfType<ToggleButton>()
            .Where(chip => chip.Classes.Contains("quickFilter")).ToDictionary(chip => AutomationProperties.GetName(chip)!);
        var status = quickFilters["5xx"];
        string[] tinted = ["HTTP", "HTTPS", "WS", "1xx", "2xx", "3xx", "4xx", "5xx"];
        foreach (var name in tinted) quickFilters[name].IsChecked = true;
        var condition = dialog.GetVisualDescendants().OfType<CheckBox>()
            .Single(box => AutomationProperties.GetName(box) == "Учитывать условие");
        Point Position(Control control) => control.TranslatePoint(default, dialog)!.Value;
        IconGlyph Tick() => condition.GetVisualDescendants().OfType<IconGlyph>().Single(icon => icon.Name == "Tick");

        foreach (var theme in new[] { "Paper", "Midnight", "Harbor", "Signal", "Midnight" })
        {
            app.ApplyTheme(theme);
            Wait(() => Equals(Tick().Foreground, app.Resources["OnAccent"]));
            Check(condition.IsChecked == true && Tick().IsEffectivelyVisible, $"checked filter condition keeps its mark in {theme}");

            using var frame = dialog.CaptureRenderedFrame()!;
            using var encoded = new MemoryStream();
            frame.Save(encoded);
            encoded.Position = 0;
            using var bitmap = SkiaSharp.SKBitmap.Decode(encoded);
            foreach (var name in tinted)
            {
                var chip = quickFilters[name];
                var face = chip.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().Single();
                Check(face.Background is ISolidColorBrush { Opacity: > 0 and < 1 } tint &&
                    face.Foreground is ISolidColorBrush ink && ink.Color == tint.Color && Equals(face.BorderBrush, ink),
                    $"selected {name} has a translucent fill matching its border and text in {theme}");
            }
            var origin = Position(Tick());
            var accent = ((ISolidColorBrush)app.Resources["Accent"]!).Color;
            var pixels = (from x in Enumerable.Range(1, 9)
                          from y in Enumerable.Range(1, 9)
                          select bitmap.GetPixel((int)origin.X + x, (int)origin.Y + y)).ToArray();
            int fill = pixels.Count(pixel => pixel.Red == accent.R && pixel.Green == accent.G && pixel.Blue == accent.B);
            Check(fill > pixels.Length / 2 && pixels.Count(pixel => Math.Abs(pixel.Red - accent.R) + Math.Abs(pixel.Green - accent.G) +
                Math.Abs(pixel.Blue - accent.B) > 60) >= 3, $"checked filter condition paints a contrasting mark in {theme}");
        }

        app.ApplyTheme("Harbor");
        condition.IsChecked = false;
        Wait(() => !Tick().IsEffectivelyVisible);
        Check(Tick().IsVisible == false, "unchecking a filter condition hides its mark in Harbor");
        condition.IsChecked = true;
        Wait(() => Tick().IsEffectivelyVisible);
        Check(Tick().IsVisible, "checking the condition again restores its mark in Harbor");
        condition.IsThreeState = true;
        condition.IsChecked = null;
        var mixed = condition.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Mixed");
        Check(mixed.IsEffectivelyVisible && !Tick().IsEffectivelyVisible, "a mixed checkbox shows the dash instead of the checkmark");

        app.ApplyAppearance(new AppearanceSettings(FontSize: 20));
        dialog.Width = dialog.MinWidth;
        dialog.Height = dialog.MinHeight;
        Wait(() => dialog.ClientSize.Width == dialog.MinWidth && method.FontSize == 20);
        dialog.UpdateLayout();
        var selected = method.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "Все методы");
        var glyph = method.GetVisualDescendants().OfType<PathIcon>().Single(icon => icon.Name == "DropDownGlyph");
        var measurement = new FormattedText(selected.Text!, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(selected.FontFamily, selected.FontStyle, selected.FontWeight, selected.FontStretch), selected.FontSize, selected.Foreground);
        Check(Position(selected).X + measurement.Width <= Position(glyph).X &&
            Position(status).X + status.Bounds.Width <= dialog.ClientSize.Width - 16,
            "at minimum width and font 20 the method and status chips fit inside the dialog");
    }
    finally
    {
        dialog.Close(false);
        app.ApplyAppearance(new());
        app.ApplyTheme("Paper");
    }
}

static void CheckCaptureMenu(MainWindow owner, CaptureTestSettings settings, string? shots)
{
    var session = Field<TraceSession>(owner, "session");
    var start = owner.FindControl<Button>("CaptureButton")!;
    var options = owner.FindControl<Button>("CaptureOptionsButton")!;
    var empty = owner.FindControl<Button>("EmptyJournalAction")!;
    var clear = owner.FindControl<Button>("ClearJournalButton")!;
    var mode = owner.FindControl<IconGlyph>("CaptureModeIcon")!;
    var status = owner.FindControl<TextBlock>("CaptureState")!;
    var original = settings.Read();
    var directory = Field<string>(owner, "directory");
    var app = (App)Application.Current!;
    app.ApplyTheme("Studio");
    Wait(() => start.Bounds.Width > 0 && mode.IsEffectivelyVisible && empty.IsEffectivelyVisible);

    Flyout Menu() => Field<Flyout>(owner, "captureMenu");
    Button[] Rows() => ((StackPanel)Menu().Content!).Children.OfType<Button>().ToArray();
    void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        owner.KeyPress(key, modifiers, physical, null);
        owner.KeyRelease(key, modifiers, physical, null);
    }
    void Click(Control control)
    {
        Wait(() => control.IsArrangeValid && control.Bounds.Width > 0 && control.IsEffectivelyVisible);
        var level = TopLevel.GetTopLevel(control)!;
        Point Center() => control.TranslatePoint(new Rect(control.Bounds.Size).Center, level)!.Value;
        if (control is Button item && item.Classes.Contains("captureChoice"))
            Wait(() => level.IsArrangeValid && level.InputHitTest(Center()) is Visual hit && (hit == item || item.IsVisualAncestorOf(hit)));
        var point = Center();
        level.MouseMove(point);
        level.MouseDown(point, MouseButton.Left);
        level.MouseUp(point, MouseButton.Left);
        Wait(() => start.IsEnabled && owner.IsArrangeValid);
    }
    void Open()
    {
        Click(options);
        Wait(() => Menu()?.IsOpen == true && Rows().All(item => item.Bounds.Width > 0));
        Check(options.Classes.Contains("open"), "an open menu highlights the mode button");
    }
    void Choose(int index)
    {
        Click(Rows()[index]);
        Wait(() => Menu() == null && start.IsEnabled);
        Check(!options.Classes.Contains("open"), "closing the menu clears the mode button highlight");
    }
    void Shot(string name)
    {
        if (shots == null) return;
        Directory.CreateDirectory(shots);
        var timer = Stopwatch.StartNew();
        Wait(() => timer.ElapsedMilliseconds > 300);
        using var frame = owner.CaptureRenderedFrame()!;
        frame.Save(Path.Combine(shots, name + ".png"));
    }
    void Idle(string name)
    {
        owner.MouseMove(new Point(5, 5));
        Check(start.FontWeight == FontWeight.Normal && start.BorderThickness == default && options.BorderThickness == default &&
            start.Background is ISolidColorBrush { Color.A: 0 } && options.Background is ISolidColorBrush { Color.A: 0 },
            "both proxy buttons are borderless and transparent at rest");
        Shot(name);
    }
    var fixedX = options.TranslatePoint(default, owner)!.Value.X;
    void State(string expected, bool running)
    {
        string action = running ? "Остановить прокси" : "Запустить прокси";
        Wait(() => start.IsEnabled && owner.IsArrangeValid);
        Check(session.Running == running && status.Text == (running ? "Прокси активен · " : "Прокси остановлен · ") + expected &&
            AutomationProperties.GetName(options) == $"Режим прокси · {expected}" && AutomationProperties.GetName(start) == $"{action} · {expected}" &&
            (running || Equals(empty.Content, $"{action} · {expected}")) && options.TranslatePoint(default, owner)!.Value.X == fixedX,
            $"{action} · {expected} matches the listener and preserves the mode button position");
    }

    State("Вручную", false);
    Open();
    Check(Rows().Select(AutomationProperties.GetName).SequenceEqual(["Вручную", "Windows", "Windows + localhost"]) &&
        Rows()[0].Classes.Contains("current") && AutomationProperties.GetHelpText(Rows()[0])!.Contains("127.0.0.1:18123"),
        "choice list shows the configured address and highlights manual mode");
    Shot("manual");
    Choose(1);
    State("Windows", false);
    Idle("stopped");
    if (shots != null)
    {
        start.Focus(NavigationMethod.Tab);
        Shot("keyboard-focus");
        options.Focus(NavigationMethod.Tab);
        Shot("mode-focus");
        var center = start.TranslatePoint(new Rect(start.Bounds.Size).Center, owner)!.Value;
        owner.MouseMove(center);
        Shot("hover");
    }
    Open();
    Shot("windows");
    Choose(2);
    State("Windows + localhost", false);
    Open();
    Shot("localhost");
    Choose(0);
    Check(original == settings.Read() && settings.Writes == 0, "stopped choices never change system settings");
    Open();
    Click(start);
    State("Вручную", true);
    Open();
    Shot("running-manual");
    Click(options);
    Check(Menu() == null, "mode button closes the menu");
    Open();
    Choose(1);
    State("Windows", true);
    Idle("running");
    var port = session.Port;
    int writes = settings.Writes;
    string preferences = Path.Combine(directory, "window.json");
    var saved = File.GetLastWriteTimeUtc(preferences);
    Open();
    Choose(1);
    Check(settings.Writes == writes && File.GetLastWriteTimeUtc(preferences) == saved, "choosing the current mode only dismisses the menu");
    Open();
    Wait(() => Rows()[1].IsFocused);
    Press(Key.Down, PhysicalKey.ArrowDown);
    Wait(() => Rows()[2].IsFocused);
    Shot("running-windows");
    Check(settings.Writes == writes && Rows()[1].Classes.Contains("current"), "focus moves without applying a choice");
    settings.RejectWrites = true;
    Choose(2);
    State("Windows", true);
    Check(File.GetLastWriteTimeUtc(preferences) == saved && settings.Read().Bypass == "", "failed localhost change preserves selection");
    settings.RejectWrites = false;
    Open();
    Choose(2);
    State("Windows + localhost", true);
    Check(session.Port == port && settings.Read().Bypass == "<-loopback>", "live connection applies localhost on the existing listener");
    Open();
    Shot("running-localhost");
    Choose(1);
    State("Windows", true);
    Check(session.Port == port && settings.Read().Bypass == "", "switching back removes loopback capture");
    Open();
    Choose(0);
    State("Вручную", true);
    Check(settings.Read() == original, "manual mode restores settings without stopping");
    Click(start);
    Open();
    Choose(1);
    Open();
    int clears = 0;
    clear.Click += (_, _) => ++clears;
    Click(clear);
    Check(Menu() == null && clears == 0, "clicking clear only dismisses the menu");
    Click(empty);
    State("Windows", true);
    Check(settings.Read() == new ProxyProfile(3, $"127.0.0.1:{session.Port}", ""), "empty journal starts Windows without localhost");
    Open();
    Click(start);
    State("Windows", false);
    Check(settings.Read() == original, "one click stops and restores with menu open");
    Open();
    Choose(2);
    Open();
    Click(start);
    State("Windows + localhost", true);
    Check(settings.Read().Bypass == "<-loopback>", "one click starts the selected listener with menu open");
    Click(start);
    State("Windows + localhost", false);

    using (var occupied = new TcpListener(IPAddress.Loopback, 18123))
    {
        occupied.Start();
        Click(start);
        State("Windows + localhost", false);
        Check(settings.Read() == original, "a busy port leaves the system proxy untouched");
    }
    settings.RejectWrites = true;
    Click(start);
    State("Windows + localhost", false);
    settings.RejectWrites = false;
    using (var previous = new SystemProxyConnection(directory, new WindowsSystemProxy(settings)))
        previous.Enable(previous.Targets().Single(), 18123);
    Call(owner, "UpdateCaptureStatus");
    State("Вручную", false);
    Open();
    Shot("recovery");
    Click(start);
    State("Вручную", true);
    Open();
    settings.RejectWrites = true;
    Click(Rows().Single());
    State("Вручную", true);
    settings.RejectWrites = false;
    Open();
    Click(Rows().Single());
    State("Вручную", true);
    Check(settings.Read() == original, "retry restores the old settings without connecting Windows");
    Click(start);
    State("Windows + localhost", false);

    owner.Width = 950;
    foreach (var theme in new[] { "Midnight", "Harbor" })
    {
        app.ApplyTheme(theme);
        Wait(() => !owner.FindControl<TextBlock>("CaptureLabel")!.IsEffectivelyVisible && mode.IsEffectivelyVisible);
        Idle("compact-idle-" + theme);
        options.Focus();
        Press(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        Wait(() => Menu()?.IsOpen == true && Rows()[2].IsFocused);
        Shot("compact-" + theme);
        Press(Key.Up, PhysicalKey.ArrowUp);
        Wait(() => Rows()[1].IsFocused);
        Press(Key.Space, PhysicalKey.Space);
        Wait(() => Menu() == null && options.IsFocused);
        Check(mode.Kind == "ProxyWindows", "Space selects Windows and closes the menu");
        Press(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        Wait(() => Menu()?.IsOpen == true && Rows()[1].IsFocused);
        Press(Key.Down, PhysicalKey.ArrowDown);
        Press(Key.Enter, PhysicalKey.Enter);
        Wait(() => Menu() == null && options.IsFocused);
        Check(mode.Kind == "ProxyLocalhost", "Enter chooses localhost");
        Press(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        Wait(() => Menu()?.IsOpen == true);
        Press(Key.Up, PhysicalKey.ArrowUp);
        Press(Key.Escape, PhysicalKey.Escape);
        Wait(() => Menu() == null && options.IsFocused);
        Check(mode.Kind == "ProxyLocalhost", "Esc returns focus without applying the highlighted choice");
    }
    owner.Close();
    Wait(() => !owner.IsVisible);
    using var proxy = new SystemProxyConnection(directory, new WindowsSystemProxy(settings));
    var reopened = new MainWindow(directory, proxy);
    reopened.Show();
    try
    {
        Check(AutomationProperties.GetName(reopened.FindControl<Button>("CaptureButton")!) == "Запустить прокси · Windows + localhost"
            && settings.Read() == original, "restart retains launch mode without changing Windows");
    }
    finally
    {
        reopened.Close();
        Wait(() => !reopened.IsVisible);
    }
}

static void CheckCaptureIcons(MainWindow owner, string? shots)
{
    var app = (App)Application.Current!;
    app.ApplyTheme("Signal");
    var session = Field<TraceSession>(owner, "session");
    var play = owner.FindControl<IconGlyph>("CaptureIcon")!;
    var stop = owner.FindControl<IconGlyph>("CaptureStopIcon")!;
    var capture = owner.FindControl<Button>("CaptureButton")!;
    var label = owner.FindControl<TextBlock>("CaptureLabel")!;
    var status = owner.FindControl<TextBlock>("CaptureState")!;
    var chevron = owner.FindControl<IconGlyph>("CaptureModeChevron")!;
    var options = owner.FindControl<Button>("CaptureOptionsButton")!;
    var resources = app.Resources;
    Wait(() => play.Bounds.Width > 0 && play.IsEffectivelyVisible && label.IsEffectivelyVisible);
    Check(label.Text == "Запустить прокси" && status.Text == "Прокси остановлен · Вручную" &&
        Equals(owner.FindControl<Button>("EmptyJournalAction")!.Content, "Запустить прокси · Вручную"),
        "the empty journal and toolbar offer the same proxy start action");
    Check(play.Kind == "Play" && play.Foreground is ISolidColorBrush startBrush &&
        startBrush.Color == ((ISolidColorBrush)resources["Live"]!).Color && !stop.IsEffectivelyVisible,
        "capture start uses a green play icon");
    CheckToolbarArtwork("start");

    double wideWidth = owner.Width;
    double labeledWidth = capture.Bounds.Width;
    try
    {
        owner.Width = 950;
        Wait(() => !label.IsEffectivelyVisible && capture.Bounds.Width < labeledWidth);
        Check(play.IsEffectivelyVisible && chevron.IsEffectivelyVisible == (Field<SystemProxyConnection?>(owner, "systemProxy") != null) &&
            AutomationProperties.GetName(capture) == "Запустить прокси · Вручную" &&
            owner.FindControl<IconGlyph>("CaptureModeIcon")!.Kind == "ProxyManual",
            "at a narrow width the button shows play and the mode and keeps the full accessible name");

        session.Start(0);
        Call(owner, "UpdateCaptureStatus");
        Check(stop.IsEffectivelyVisible && !play.IsEffectivelyVisible && stop.Width == stop.Height &&
            stop.Kind == "CaptureStop" && stop.Foreground is ISolidColorBrush stopBrush &&
            stopBrush.Color == ((ISolidColorBrush)resources["Error"]!).Color,
            "capture stop uses a red rounded square");
        Check(!label.IsEffectivelyVisible && chevron.IsEffectivelyVisible == options.IsEffectivelyVisible &&
            options.IsEffectivelyVisible == (Field<SystemProxyConnection?>(owner, "systemProxy") != null) &&
            AutomationProperties.GetName(capture) == "Остановить прокси · Вручную" && status.Text == "Прокси активен · Вручную",
            "the compact stop button keeps its accessible name and the separate mode control when available");

        owner.Width = wideWidth;
        Wait(() => label.IsEffectivelyVisible);
        Check(label.Text == "Остановить прокси", "widening the toolbar restores the current capture label");
        app.ApplyTheme("Studio");
        CheckToolbarArtwork("stop");
        app.ApplyTheme("Signal");
    }
    finally
    {
        owner.Width = wideWidth;
        var stopping = session.StopAsync();
        Wait(() => stopping.IsCompleted);
        stopping.GetAwaiter().GetResult();
        Call(owner, "UpdateCaptureStatus");
    }
    Check(status.Text == "Прокси остановлен · Вручную" && label.Text == "Запустить прокси",
        "stopping restores the inactive proxy status and start action");

    void CheckToolbarArtwork(string state)
    {
        var band = owner.FindControl<Border>("JournalToolbarBand")!;
        var initial = app.Resources["IconStyle"];
        try
        {
            foreach (var style in Enum.GetValues<IconStyle>())
            {
                app.Resources["IconStyle"] = style;
                owner.UpdateLayout();
                if (shots != null)
                {
                    Directory.CreateDirectory(shots);
                    using var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(PixelSize.FromSize(band.Bounds.Size, 1));
                    frame.Render(band);
                    frame.Save(Path.Combine(shots, $"toolbar-{style}-{state}.png"));
                }
                var heights = new List<int>();
                foreach (var glyph in band.GetVisualDescendants().OfType<IconGlyph>().Where(g => g.IsEffectivelyVisible &&
                    g.Kind is "SidebarOpen" or "Play" or "CaptureStop" or "Clear" or "Steps" or "Filter" or
                        "ClearFilter" or "Palette" or "LayoutRight" or "LayoutBottom" or "Columns"))
                {
                    // Measure the actual vector artwork at 100%, excluding faint antialiasing.
                    using var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(PixelSize.FromSize(glyph.Bounds.Size, 1));
                    frame.Render(glyph);
                    using var buffer = new MemoryStream();
                    frame.Save(buffer);
                    using var pixels = SkiaSharp.SKBitmap.Decode(buffer.ToArray());
                    int height = Enumerable.Range(0, pixels.Height).Count(y =>
                        Enumerable.Range(0, pixels.Width).Any(x => pixels.GetPixel(x, y).Alpha >= 72));
                    Console.WriteLine($"{style} {glyph.Kind}: {height}px");
                    heights.Add(height);
                }
                Check(heights.Count == 9 && heights.All(h => h is >= 15 and <= 16),
                    $"{style} toolbar actions have a consistent visible height ({state})");
            }
        }
        finally { app.Resources["IconStyle"] = initial; }
    }
}

static void CheckJournalToolbarSizing(MainWindow owner)
{
    owner.UpdateLayout();
    var toolbar = owner.FindControl<Grid>("JournalToolbar")!;
    var search = owner.FindControl<TextBox>("UrlSearch")!;
    Check(toolbar.Bounds.Height == 54 && search.Bounds.Height == 32, "the default toolbar uses Studio spacing");
    AppearanceChecks.ToggleCompact(owner, Wait);
    owner.UpdateLayout();
    var actions = toolbar.GetVisualDescendants().OfType<Control>()
        .Where(c => c.IsEffectivelyVisible && (c is Button or TextBox or IconGlyph || c.Name is "CaptureLabel" or "FilterLabel"));
    double CenterY(Control control) => control.TranslatePoint(new Rect(control.Bounds.Size).Center, owner)!.Value.Y;
    Check(toolbar.Bounds.Height == 44 && actions.All(c =>
        c.Bounds.Height is > 0 and <= 28 && Math.Abs(CenterY(c) - CenterY(toolbar)) <= 1),
        "the compact toolbar centers search and actions within a 28-pixel content row");
    Check(search.Bounds.Height == 28 && owner.FindControl<Button>("FilterButton")!.Bounds.Height == 28 &&
        owner.FindControl<Button>("CaptureButton")!.FindAncestorOfType<Border>()!.Bounds.Height == 28 &&
        owner.FindControl<Button>("ClearJournalButton")!.FindAncestorOfType<Border>()!.Bounds.Height == 28,
        "search, filter button, and both split button groups are 28 pixels high");

    using var frame = owner.CaptureRenderedFrame()!;
    using var encoded = new MemoryStream();
    frame.Save(encoded);
    encoded.Position = 0;
    using var bitmap = SkiaSharp.SKBitmap.Decode(encoded);
    var origin = search.TranslatePoint(default, owner)!.Value;
    int x = (int)(origin.X + search.Bounds.Width / 2);
    int first = (int)origin.Y, after = first + (int)search.Bounds.Height;
    var surface = ((ISolidColorBrush)Application.Current!.Resources["JournalToolbarSurface"]!).Color;
    var background = new SkiaSharp.SKColor(surface.R, surface.G, surface.B, surface.A);
    Check(Enumerable.Range(0, 8).All(i => bitmap.GetPixel(x, first - 1 - i) == background &&
        bitmap.GetPixel(x, after + i) == background),
        "URL search keeps eight painted background pixels above and below");
    foreach (string name in new[] { "CaptureButton", "CaptureOptionsButton", "ClearJournalButton", "FilterButton", "ReproductionStepsButton", "ClearFiltersButton" })
    {
        var button = owner.FindControl<Button>(name)!;
        if (!button.IsEffectivelyVisible) continue;
        var edge = button.TranslatePoint(new Point(1, button.Bounds.Height / 2), owner)!.Value;
        Check(bitmap.GetPixel((int)edge.X, (int)edge.Y) == background,
            $"{name} blends into the idle toolbar");
    }
    AppearanceChecks.ToggleCompact(owner, Wait);
    owner.UpdateLayout();
    Check(toolbar.Bounds.Height == 54, "turning compact mode off restores the default toolbar");
}

static void CheckRenderedCaptionBoundary(Window window, Border caption)
{
    var app = (App)Application.Current!;
    string originalTheme = app.CurrentThemeKey;
    foreach (var (theme, _, _) in App.Themes)
    {
        app.ApplyTheme(theme);
        window.UpdateLayout();
        var origin = caption.TranslatePoint(default, window)!.Value;
        int bottom = (int)(origin.Y + caption.Bounds.Height);
        using var frame = window.CaptureRenderedFrame()!;
        using var encoded = new MemoryStream();
        frame.Save(encoded);
        encoded.Position = 0;
        using var bitmap = SkiaSharp.SKBitmap.Decode(encoded);
        Color Pixel(int x, int y)
        {
            var pixel = bitmap.GetPixel(x, y);
            return Color.FromRgb(pixel.Red, pixel.Green, pixel.Blue);
        }
        Check(new[] { 8, (int)caption.Bounds.Width / 2, (int)caption.Bounds.Width - 8 }.All(offset =>
        {
            int x = (int)origin.X + offset;
            var divider = Pixel(x, bottom - 1);
            var header = Pixel(x, bottom - 3);
            var body = Pixel(x, bottom + 1);
            return header != body && Contrast(divider, header) >= 2.7 && Contrast(divider, body) >= 2.7;
        }), $"the caption has a distinct fill and a visible bottom divider in {theme}");
    }
    app.ApplyTheme(originalTheme);
}

static void CheckJournalFilterEditor(MainWindow owner, string? shots = null)
{
    bool Dimmed() => owner.GetVisualDescendants().OfType<ModalScrim>().Any();
    Window Open()
    {
        const string title = "Фильтры журнала";
        Wait(() => !Dimmed());
        owner.FindControl<Button>("FilterButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var dialog = owner.OwnedWindows.Single(w => w.Title == title && w.IsVisible);
        Wait(() => Values(dialog).Length > 0);
        return dialog;
    }
    static void Press(Window window, string label)
    {
        Button? button = null;
        Wait(() => (button = window.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(b => Equals(b.Content, label) || AutomationProperties.GetName(b) == label))?.IsEffectivelyVisible == true);
        button!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    static TextBox[] Values(Window w) => w.GetVisualDescendants().OfType<TextBox>()
        .Where(b => AutomationProperties.GetName(b) is "Значение условия" or "Время с" or "Длительность с"
            or "Размер запроса с" or "Размер ответа с" or "Номер запроса с").ToArray();
    static bool HasText(Window w, string text) => w.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains(text) == true);
    static Avalonia.Controls.Primitives.ToggleButton Chip(Window w, string label) =>
        w.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Single(b => AutomationProperties.GetName(b) == label);
    var session = Field<TraceSession>(owner, "session");
    var samples = new[] { ("https", "alpha", 404), ("https", "beta", 503), ("https", "alpha", 200),
        ("http", "beta", 400), ("ws", "alpha", 403), ("wss", "beta", 502) };
    session.Import(samples.Select(s => new JournalImport.Entry(new Packet { Method = "POST", Url = $"{s.Item1}://filter-preview.test/{s.Item2}" },
        new Packet { Status = s.Item3 }, DateTimeOffset.Now, 1)).ToArray());
    Call(owner, "RefreshJournal");
    var dialog = Open();
    var windowCaption = dialog.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "WindowCaption");
    var filterButton = owner.FindControl<Button>("FilterButton")!;
    var journal = owner.FindControl<DataGrid>("Journal")!;
    var journalCount = journal.ItemsSource.Cast<Exchange>().Count();
    Check(Dimmed() && windowCaption.IsEffectivelyVisible &&
        dialog.GetVisualDescendants().OfType<TextBlock>().Count(label => label.IsEffectivelyVisible && label.Text == dialog.Title) == 1,
        "the filter dialog dims the journal and shows one title");
    var lastRemove = dialog.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Удалить условие");
    lastRemove.Focus(NavigationMethod.Tab);
    dialog.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
    dialog.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
    Wait(() => dialog.FocusManager?.GetFocusedElement() is Button b && Equals(AutomationProperties.GetName(b), "Добавить условие"));
    dialog.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
    dialog.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
    Wait(() => Values(dialog).Length == 1 && Values(dialog)[0].IsFocused);
    Values(dialog)[0].Text = "/discard";
    var action = windowCaption.GetVisualDescendants().OfType<Button>().Single();
    Check(windowCaption.Bounds.Height == 32 && action.Bounds.Size == new Size(44, 31) &&
        action.Content is IconGlyph icon && icon.Bounds.Size == new Size(13, 13) &&
        AutomationProperties.GetName(action) == "Закрыть окно" && !dialog.CanMinimize && !dialog.CanMaximize,
        "the 32-DIP modal caption provides only a 44 × 31 close button");
    CheckRenderedCaptionBoundary(dialog, windowCaption);
    Press(dialog, "Закрыть окно");
    Wait(() => !Dimmed() && filterButton.IsFocused);
    dialog = Open();
    Check(Values(dialog).Single().Text != "/discard" && journal.ItemsSource.Cast<Exchange>().Count() == journalCount,
        "closing filter settings discards the draft and returns focus to the journal filter button");
    var method = dialog.GetVisualDescendants().OfType<ComboBox>().Single(b => AutomationProperties.GetName(b) == "Метод запроса");
    var quickChips = new[] { "HTTP", "HTTPS", "WS", "1xx", "2xx", "3xx", "4xx", "5xx" }.Select(label => Chip(dialog, label)).ToArray();
    double originalWidth = dialog.Width;
    dialog.Width = 736;
    Wait(() => Math.Abs(dialog.ClientSize.Width - 736) <= 1);
    dialog.UpdateLayout();
    Wait(() => method.Bounds.Height > 0 && quickChips.All(chip => chip.Bounds.Height > 0));
    Point Center(Control control) => control.TranslatePoint(new Rect(control.Bounds.Size).Center, dialog)!.Value;
    Check(quickChips.Skip(3).All(chip => Math.Abs(Center(chip).Y - Center(method).Y) <= 1) &&
        quickChips.Take(3).All(chip => Center(chip).Y > Center(method).Y) &&
        Math.Abs(Center(Chip(dialog, "Fetch/XHR")).Y - Center(quickChips[0]).Y) <= 1,
        "at 736 DIP quick filters pair method with status and protocol with resource");
    dialog.Width = originalWidth;

    var labels = Chip(dialog, "Метки условий");
    var conditionLabel = dialog.GetVisualDescendants().OfType<TextBox>()
        .Single(b => AutomationProperties.GetName(b) == "Метка условия в журнале");
    Check(!conditionLabel.IsEffectivelyVisible, "condition labels start hidden");
    labels.IsChecked = true;
    Check(conditionLabel.IsEffectivelyVisible && HasText(dialog, "Метки вкл"), "the eye shows the optional label column");
    labels.IsChecked = false;
    Check(!conditionLabel.IsEffectivelyVisible && HasText(dialog, "Метки выкл"), "the eye hides the optional label column");

    Values(dialog).Single().Text = "/alpha";
    var conditionRow = (Grid)ConditionFields("Поле").Single().Parent!;
    Check(AutomationProperties.GetName(conditionRow.Children.OfType<Button>().Single(button => button is not CheckBox)) == "Удалить условие",
        "the condition row shows only its remove button");
    var rowMenu = conditionRow.ContextMenu!;
    var checkboxPoint = Center(conditionRow.Children.OfType<CheckBox>().Single());
    dialog.MouseMove(checkboxPoint);
    dialog.MouseDown(checkboxPoint, MouseButton.Right, RawInputModifiers.None);
    dialog.MouseUp(checkboxPoint, MouseButton.Right, RawInputModifiers.None);
    Wait(() => rowMenu.IsOpen);
    rowMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Дублировать условие"))
        .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    rowMenu.Close();
    Check(Values(dialog).Length == 2 && Values(dialog)[1].Text == "/alpha",
        "the row context menu can still duplicate a condition");
    var duplicate = (Grid)ConditionFields("Поле")[1].Parent!;
    duplicate.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Удалить условие")
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Press(dialog, "Добавить условие");
    Values(dialog)[1].Text = "/beta";
    var titleEditor = dialog.GetVisualDescendants().OfType<TextBox>()
        .Single(b => AutomationProperties.GetName(b) == "Название группы");
    Check(!titleEditor.IsEffectivelyVisible, "the group name is plain text outside editing");
    Press(dialog, "Изменить название группы");
    Wait(() => titleEditor.IsEffectivelyVisible && titleEditor.IsFocused);
    titleEditor.Text = "Заявки";
    dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
    dialog.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
    Check(!titleEditor.IsEffectivelyVisible && HasText(dialog, "Заявки") && dialog.IsVisible,
        "Enter saves the group name inline without applying the filter");
    Press(dialog, "Изменить название группы");
    titleEditor.Text = "Отменённое имя";
    dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    dialog.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    Check(!titleEditor.IsEffectivelyVisible && HasText(dialog, "Заявки") && dialog.IsVisible,
        "Escape cancels editing the group name without closing the filter editor");
    dialog.GetVisualDescendants().OfType<ComboBox>().Single(b => AutomationProperties.GetName(b) == "Метод запроса").SelectedItem = "POST";
    Press(dialog, "Добавить группу условий");
    Values(dialog)[2].Text = "filter-preview.test";
    Chip(dialog, "4xx").IsChecked = true;
    Chip(dialog, "5xx").IsChecked = true;
    Chip(dialog, "WS").IsChecked = true;
    Wait(() => HasText(dialog, "Будет показано 2 из"));
    var prospectiveCount = dialog.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("filterResult"));
    Check(prospectiveCount.Text == $"Будет показано 2 из {session.Snapshot().Length:N0}" &&
        prospectiveCount.Parent is Grid footer && footer.Children.OfType<Button>().Any(b => Equals(b.Content, "Применить к журналу")),
        "the filter result has one count beside the apply action");
    Check(!HasText(dialog, "Предпросмотр результата") &&
        !dialog.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Пересчитать")),
        "the filter editor has no separate preview section");
    session.Import([new(new Packet { Method = "POST", Url = "wss://filter-preview.test/alpha" },
        new Packet { Status = 404 }, DateTimeOffset.Now, 5)], "live-preview.har");
    var live = session.Snapshot().Single(row => row.ImportedFileName == "live-preview.har");
    Call(owner, "RefreshJournal");
    Wait(() => prospectiveCount.Text == $"Будет показано 3 из {journalCount + 1:N0}");
    session.Remove(live.Id);
    Call(owner, "RefreshJournal");
    Wait(() => prospectiveCount.Text == $"Будет показано 2 из {journalCount:N0}");
    Chip(dialog, "HTTPS").IsChecked = true;
    Wait(() => HasText(dialog, "Будет показано 4 из"));
    Chip(dialog, "WS").IsChecked = false;
    int before = journal.ItemsSource.Cast<Exchange>().Count();
    Wait(() => HasText(dialog, "Будет показано 2 из"));
    Check(before > 2 && before == journal.ItemsSource.Cast<Exchange>().Count(), "filter preview uses draft groups without changing the journal");
    SelectingItemsControl PresetSelector(Window editor) => editor.GetVisualDescendants().OfType<SelectingItemsControl>()
        .Single(control => control.IsEffectivelyVisible &&
            AutomationProperties.GetName(control) is "Сохранённый набор" or "Сохранённые наборы");
    static Button SaveMenu(Window editor) => editor.GetVisualDescendants().OfType<Button>()
        .Single(button => AutomationProperties.GetName(button) == "Сохранить набор…");
    static MenuItem SaveCommand(Window editor, string label) =>
        ((MenuFlyout)SaveMenu(editor).Flyout!).Items.OfType<MenuItem>().Single(item => Equals(item.Header, label));
    static void PressSaveCommand(Window editor, string label)
    {
        var trigger = SaveMenu(editor);
        var menu = (MenuFlyout)trigger.Flyout!;
        menu.ShowAt(trigger);
        var item = SaveCommand(editor, label);
        Check(item.IsEffectivelyVisible && item.IsEnabled, $"save action is available ({label})");
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
    }
    void UpdatePreset(Window editor)
    {
        PressSaveCommand(editor, "Обновить набор…");
        var confirm = editor.OwnedWindows.Single(w => w.IsVisible);
        Press(confirm, "Обновить набор");
        Wait(() => !confirm.IsVisible);
    }
    var picker = PresetSelector(dialog);
    Check(picker.ItemCount == 0 && HasText(dialog, "Без набора"),
        "the editor identifies custom conditions even before the first preset is saved");
    var app = (App)Application.Current!;
    foreach (var theme in new[] { "Paper", "Midnight", "Harbor" })
    {
        app.ApplyTheme(theme);
        var sidebar = dialog.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("filterPresetSidebar"));
        Wait(() => Equals(sidebar.Background, app.Resources["FilterGroupSurface"]));
        Check(Equals(sidebar.BorderBrush, app.Resources["Line"]), $"saved filter sidebar uses the active palette ({theme})");
    }
    void CreatePreset(Window editor, string name)
    {
        PressSaveCommand(editor, "Сохранить как новый…");
        var naming = editor.OwnedWindows.Single(w => w.IsVisible);
        Wait(() => naming.GetVisualDescendants().OfType<TextBox>().Any());
        naming.GetVisualDescendants().OfType<TextBox>().Single().Text = name;
        Press(naming, "Сохранить");
        Wait(() => !naming.IsVisible && HasText(editor, $"Набор «{name}» сохранён"));
    }
    CreatePreset(dialog, "API");
    string copyName = "Копия набора с длинным именем для проверки размеров панели фильтров";
    CreatePreset(dialog, copyName);
    Check(Equals(picker.SelectedItem, copyName) && journal.ItemsSource.Cast<Exchange>().Count() == before,
        "saving a copy selects the new preset and leaves both the editor and the journal in place");
    double filterWidth = dialog.Width;
    dialog.Width = dialog.MinWidth;
    Wait(() => dialog.ClientSize.Width <= dialog.MinWidth + 1);
    dialog.UpdateLayout();
    var compactPicker = (ComboBox)PresetSelector(dialog);
    var saveMenu = SaveMenu(dialog);
    var applyPreset = dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Применить к журналу"));
    Check(compactPicker.TranslatePoint(default, dialog)!.Value.Y < method.TranslatePoint(default, dialog)!.Value.Y &&
        compactPicker.Bounds.Width > 150 && Equals(ToolTip.GetTip(compactPicker), copyName),
        $"the selector is above the quick filters and fits a long name at minimum width ({compactPicker.Bounds.Width:F0} DIP)");
    var savePosition = saveMenu.TranslatePoint(default, dialog)!.Value;
    var applyPosition = applyPreset.TranslatePoint(default, dialog)!.Value;
    Check(Math.Abs(savePosition.Y - applyPosition.Y) <= 1 &&
        applyPosition.X + applyPreset.Bounds.Width <= dialog.ClientSize.Width + 1,
        $"save and apply actions fit side by side at minimum width (save {savePosition}, apply {applyPosition}, width {applyPreset.Bounds.Width})");
    dialog.Width = filterWidth;
    Press(dialog, "Отмена");
    dialog = Open();
    Check(Values(dialog).Single().Text is null or "", "cancel discards filter edits");
    picker = PresetSelector(dialog);
    picker.SelectedItem = "API";
    Wait(() => Values(dialog).Any(field => field.Text == "filter-preview.test"));
    Check(journal.ItemsSource.Cast<Exchange>().Count() == before, "selecting a preset loads its conditions without changing the journal");
    Check(HasText(dialog, "Заявки"), "the preset restores the group name as a heading");
    Check(Chip(dialog, "HTTPS").IsChecked == true && Chip(dialog, "4xx").IsChecked == true && Chip(dialog, "5xx").IsChecked == true &&
        Chip(dialog, "WS").IsChecked == false, "quick filter chips survive saving and loading a preset");
    var update = SaveCommand(dialog, "Обновить набор…");
    Check(!update.IsEnabled, "unchanged filter preset cannot be updated");
    Chip(dialog, "5xx").IsChecked = false;
    Check(update.IsEnabled && HasText(dialog, "Есть несохранённые изменения"), "editing a preset enables saving and shows its unsaved status");
    picker.SelectedItem = copyName;
    var replace = dialog.OwnedWindows.Single(window => window.Title == "Заменить текущие условия?");
    Press(replace, "Отмена");
    Wait(() => !replace.IsVisible);
    Check(Equals(picker.SelectedItem, "API") && Chip(dialog, "5xx").IsChecked == false,
        "cancelling a preset switch restores the previous selection and keeps the edited conditions");
    var managePreset = dialog.GetVisualDescendants().OfType<Button>()
        .Single(button => AutomationProperties.GetName(button) == "Действия с набором");
    var presetCommands = ((MenuFlyout)managePreset.Flyout!).Items.OfType<MenuItem>();
    void PressPresetCommand(string label) => presetCommands.Single(item => Equals(item.Header, label))
        .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    Check(Equals(ToolTip.GetTip(managePreset), "Действия с набором «API»"),
        "the preset actions tooltip identifies the selected preset");
    PressPresetCommand("Переименовать набор…");
    var renamePreset = dialog.OwnedWindows.Single(window => window.Title == "Переименовать набор");
    Check(HasText(renamePreset, "Текущее название — «API»") && HasText(renamePreset, "Новое название набора"),
        "renaming identifies the current preset separately from the new name field");
    Press(renamePreset, "Отмена");
    Wait(() => !renamePreset.IsVisible);
    PressPresetCommand("Удалить набор…");
    var deletePreset = dialog.OwnedWindows.Single(window => window.Title == "Удалить набор");
    Check(HasText(deletePreset, "Удалить сохранённый набор «API»?"),
        "deletion names the selected saved preset");
    Press(deletePreset, "Отмена");
    Wait(() => !deletePreset.IsVisible);
    PressPresetCommand("Восстановить условия набора");
    replace = dialog.OwnedWindows.Single(window => window.Title == "Заменить текущие условия?");
    Press(replace, "Загрузить набор");
    Wait(() => !replace.IsVisible && Chip(dialog, "5xx").IsChecked == true);
    Check(Equals(picker.SelectedItem, "API") && !update.IsEnabled && journal.ItemsSource.Cast<Exchange>().Count() == before,
        "restoring the selected preset returns its saved values without applying them");
    Chip(dialog, "5xx").IsChecked = false;
    var configTemp = Path.Combine(Field<string>(owner, "directory"), "journal-ui.json.tmp");
    Directory.CreateDirectory(configTemp);
    try
    {
        UpdatePreset(dialog);
        Check(HasText(dialog, "Не удалось сохранить набор") && update.IsEnabled && Equals(picker.SelectedItem, "API") &&
            Chip(dialog, "5xx").IsChecked == false,
            "a write failure does not discard the edited preset or report a successful save");
    }
    finally { Directory.Delete(configTemp); }
    UpdatePreset(dialog);
    Wait(() => HasText(dialog, "Набор «API» сохранён"));
    Check(!update.IsEnabled && journal.ItemsSource.Cast<Exchange>().Count() == before,
        "saving the edited preset leaves the journal unchanged");
    picker.SelectedItem = copyName;
    Check(Chip(dialog, "5xx").IsChecked == true, "saving changes to the opened preset leaves its copy intact");
    picker.SelectedItem = "API";
    Check(Chip(dialog, "5xx").IsChecked == false, "reopening the preset loads its saved edits");
    Chip(dialog, "5xx").IsChecked = true;
    UpdatePreset(dialog);
    Check(!update.IsEnabled, "saving makes the selected preset clean again");
    Press(dialog, "Применить к журналу");
    Wait(() => journal.ItemsSource.Cast<Exchange>().Count() == 2);
    Check(journal.ItemsSource.Cast<Exchange>().All(e => e.Request.Url.StartsWith("https://filter-preview.test/") && e.Response.Status is 404 or 503),
        "saved filter applies the same rows as the preview");
    var strip = owner.FindControl<ScrollViewer>("FilterTagStrip")!;
    var toolbar = owner.FindControl<Grid>("JournalToolbar")!;
    var searchBox = owner.FindControl<TextBox>("UrlSearch")!;
    Point Position(Control control) => control.TranslatePoint(default, toolbar)!.Value;
    bool IsScrollBarVisible() => strip.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>()
        .Any(bar => bar.Name == "PART_HorizontalScrollBar" && bar.IsEffectivelyVisible);
    Wait(() => strip.Bounds.Width > 0 && strip.IsEffectivelyVisible);
    Check(Position(strip).X >= Position(searchBox).X + searchBox.Bounds.Width &&
        Position(strip).X + strip.Bounds.Width <= Position(filterButton).X,
        "applied filters sit between search and the filter button on the toolbar");
    double width = owner.Width;
    owner.Width = Math.Max(width, 1800);
    Wait(() => owner.ClientSize.Width >= 1799);
    owner.UpdateLayout();
    Check(strip.Extent.Width <= strip.Viewport.Width && !IsScrollBarVisible(),
        $"the filter scrollbar is hidden when all chips fit (extent {strip.Extent.Width}, viewport {strip.Viewport.Width})");
    Button FilterAction(string label)
    {
        Button? button = null;
        Wait(() => (button = strip.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(b => AutomationProperties.GetName(b)?.StartsWith(label + " · ", StringComparison.Ordinal) == true))?.IsEffectivelyVisible == true);
        return button!;
    }
    var customEye = FilterAction("Приостановить условие «/alpha»");
    Check(AutomationProperties.GetName(customEye)!.EndsWith("Группа 1 «Заявки»: URL содержит «/alpha»", StringComparison.Ordinal) &&
        ToolTip.GetTip(customEye)?.ToString()?.Contains("Группа 1 «Заявки»: URL", StringComparison.Ordinal) == true,
        "filter chip actions identify the group and field in accessibility and tooltips");
    var actions = (StackPanel)customEye.Parent!;
    var chipLayout = (Grid)actions.Parent!;
    var caption = (TextBlock)chipLayout.Children[0];
    var chip = (Border)chipLayout.Parent!;
    chip.BringIntoView();
    owner.UpdateLayout();
    var outside = searchBox.TranslatePoint(new Rect(searchBox.Bounds.Size).Center, owner)!.Value;
    SkiaSharp.SKColor[] Corners(Border tag, string state)
    {
        using var frame = owner.CaptureRenderedFrame()!;
        if (shots != null) frame.Save(Path.Combine(shots, $"filter-{state}-{app.CurrentThemeKey}.png"));
        using var encoded = new MemoryStream();
        frame.Save(encoded);
        encoded.Position = 0;
        using var pixels = SkiaSharp.SKBitmap.Decode(encoded);
        var origin = tag.TranslatePoint(default, owner)!.Value;
        var corners = new List<SkiaSharp.SKColor>();
        foreach (int x in new[] { (int)origin.X, (int)(origin.X + tag.Bounds.Width) - 7 })
        foreach (int y in new[] { (int)origin.Y, (int)(origin.Y + tag.Bounds.Height) - 7 })
            for (int dx = 0; dx < 7; dx++)
            for (int dy = 0; dy < 7; dy++)
                corners.Add(pixels.GetPixel(x + dx, y + dy));
        return corners.ToArray();
    }
    void CheckHoverBorder(Border tag, StackPanel buttons, string state)
    {
        string previousTheme = app.CurrentThemeKey;
        foreach (string theme in new[] { "Paper", "Signal" })
        {
            app.ApplyTheme(theme);
            owner.MouseMove(outside);
            Wait(() => buttons.Opacity == 0);
            owner.UpdateLayout();
            var idle = Corners(tag, state);
            owner.MouseMove(tag.TranslatePoint(new Point(3, tag.Bounds.Height / 2), owner)!.Value);
            Wait(() => buttons.Opacity == 1 && buttons.IsHitTestVisible);
            // Partial repaints can slightly change antialiasing on curved edges.
            int delta = idle.Zip(Corners(tag, $"{state}-hover"), (a, b) =>
                Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)))).Max();
            Check(delta <= 4, $"hover preserves the rounded {state} filter border in {theme} (max channel change {delta})");
        }
        app.ApplyTheme(previousTheme);
    }
    owner.MouseMove(outside);
    Wait(() => actions.Opacity == 0);
    var idleWidth = chip.Bounds.Width;
    Check(caption.Text == "/alpha" && caption.Opacity == 1 && !actions.IsHitTestVisible && caption.Bounds.Right > actions.Bounds.Left,
        "hidden filter actions overlap the label instead of reserving a separate column");
    CheckHoverBorder(chip, actions, "active");
    Check(chip.Bounds.Width == idleWidth && caption.Opacity == 0 && customEye.Content is IconGlyph { Kind: "Eye" } &&
        actions.Children.OfType<Button>().Last().Content is IconGlyph { Kind: "Close" },
        "hover reveals both icons without changing the filter chip width");
    owner.MouseMove(outside);
    Wait(() => actions.Opacity == 0);
    Check(customEye.Focus(NavigationMethod.Tab) && actions.Opacity == 1 && caption.Opacity == 0,
        "keyboard focus reveals the filter actions without a mouse hover");
    var eyePoint = customEye.TranslatePoint(new Rect(customEye.Bounds.Size).Center, owner)!.Value;
    owner.MouseMove(eyePoint);
    Wait(() => customEye.IsPointerOver);
    owner.MouseDown(eyePoint, MouseButton.Left, RawInputModifiers.None);
    owner.MouseUp(eyePoint, MouseButton.Left, RawInputModifiers.None);
    Wait(() => journal.ItemsSource.Cast<Exchange>().Select(entry => entry.Response.Status).SequenceEqual([503]));
    var pausedEye = FilterAction("Возобновить «/alpha»");
    Check(pausedEye.Content is IconGlyph { Kind: "EyeOff" } && pausedEye.IsFocused && !pausedEye.Classes.Contains(":focus-visible"),
        "clicking the filter eye keeps the paused filter without showing a focus ring");
    owner.MouseMove(outside);
    Wait(() => ((StackPanel)pausedEye.Parent!).Opacity == 0);
    var pausedCaption = (TextBlock)((Grid)pausedEye.Parent!.Parent!).Children[0];
    var pausedChip = pausedEye.FindAncestorOfType<Border>()!;
    CheckHoverBorder(pausedChip, (StackPanel)pausedEye.Parent!, "paused");
    owner.MouseMove(outside);
    Wait(() => ((StackPanel)pausedEye.Parent!).Opacity == 0);
    var originalTheme = app.CurrentThemeKey;
    foreach (string theme in new[] { "Signal", "Paper" })
    {
        app.ApplyTheme(theme);
        owner.UpdateLayout();
        using var frame = owner.CaptureRenderedFrame()!;
        using var encoded = new MemoryStream();
        frame.Save(encoded);
        encoded.Position = 0;
        using var image = SkiaSharp.SKBitmap.Decode(encoded);
        var topLeft = pausedCaption.TranslatePoint(default, owner)!.Value;
        var background = ((ISolidColorBrush)pausedChip.Background!).Color;
        int left = (int)Math.Ceiling(topLeft.X + 1);
        int right = (int)Math.Floor(topLeft.X + pausedCaption.Bounds.Width - 1);
        int middle = (int)(topLeft.Y + pausedCaption.Bounds.Height / 2);
        bool IsStrikeRow(int y)
        {
            for (int x = left; x < right; x++)
            {
                var pixel = image.GetPixel(x, y);
                if (Contrast(Color.FromRgb(pixel.Red, pixel.Green, pixel.Blue), background) < 2.5)
                    return false;
            }
            return right - left > 12;
        }
        Check(Enumerable.Range(middle - 3, 5).Any(y => IsStrikeRow(y) && IsStrikeRow(y + 1)),
            $"the paused journal filter has a visible strikethrough across the label in {theme}");
    }
    app.ApplyTheme(originalTheme);
    pausedEye.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => journal.ItemsSource.Cast<Exchange>().Count() == 2);
    var filterLabel = owner.FindControl<TextBlock>("FilterLabel")!;
    var filterBadge = owner.FindControl<Border>("FilterBadge")!;
    var filterSets = owner.FindControl<Button>("FilterSetsButton")!;
    double labeledFilterWidth = filterButton.Bounds.Width;
    owner.Width = owner.MinWidth;
    Wait(() => owner.ClientSize.Width <= owner.MinWidth + 1 && strip.Extent.Width > strip.Viewport.Width);
    Wait(() => !filterLabel.IsEffectivelyVisible && filterButton.Bounds.Width < labeledFilterWidth);
    Check(filterBadge.IsEffectivelyVisible && filterSets.IsEffectivelyVisible &&
        filterButton.GetVisualDescendants().OfType<IconGlyph>().Any(icon => icon.Kind == "Filter" && icon.IsEffectivelyVisible) &&
        AutomationProperties.GetName(filterButton) == "Фильтры журнала",
        "the narrow filter button hides its label and keeps the icon, count, presets and accessible name");
    var compactSearch = owner.FindControl<Button>("CompactSearchButton")!;
    Check(compactSearch.IsEffectivelyVisible && !searchBox.IsEffectivelyVisible,
        "empty search collapses to its icon in the narrow toolbar");
    var tags = owner.FindControl<StackPanel>("FilterTags")!;
    strip.Offset = default;
    owner.UpdateLayout();
    var firstChip = tags.Children[0];
    owner.MouseMove(outside);
    Check(!IsScrollBarVisible() && strip.OpacityMask is LinearGradientBrush startFade &&
        startFade.GradientStops[0].Color.A == 255 && startFade.GradientStops[^1].Color.A == 0,
        "overflow fades only the trailing edge at the start without showing a scrollbar");
    var dragStart = strip.TranslatePoint(new Point(strip.Viewport.Width / 2, firstChip.Bounds.Center.Y), owner)!.Value;
    var dragEnd = dragStart - new Vector(18, 0);
    owner.MouseMove(dragStart);
    owner.MouseDown(dragStart, MouseButton.Left, RawInputModifiers.None);
    owner.MouseMove(dragEnd, RawInputModifiers.LeftMouseButton);
    owner.MouseUp(dragEnd, MouseButton.Left, RawInputModifiers.None);
    Wait(() => strip.Offset.X > 0 && strip.OpacityMask is LinearGradientBrush fade && fade.GradientStops[0].Color.A == 0);
    owner.MouseDown(dragEnd, MouseButton.Left, RawInputModifiers.None);
    owner.MouseMove(dragStart, RawInputModifiers.LeftMouseButton);
    owner.MouseUp(dragStart, MouseButton.Left, RawInputModifiers.None);
    Wait(() => strip.Offset.X == 0);
    Check(journal.ItemsSource.Cast<Exchange>().Count() == 2,
        "dragging the filter chips back and forth leaves the applied filters active");
    double gapX = firstChip.Bounds.Right + tags.Spacing / 2;
    strip.Offset = new Vector(Math.Max(0, gapX - strip.Viewport.Width / 2), 0);
    owner.UpdateLayout();
    double offsetBeforeWheel = strip.Offset.X;
    var gap = tags.TranslatePoint(new Point(gapX, firstChip.Bounds.Center.Y), owner)!.Value;
    owner.MouseWheel(gap, new Vector(0, -1), RawInputModifiers.None);
    Wait(() => strip.Offset.X > offsetBeforeWheel);
    double offsetAfterWheel = strip.Offset.X;
    var stripPoint = strip.TranslatePoint(new Point(8, firstChip.Bounds.Center.Y), owner)!.Value;
    owner.MouseWheel(stripPoint, new Vector(0, 1), RawInputModifiers.None);
    Wait(() => strip.Offset.X < offsetAfterWheel);
    strip.Offset = default;
    owner.UpdateLayout();
    Check(filterButton.IsEffectivelyVisible && strip.Offset.Y == 0,
        "the mouse wheel scrolls the narrow filter strip horizontally in both directions, including over gaps");
    var lastFilterAction = FilterAction("Убрать условие «/alpha»");
    Check(lastFilterAction.Focus(NavigationMethod.Tab), "the last filter remains reachable by keyboard");
    Wait(() => Position(lastFilterAction).X >= Position(strip).X - 1 &&
        Position(lastFilterAction).X + lastFilterAction.Bounds.Width <= Position(strip).X + strip.Viewport.Width + 1);
    owner.Width = width;
    Wait(() => filterLabel.IsEffectivelyVisible && searchBox.Bounds.Width == 270);
    dialog = Open();
    Press(dialog, "Очистить все фильтры");
    Press(dialog, "Применить к журналу");
    Wait(() => journal.ItemsSource.Cast<Exchange>().Count() == before);

    var search = owner.FindControl<TextBox>("UrlSearch")!;
    var clearFilters = owner.FindControl<Button>("ClearFiltersButton")!;
    var clearSearch = owner.FindControl<Button>("ClearUrlSearchButton")!;
    int RowCount() => journal.ItemsSource.Cast<Exchange>().Count();
    Button RemoveButton(string caption)
    {
        Button? button = null;
        Wait(() => (button = owner.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(b => AutomationProperties.GetName(b)?.StartsWith($"Убрать условие «{caption}» · ", StringComparison.Ordinal) == true))?.IsEffectivelyVisible == true);
        return button!;
    }
    void RemoveWithKeyboard(string caption)
    {
        Check(RemoveButton(caption).Focus(NavigationMethod.Tab), $"keyboard can focus the remove button for {caption}");
        owner.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        owner.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    }
    void ApplyHttpsAnd4xx()
    {
        var editor = Open();
        Chip(editor, "HTTPS").IsChecked = true;
        Chip(editor, "4xx").IsChecked = true;
        Press(editor, "Применить к журналу");
        Wait(() => RowCount() == 1);
    }

    dialog = Open();
    Chip(dialog, "WS").IsChecked = true;
    Press(dialog, "Применить к журналу");
    Wait(() => RowCount() == 2);
    var wsEye = FilterAction("Приостановить условие «WS»");
    var wsTag = wsEye.FindAncestorOfType<Border>()!;
    owner.UpdateLayout();
    var wsBounds = wsTag.Bounds;
    var wsCenterY = Position(wsTag).Y + wsBounds.Height / 2;
    var searchCenterY = Position(searchBox).Y + searchBox.Bounds.Height / 2;
    Check(wsBounds.Height == 24 && wsBounds.Height < searchBox.Bounds.Height &&
        wsTag.CornerRadius == new CornerRadius(12) && Math.Abs(wsCenterY - searchCenterY) <= 1,
        $"a single WS filter is rounded and centered beside the search field (heights {wsBounds.Height} and {searchBox.Bounds.Height}, centers {wsCenterY} and {searchCenterY})");
    wsEye.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => RowCount() == before);
    var pausedWsTag = FilterAction("Возобновить «WS»").FindAncestorOfType<Border>()!;
    owner.UpdateLayout();
    Check(pausedWsTag.Bounds == wsBounds && pausedWsTag.CornerRadius == new CornerRadius(12),
        "pausing the WS filter preserves its size and position");
    RemoveButton("WS").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => !strip.IsVisible);

    const string searchText = "filter-preview.test/alpha";
    search.Text = searchText;
    Wait(() => RowCount() == 3);
    Check(clearSearch.IsVisible && !clearFilters.IsEnabled, "a URL search alone only enables its own clear action");
    ApplyHttpsAnd4xx();
    Check(FilterAction("Приостановить условие «4xx»").Focus(NavigationMethod.Tab), "the quick filter eye is keyboard focusable");
    owner.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    owner.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    Wait(() => RowCount() == 2);
    var enableStatus = FilterAction("Возобновить «4xx»");
    Check(enableStatus.IsFocused && enableStatus.Classes.Contains(":focus-visible") && enableStatus.Content is IconGlyph { Kind: "EyeOff" },
        "pausing the status filter restores keyboard focus to its eye");
    dialog = Open();
    Press(dialog, "Применить к журналу");
    Wait(() => !dialog.IsVisible && RowCount() == 2);
    FilterAction("Возобновить «4xx»").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => RowCount() == 1);
    RemoveWithKeyboard("4xx");
    Wait(() => RowCount() == 2);
    Check(ReferenceEquals(owner.FocusManager?.GetFocusedElement(), RemoveButton("HTTPS")),
        "removing the last chip in the row focuses the previous chip");
    RemoveWithKeyboard("HTTPS");
    Wait(() => RowCount() == 3);
    Check(ReferenceEquals(owner.FocusManager?.GetFocusedElement(), owner.FindControl<Button>("FilterButton")),
        "removing the only chip focuses the filters button");

    ApplyHttpsAnd4xx();
    RemoveWithKeyboard("HTTPS");
    Wait(() => RowCount() == 2);
    Check(ReferenceEquals(owner.FocusManager?.GetFocusedElement(), RemoveButton("4xx")),
        "removing the first chip focuses the next chip");
    clearFilters.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => RowCount() == 3);
    Check(search.Text == searchText && clearSearch.IsVisible && !clearFilters.IsEnabled,
        "clearing journal filters preserves the URL search and its clear action");
    clearSearch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => RowCount() == before);
    Check(string.IsNullOrEmpty(search.Text), "the URL clear action clears the search");
    var searchable = journal.ItemsSource.Cast<Exchange>().ToArray();
    search.Text = "4xx";
    Wait(() => RowCount() == searchable.Count(e => e.StatusClass == 4) &&
        journal.ItemsSource.Cast<Exchange>().All(e => e.StatusClass == 4));
    search.Text = "POST";
    Wait(() => RowCount() == searchable.Count(e => e.Request.Method == "POST") &&
        journal.ItemsSource.Cast<Exchange>().All(e => e.Request.Method == "POST"));
    search.Clear();
    Wait(() => RowCount() == before);

    dialog = Open();
    Values(dialog).Single().Text = "filter-preview.test/alpha";
    Press(dialog, "Добавить группу условий");
    Values(dialog)[1].Text = "filter-preview.test/beta";
    Wait(() => HasText(dialog, "Будет показано 0 из"));
    Press(dialog, "Добавить группу условий");
    var groupOptions = dialog.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().ToArray();
    var groupAll = groupOptions.Single(b => AutomationProperties.GetName(b) == "Группы: все (И)");
    var groupAny = groupOptions.Single(b => AutomationProperties.GetName(b) == "Группы: любая (ИЛИ)");
    Check(groupAll.IsEffectivelyVisible && groupAll.IsChecked == true && groupAny.IsEffectivelyVisible && groupAny.IsChecked == false,
        "one global group switch shows both operators with AND selected by default");
    Check(groupAll.Focus(NavigationMethod.Tab), "the selected segment can receive keyboard focus");
    dialog.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
    dialog.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
    Wait(() => HasText(dialog, $"Будет показано {samples.Length} из"));
    Check(groupAll.IsChecked == false && groupAny.IsChecked == true && groupAny.IsFocused,
        "the right arrow selects and focuses the OR segment and updates the global operator");
    groupAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => HasText(dialog, "Будет показано 0 из"));
    Press(dialog, "Отмена");
    Check(RowCount() == before, "switching the operator between groups changes only the preview until applied");

    dialog = Open();
    dialog.GetVisualDescendants().OfType<ComboBox>().Single(b => AutomationProperties.GetName(b) == "Поле")
        .SelectedItem = "Тело ответа";
    Values(dialog).Single().Text = "needle";
    Press(dialog, "Применить к журналу");
    Wait(() => journal.ItemsSource.Cast<Exchange>().Count() == 0);

    var pending = Field<Dictionary<long, Exchange?>>(session, "pendingChanges");
    var request = new Packet { Url = "https://filter-preview.test/slow-body" };
    session.Import([new(request, new Packet { Status = 404, Text = "needle" }, DateTimeOffset.Now, 1)]);
    var stored = pending.Values.Single(row => row?.Request.Url == request.Url)!;
    int uiThread = Environment.CurrentManagedThreadId;
    using var started = new ManualResetEventSlim();
    using var release = new ManualResetEventSlim();
    bool readOnUi = false;
    pending[stored.Id] = new Exchange
    {
        Id = stored.Id, Started = stored.Started, Request = request,
        Response = new Packet { Status = 404, CapturedBodyLength = 6, LoadBody = () =>
        {
            readOnUi = Environment.CurrentManagedThreadId == uiThread;
            started.Set();
            if (!readOnUi && !release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Waiting for the body filter to be replaced.");
            return "needle"u8.ToArray();
        } }
    };

    try
    {
        Call(owner, "RefreshJournal");
        Wait(() => started.IsSet);
        Check(!readOnUi, "incremental body filter reads new responses off the UI thread");
        dialog = Open();
        Press(dialog, "Очистить все фильтры");
        Chip(dialog, "2xx").IsChecked = true;
        Press(dialog, "Применить к журналу");
        Wait(() => journal.ItemsSource.Cast<Exchange>().Any());
    }
    finally { release.Set(); }

    Wait(() => Field<CancellationTokenSource?>(owner, "incrementalFilterWork") == null);
    Check(journal.ItemsSource.Cast<Exchange>().All(row => row.StatusClass == 2),
        "an obsolete body filter cannot insert results after another filter has been applied");
    dialog = Open();
    Press(dialog, "Очистить все фильтры");
    Press(dialog, "Применить к журналу");
    Wait(() => journal.ItemsSource.Cast<Exchange>().Count() == before + 1);

    var presetButton = owner.FindControl<Button>("FilterSetsButton")!;
    double presetButtonWidth = presetButton.Bounds.Width;
    string PresetHint() => (string)ToolTip.GetTip(presetButton)!;
    bool HasAppliedPreset() => PresetHint().Contains("Набор: API", StringComparison.Ordinal);
    bool PresetIsModified() => PresetHint().EndsWith(" · изменён", StringComparison.Ordinal);
    void ChoosePreset(string text)
    {
        presetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var menu = (MenuFlyout)Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout(presetButton)!;
        menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, text)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
    }
    void PausedAction(Window editor, string condition, string action)
    {
        var chip = Chip(editor, condition + " · на паузе");
        var menu = chip.ContextMenu!;
        Wait(() => chip.IsEffectivelyVisible && chip.Bounds.Width > 0);
        var point = chip.TranslatePoint(new Rect(chip.Bounds.Size).Center, editor)!.Value;
        editor.MouseMove(point);
        editor.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
        editor.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
        Wait(() => menu.IsOpen);
        menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, action)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
    }
    ChoosePreset("API");
    Wait(() => RowCount() == 2 && HasAppliedPreset());
    Check(presetButton.Content is IconGlyph { Kind: "ChevronDown" } && presetButton.Bounds.Width == presetButtonWidth &&
        !PresetIsModified(), "the applied preset button stays icon-only at the same width and names the preset in its tooltip");

    dialog = Open();
    Values(dialog)[0].Text = "/temporary";
    Press(dialog, "Оставить условия без набора");
    picker = PresetSelector(dialog);
    Check(picker.SelectedItem == null && HasText(dialog, "Без набора") &&
        Values(dialog)[0].Text == "/temporary" && Values(dialog)[1].Text == "/beta" &&
        !SaveCommand(dialog, "Обновить набор…").IsVisible,
        "detaching keeps in-progress conditions and prevents overwriting the original preset");
    picker.SelectedItem = "API";
    replace = dialog.OwnedWindows.Single(w => w.Title == "Заменить текущие условия?");
    Press(replace, "Отмена");
    Wait(() => !replace.IsVisible);
    Check(picker.SelectedItem == null && Values(dialog)[0].Text == "/temporary",
        "cancelling replacement keeps the custom draft after detaching");
    Press(dialog, "Отмена");
    Wait(() => !dialog.IsVisible && HasAppliedPreset() && RowCount() == 2);

    dialog = Open();
    var clearGroup = dialog.GetVisualDescendants().OfType<Button>().First(button =>
        Equals(button.Content, "Очистить группу") && button.IsEffectivelyVisible);
    clearGroup.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(Values(dialog).Length == 2 && string.IsNullOrEmpty(Values(dialog)[0].Text) &&
        Values(dialog)[1].Text == "filter-preview.test" && Chip(dialog, "4xx").IsChecked == true,
        "clearing one group preserves the other group and quick filters");
    Press(dialog, "Очистить условия");
    Check(Values(dialog).Length == 1 && string.IsNullOrEmpty(Values(dialog)[0].Text) &&
        Chip(dialog, "4xx").IsChecked == true && Equals(PresetSelector(dialog).SelectedItem, "API"),
        "clearing all groups leaves quick filters and the selected draft preset in place");
    Press(dialog, "Очистить все фильтры");
    Check(PresetSelector(dialog).SelectedItem == null && Chip(dialog, "4xx").IsChecked == false,
        "resetting all filters also clears quick filters and detaches the draft");
    Press(dialog, "Отмена");
    Wait(() => !dialog.IsVisible && HasAppliedPreset() && RowCount() == 2);

    dialog = Open();
    Press(dialog, "Оставить условия без набора");
    Press(dialog, "Применить к журналу");
    Wait(() => !dialog.IsVisible && !HasAppliedPreset() && RowCount() == 2);
    dialog = Open();
    Check(PresetSelector(dialog).SelectedItem == null && Values(dialog)[0].Text == "/alpha",
        "reopening the applied custom filter keeps the original conditions without relinking the identical preset");
    Values(dialog)[1].Text = "/alpha";
    Press(dialog, "Применить к журналу");
    Wait(() => RowCount() == 1 && !HasAppliedPreset());
    ChoosePreset("API");
    Wait(() => RowCount() == 2 && HasAppliedPreset() && !PresetIsModified());

    dialog = Open();
    Chip(dialog, "5xx").IsChecked = false;
    Press(dialog, "Применить к журналу");
    Wait(() => RowCount() == 1 && !HasAppliedPreset());
    ChoosePreset("API");
    Wait(() => RowCount() == 2 && HasAppliedPreset() && !PresetIsModified());

    foreach (string value in new[] { "POST", "HTTPS", "4xx" })
        FilterAction($"Приостановить условие «{value}»").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => PresetIsModified() && journal.ItemsSource.Cast<Exchange>().All(row => row.StatusClass == 5));
    var pausedRows = journal.ItemsSource.Cast<Exchange>().Select(row => row.Id).ToArray();
    dialog = Open();
    var pausedMethod = dialog.GetVisualDescendants().OfType<ComboBox>()
        .Single(control => AutomationProperties.GetName(control) == "Метод запроса · POST на паузе");
    var pausedStatus = Chip(dialog, "4xx · на паузе");
    Check(Equals(pausedMethod.SelectedItem, "POST · на паузе") && pausedStatus.IsChecked == null &&
        Chip(dialog, "HTTPS · на паузе").IsChecked == null && Chip(dialog, "HTTP").IsChecked == false,
        "the editor differentiates a paused method, protocol and status from unselected values");
    pausedMethod.SelectedItem = "POST";
    Check(pausedStatus.Focus(NavigationMethod.Tab), "the paused status accepts keyboard focus");
    dialog.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    dialog.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    Wait(() => HasText(dialog, "Будет показано 5 из"));
    PausedAction(dialog, "HTTPS", "Возобновить");
    Wait(() => HasText(dialog, "Будет показано 2 из"));
    Check(journal.ItemsSource.Cast<Exchange>().Select(row => row.Id).SequenceEqual(pausedRows),
        "resuming draft conditions updates the preview and leaves the applied journal alone");
    Press(dialog, "Отмена");
    dialog = Open();
    Check(Chip(dialog, "4xx · на паузе").IsChecked == null && Chip(dialog, "HTTPS · на паузе").IsChecked == null &&
        Equals(dialog.GetVisualDescendants().OfType<ComboBox>().Single(control =>
            AutomationProperties.GetName(control) == "Метод запроса · POST на паузе").SelectedItem, "POST · на паузе"),
        "cancel leaves all three originally paused conditions intact");
    PausedAction(dialog, "HTTPS", "Убрать условие");
    Check(Chip(dialog, "HTTPS").IsChecked == false, "removing the paused protocol disengages it without activating it");
    Press(dialog, "Применить к журналу");
    Wait(() => !dialog.IsVisible && Field<string[]>(owner, "selectedProtocols").Length == 0);
    Check(!HasAppliedPreset() && Field<string[]>(owner, "disabledQuickFilters").ToHashSet().SetEquals(["POST", "4xx"]),
        "applying a draft detaches the edited preset while preserving the other pauses");

    var sourceHosts = Field<HashSet<string>>(owner, "hosts");
    var sourcePaths = Field<HashSet<(string Host, string Path)>>(owner, "selectedPaths");
    var sourceApps = Field<HashSet<JournalSource>>(owner, "applications");
    var empty = owner.FindControl<StackPanel>("EmptyJournalState")!;
    var hint = owner.FindControl<TextBlock>("EmptyJournalHint")!;
    void SelectSources()
    {
        sourceHosts.Add("only-host.test");
        sourcePaths.Add(("only-path.test", "/path"));
        sourceApps.Add(new("Only Application"));
        Call(owner, "ApplyFilters", false);
    }
    void EmptyAction(string name) => owner.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    const string absent = "no-match-search";
    search.Text = absent;
    SelectSources();
    Wait(() => empty.IsVisible && hint.Text?.Contains("Only Application", StringComparison.Ordinal) == true);
    Check(hint.Text!.Contains(absent, StringComparison.Ordinal) && hint.Text.Contains("Условия:", StringComparison.Ordinal) &&
        hint.Text.Contains("only-host.test", StringComparison.Ordinal) && hint.Text.Contains("only-path.test/path", StringComparison.Ordinal),
        "the empty journal names the search, applied conditions and source restrictions");
    EmptyAction("ResetEmptyJournalSearch");
    Wait(() => string.IsNullOrEmpty(search.Text));
    Check(sourceHosts.Count == 1 && sourcePaths.Count == 1 && sourceApps.Count == 1 &&
        Field<string[]>(owner, "disabledQuickFilters").ToHashSet().SetEquals(["POST", "4xx"]),
        "clearing the empty journal search preserves the conditions and all sources");
    search.Text = absent;
    EmptyAction("ResetEmptyJournalFilters");
    Check(search.Text == absent && sourceHosts.Count == 1 && sourcePaths.Count == 1 && sourceApps.Count == 1 &&
        Field<string[]>(owner, "disabledQuickFilters").Length == 0 && !HasAppliedPreset(),
        "resetting conditions removes pauses and preset identity while preserving search and sources");
    ChoosePreset("API");
    EmptyAction("ResetEmptyJournalSources");
    Check(search.Text == absent && HasAppliedPreset() && sourceHosts.Count == 0 && sourcePaths.Count == 0 && sourceApps.Count == 0,
        "resetting sources preserves the search and named preset");
    SelectSources();
    var capturePolicy = session.IncludeInJournal;
    int total = session.Snapshot().Length;
    EmptyAction("EmptyJournalAction");
    Wait(() => RowCount() == total && !empty.IsVisible);
    Check(string.IsNullOrEmpty(search.Text) && !HasAppliedPreset() && sourceHosts.Count == 0 && sourcePaths.Count == 0 &&
        sourceApps.Count == 0 && session.Snapshot().Length == total && ReferenceEquals(capturePolicy, session.IncludeInJournal),
        "showing the entire journal clears all three layers and preserves traffic and capture policy");
    ChoosePreset("API");
    Wait(() => RowCount() == 2);
    ChoosePreset("Сбросить условия");
    Wait(() => RowCount() == total && !HasAppliedPreset());

    JournalImport.Entry Resource(string path, int status, Header[] request, Header[] response) => new(
        new Packet { Url = "https://resource-filter.test" + path, Headers = [.. request] },
        new Packet { Status = status, Headers = [.. response] }, DateTimeOffset.Now, 1);
    session.Import([
        Resource("/data.js", 200, [new("Sec-Fetch-Dest", "empty"), new("Sec-Fetch-Mode", "cors")], []),
        Resource("/module", 200, [], [new("Content-Type", "Text/JavaScript; charset=utf-8")]),
        Resource("/logo.svg", 304, [], []),
        Resource("/page.js", 200, [new("Sec-Fetch-Dest", "document")], [new("Content-Type", "text/html")])
    ]);
    using var har = new MemoryStream("""
        {"log":{"entries":[
        {"_resourceType":"xhr","request":{"method":"GET","url":"https://resource-filter.test/har-fetch"},
         "response":{"status":200}},
        {"request":{"method":"GET","url":"https://resource-filter.test/har-image"},
         "response":{"status":200,"content":{"mimeType":"image/webp"}}}
        ]}}
        """u8.ToArray());
    session.Import(JournalImport.ReadHar(har), "resources.har");
    Call(owner, "RefreshJournal");
    search.Text = "resource-filter.test";
    Wait(() => RowCount() == 6);
    dialog = Open();
    Chip(dialog, "Fetch/XHR").IsChecked = true;
    Wait(() => HasText(dialog, "Будет показано 2 из"));
    Chip(dialog, "JS").IsChecked = true;
    Wait(() => HasText(dialog, "Будет показано 3 из"));
    Chip(dialog, "Img").IsChecked = true;
    Wait(() => HasText(dialog, "Будет показано 5 из"));
    Chip(dialog, "2xx").IsChecked = true;
    Wait(() => HasText(dialog, "Будет показано 4 из"));
    Press(dialog, "Применить к журналу");
    Wait(() => RowCount() == 4);
    Check(journal.ItemsSource.Cast<Exchange>().Select(row => row.Path).ToHashSet()
        .SetEquals(["/data.js", "/module", "/har-fetch", "/har-image"]), "resource types combine with status filters");
    FilterAction("Приостановить условие «Fetch/XHR»").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => RowCount() == 2);
    dialog = Open();
    Check(Chip(dialog, "Fetch/XHR · на паузе").IsChecked == null && Chip(dialog, "Img").IsChecked == true,
        "the filter editor restores applied and paused resource types");
    Check(!dialog.GetVisualDescendants().OfType<Button>().Any(button =>
            button.Content is string caption && caption.EndsWith(" · на паузе…", StringComparison.Ordinal)),
        "paused quick filters have no separate action links");
    Press(dialog, "Очистить быстрые фильтры");
    Check(new[] { "Fetch/XHR", "JS", "Img" }.All(label => Chip(dialog, label).IsChecked == false),
        "reset clears the resource type chips");
    Press(dialog, "Применить к журналу");
    Wait(() => RowCount() == 6);

    JournalImport.Entry Duration(string path, long milliseconds) => new(
        new Packet { Url = "https://duration-filter.test" + path }, new Packet { Status = 200 },
        DateTimeOffset.Now, milliseconds);
    session.Import([Duration("/zero", 0), Duration("/below", 999), Duration("/lower", 1000),
        Duration("/upper", 2150), Duration("/above", 2151)]);
    session.Import([Duration("/imported-zero", 0), Duration("/unknown", -1), Duration("/imported", 1500)], "duration.har");
    Call(owner, "RefreshJournal");
    search.Text = "duration-filter.test";
    Wait(() => RowCount() == 8);
    dialog = Open();
    ComboBox[] ConditionFields(string label) => dialog.GetVisualDescendants().OfType<ComboBox>()
        .Where(control => AutomationProperties.GetName(control) == label).ToArray();
    var lower = Values(dialog).Single();
    ConditionFields("Поле")[0].SelectedItem = "Длительность";
    var comparison = ConditionFields("Сравнение")[0];
    Check(Equals(comparison.SelectedItem, ">") && comparison.ItemsSource!.Cast<string>().SequenceEqual([">", "диапазон", "≥", "<", "≤", "="]) &&
        lower.Watermark?.Contains("мс") == true, "duration offers comparisons, a range and a milliseconds hint");
    lower.Text = "-1";
    var applyDuration = dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Применить к журналу"));
    var enabledDuration = dialog.GetVisualDescendants().OfType<CheckBox>().Single(b => AutomationProperties.GetName(b) == "Учитывать условие");
    Wait(() => !applyDuration.IsEnabled && lower.Classes.Contains("invalid") && AutomationProperties.GetHelpText(lower) != null);
    enabledDuration.IsChecked = false;
    Wait(() => applyDuration.IsEnabled && !lower.Classes.Contains("invalid"));
    Press(dialog, "Применить к журналу");
    Wait(() => !Dimmed() && RowCount() == 8);
    FilterAction("Возобновить «> -1»").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(Dimmed);
    dialog = owner.OwnedWindows.Single(w => w.Title == "Фильтры журнала" && w.IsVisible);
    lower = Values(dialog).Single();
    comparison = ConditionFields("Сравнение")[0];
    applyDuration = dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Применить к журналу"));
    Wait(() => !applyDuration.IsEnabled && lower.Classes.Contains("invalid"));
    dialog.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
    dialog.KeyRelease(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
    Check(dialog.IsVisible && RowCount() == 8, "invalid durations cannot be applied with the keyboard");

    lower.Text = "500 мс";
    comparison.SelectedItem = "<";
    Wait(() => applyDuration.IsEnabled && HasText(dialog, "Будет показано 2 из"));
    lower.Text = "1000";
    foreach (var (operation, expected) in new[] { (">", 3), ("≤", 4), ("<", 3), ("=", 1), ("≥", 4) })
    {
        comparison.SelectedItem = operation;
        Wait(() => HasText(dialog, $"Будет показано {expected} из"));
    }

    Chip(dialog, "И").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Press(dialog, "Добавить условие");
    ConditionFields("Поле")[1].SelectedItem = "Длительность";
    ConditionFields("Сравнение")[1].SelectedItem = "≤";
    Values(dialog)[1].Text = "2150";
    Wait(() => HasText(dialog, "Будет показано 3 из"));
    PressSaveCommand(dialog, "Сохранить как новый…");
    var durationNaming = dialog.OwnedWindows.Single();
    Wait(() => durationNaming.GetVisualDescendants().OfType<TextBox>().Any());
    durationNaming.GetVisualDescendants().OfType<TextBox>().Single().Text = "Диапазон";
    Press(durationNaming, "Сохранить");
    Wait(() => !durationNaming.IsVisible && HasText(dialog, "Набор «Диапазон» сохранён"));
    Press(dialog, "Отмена");
    ChoosePreset("Диапазон");
    Wait(() => RowCount() == 3);
    Check(journal.ItemsSource.Cast<Exchange>().Select(row => row.DurationMs).Order().SequenceEqual([1000L, 1500L, 2150L]),
        "a saved duration range includes both boundaries and positive HAR durations");
    FilterAction("Приостановить условие «≥ 1000 мс»").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => RowCount() == 6);
    FilterAction("Возобновить «≥ 1000 мс»").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => RowCount() == 3);

    dialog = Open();
    Check(ConditionFields("Сравнение").Select(control => control.SelectedItem).SequenceEqual(["≥", "≤"]),
        "the editor restores saved operators as symbols");
    ConditionFields("Сравнение")[0].SelectedItem = ">";
    Values(dialog)[0].Text = "2000";
    ConditionFields("Сравнение")[1].SelectedItem = "<";
    Values(dialog)[1].Text = "2151";
    Press(dialog, "Применить к журналу");
    Wait(() => RowCount() == 1 && journal.ItemsSource.Cast<Exchange>().Single().DurationMs == 2150);
    FilterAction("Приостановить условие «> 2с»");
    var upperTag = FilterAction("Приостановить условие «< 2,15с»");
    Check(AutomationProperties.GetName(upperTag)!.Contains("2151 мс"),
        "unnamed tags trim seconds while their descriptions retain the precise threshold");

    dialog = Open();
    Chip(dialog, "Метки условий").IsChecked = true;
    dialog.GetVisualDescendants().OfType<TextBox>()
        .First(control => AutomationProperties.GetName(control) == "Метка условия в журнале").Text = "Медленные";
    Press(dialog, "Применить к журналу");
    Check(FilterAction("Приостановить условие «Медленные»").IsEffectivelyVisible, "a custom label replaces the generated duration tag");
    ChoosePreset("Сбросить условия");
    Wait(() => RowCount() == 8);

    TextBox RangeEnd(string field) => dialog.GetVisualDescendants().OfType<TextBox>()
        .Single(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == $"{field} по");
    dialog = Open();
    ConditionFields("Поле").Single().SelectedItem = "Длительность";
    comparison = ConditionFields("Сравнение").Single();
    comparison.SelectedItem = "диапазон";
    lower = Values(dialog).Single();
    var upper = RangeEnd("Длительность");
    applyDuration = dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Применить к журналу"));
    lower.Text = "1000";
    Wait(() => !applyDuration.IsEnabled && upper.Classes.Contains("invalid") && HasText(dialog, "Укажите начало и конец"));
    upper.Text = "999";
    Wait(() => !applyDuration.IsEnabled && HasText(dialog, "должно быть не меньше"));
    upper.Text = "-1";
    Wait(() => !applyDuration.IsEnabled && HasText(dialog, "Введите целое число"));
    comparison.SelectedItem = "=";
    Wait(() => !upper.IsEffectivelyVisible && applyDuration.IsEnabled && HasText(dialog, "Будет показано 1 из"));
    comparison.SelectedItem = "диапазон";
    lower.Text = "0 мс";
    upper.Text = "0";
    Wait(() => applyDuration.IsEnabled && HasText(dialog, "Будет показано 2 из"));
    lower.Text = "1000";
    upper.Text = "2150";
    Wait(() => HasText(dialog, "Будет показано 3 из"));
    if (shots != null)
    {
        foreach (var theme in new[] { "Paper", "Midnight", "Harbor" })
        {
            app.ApplyTheme(theme);
            dialog.UpdateLayout();
            using var frame = dialog.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(shots, $"duration-range-{theme}.png"));
        }
        app.ApplyTheme(originalTheme);
    }
    PressSaveCommand(dialog, "Сохранить как новый…");
    var durationRangeNaming = dialog.OwnedWindows.Single();
    Wait(() => durationRangeNaming.GetVisualDescendants().OfType<TextBox>().Any());
    durationRangeNaming.GetVisualDescendants().OfType<TextBox>().Single().Text = "Длительность запросов";
    Press(durationRangeNaming, "Сохранить");
    Wait(() => !durationRangeNaming.IsVisible && HasText(dialog, "Набор «Длительность запросов» сохранён"));
    Press(dialog, "Отмена");
    ChoosePreset("Длительность запросов");
    Wait(() => RowCount() == 3);
    Check(journal.ItemsSource.Cast<Exchange>().Select(row => row.DurationMs).Order().SequenceEqual([1000L, 1500L, 2150L]),
        "one saved duration range includes both boundaries and excludes unknown durations");
    var rangeTag = FilterAction("Приостановить условие «с 1000 мс по 2,15с»");
    Check(AutomationProperties.GetName(rangeTag)!.Contains("с 1000 мс по 2150 мс"), "range hint retains exact milliseconds");
    rangeTag.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => RowCount() == 8);
    FilterAction("Возобновить «с 1000 мс по 2,15с»").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => RowCount() == 3);
    dialog = Open();
    Check(Equals(ConditionFields("Сравнение").Single().SelectedItem, "диапазон") &&
        Values(dialog).Single().Text == "1000" && RangeEnd("Длительность").Text == "2150", "duration restores both endpoints in one row");
    Press(dialog, "Очистить все фильтры");
    Press(dialog, "Применить к журналу");
    Wait(() => RowCount() == 8);
    search.Clear();
    Wait(() => RowCount() == total + 14);

    JournalImport.Entry At(string path, int hour, int minute, int second, int ms = 0) => new(
        new Packet { Url = "https://time-filter.test/" + path }, new Packet { Status = 200 },
        new DateTimeOffset(new DateTime(2026, 1, 15, hour, minute, second, ms, DateTimeKind.Local)).ToUniversalTime(), 1);
    session.Import([At("substring", 9, 12, 15), At("before", 12, 14, 59, 999), At("start", 12, 15, 0),
        At("end", 12, 15, 59, 999), At("after", 12, 16, 0)]);
    Call(owner, "RefreshJournal");
    search.Text = "time-filter.test";
    Wait(() => RowCount() == 5);
    dialog = Open();
    var timeInput = Values(dialog).Single();
    ConditionFields("Поле").Single().SelectedItem = "Время";
    var timeOp = ConditionFields("Сравнение").Single();
    var applyTime = dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Применить к журналу"));
    Check(Equals(timeOp.SelectedItem, "=") && timeOp.ItemsSource!.Cast<string>().SequenceEqual(["=", "диапазон", "≠", "≥", ">", "≤", "<"]) &&
        timeInput.Watermark?.Contains("12:15") == true, "time defaults to equality and offers clock comparisons");
    timeInput.Text = "24:00";
    Wait(() => !applyTime.IsEnabled && timeInput.Classes.Contains("invalid") && HasText(dialog, "Введите время"));
    timeInput.Text = "12:15:59";
    Wait(() => applyTime.IsEnabled && HasText(dialog, "Будет показано 1 из"));
    timeInput.Text = "12:15";
    Wait(() => applyTime.IsEnabled && HasText(dialog, "Будет показано 2 из"));
    if (shots != null)
    {
        timeInput.Focus(NavigationMethod.Tab);
        dialog.UpdateLayout();
        using var frame = dialog.CaptureRenderedFrame()!;
        frame.Save(Path.Combine(shots, "time-filter-minute.png"));
    }
    foreach (var (operation, expected) in new[] { (">", 1), ("≤", 4), ("<", 2), ("≠", 3), ("=", 2), ("≥", 3) })
    {
        timeOp.SelectedItem = operation;
        Wait(() => HasText(dialog, $"Будет показано {expected} из"));
    }
    Chip(dialog, "И").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Press(dialog, "Добавить условие");
    ConditionFields("Поле")[1].SelectedItem = "Время";
    ConditionFields("Сравнение")[1].SelectedItem = "<";
    Values(dialog)[1].Text = "12:16";
    Wait(() => HasText(dialog, "Будет показано 2 из"));
    if (shots != null)
    {
        foreach (var theme in new[] { "Paper", "Midnight", "Harbor" })
        {
            app.ApplyTheme(theme);
            dialog.UpdateLayout();
            using var frame = dialog.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(shots, $"time-filter-{theme}.png"));
        }
        app.ApplyTheme(originalTheme);
    }
    Press(dialog, "Применить к журналу");
    Wait(() => RowCount() == 2);
    Check(journal.ItemsSource.Cast<Exchange>().Select(r => r.Path).Order().SequenceEqual(["/end", "/start"]),
        "minute range includes both boundaries and excludes the same digits in minutes and seconds");
    FilterAction("Приостановить условие «≥ 12:15»");
    dialog = Open();
    Check(ConditionFields("Сравнение").Select(control => control.SelectedItem).SequenceEqual(["≥", "<"]),
        "applied time comparisons reopen unchanged");
    Press(dialog, "Очистить все фильтры");
    ConditionFields("Поле").Single().SelectedItem = "Время";
    timeOp = ConditionFields("Сравнение").Single();
    timeOp.SelectedItem = "диапазон";
    timeInput = Values(dialog).Single();
    var timeEnd = RangeEnd("Время");
    applyTime = dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Применить к журналу"));
    timeEnd.Text = "12:15";
    Wait(() => !applyTime.IsEnabled && timeInput.Classes.Contains("invalid") && !timeEnd.Classes.Contains("invalid"));
    timeInput.Text = "12:14";
    timeEnd.Text = "12:60";
    Wait(() => !applyTime.IsEnabled && timeEnd.Classes.Contains("invalid") && !timeInput.Classes.Contains("invalid"));
    timeOp.SelectedItem = "=";
    Wait(() => !timeEnd.IsEffectivelyVisible && applyTime.IsEnabled && HasText(dialog, "Будет показано 1 из"));
    timeOp.SelectedItem = "диапазон";
    timeEnd.Text = "12:15";
    Wait(() => applyTime.IsEnabled && HasText(dialog, "Будет показано 3 из"));
    timeInput.Focus(NavigationMethod.Tab);
    dialog.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
    dialog.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
    Wait(() => timeEnd.IsFocused);
    if (shots != null)
    {
        foreach (var theme in new[] { "Paper", "Midnight", "Harbor" })
        {
            app.ApplyTheme(theme);
            dialog.UpdateLayout();
            using var frame = dialog.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(shots, $"time-range-{theme}.png"));
        }
        app.ApplyTheme(originalTheme);
    }
    PressSaveCommand(dialog, "Сохранить как новый…");
    var rangeNaming = dialog.OwnedWindows.Single();
    Wait(() => rangeNaming.GetVisualDescendants().OfType<TextBox>().Any());
    rangeNaming.GetVisualDescendants().OfType<TextBox>().Single().Text = "Время запросов";
    Press(rangeNaming, "Сохранить");
    Wait(() => !rangeNaming.IsVisible && HasText(dialog, "Набор «Время запросов» сохранён"));
    Press(dialog, "Отмена");
    ChoosePreset("Время запросов");
    Wait(() => RowCount() == 3);
    Check(journal.ItemsSource.Cast<Exchange>().Select(r => r.Path).Order().SequenceEqual(["/before", "/end", "/start"]),
        "a single saved time range includes the whole final minute");
    FilterAction("Приостановить условие «с 12:14 по 12:15»").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => RowCount() == 5);
    FilterAction("Возобновить «с 12:14 по 12:15»").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => RowCount() == 3);
    dialog = Open();
    Check(Equals(ConditionFields("Сравнение").Single().SelectedItem, "диапазон") &&
        Values(dialog).Single().Text == "12:14" && RangeEnd("Время").Text == "12:15", "one time condition restores both endpoints");
    Press(dialog, "Очистить все фильтры");
    Press(dialog, "Применить к журналу");
    Wait(() => RowCount() == 5);
    search.Clear();
    Wait(() => RowCount() == total + 19);

    JournalImport.Entry Sized(string path, long request, long response) => new(
        new Packet { Url = "https://size-filter.test/" + path }, new Packet { Status = 200 },
        DateTimeOffset.UtcNow, 1, RequestBytes: request, ResponseBytes: response);
    session.Import([Sized("zero", 0, 0), Sized("before", 999, 1999), Sized("lower", 1000, 2000),
        Sized("next", 1001, 1_000_000), Sized("upper", 1500, 1_000_001), Sized("after", 1501, 1999)]);
    Call(owner, "RefreshJournal");
    search.Text = "size-filter.test";
    Wait(() => RowCount() == 6);
    dialog = Open();
    ConditionFields("Поле").Single().SelectedItem = "Размер запроса";
    var sizeOp = ConditionFields("Сравнение").Single();
    var requestSize = Values(dialog).Single();
    var applySize = dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Применить к журналу"));
    requestSize.Text = "1 кБ";
    foreach (var (operation, expected) in new[] { (">", 3), ("≥", 4), ("<", 2), ("≤", 3), ("=", 1), ("≠", 5) })
    {
        sizeOp.SelectedItem = operation;
        Wait(() => HasText(dialog, $"Будет показано {expected} из"));
    }
    sizeOp.SelectedItem = "диапазон";
    var requestEnd = RangeEnd("Размер запроса");
    Wait(() => !applySize.IsEnabled && requestEnd.Classes.Contains("invalid"));
    requestEnd.Text = "999";
    Wait(() => !applySize.IsEnabled && HasText(dialog, "должно быть не меньше"));
    requestEnd.Text = "1,5 кБ";
    Wait(() => applySize.IsEnabled && HasText(dialog, "Будет показано 3 из"));
    Chip(dialog, "И").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Press(dialog, "Добавить условие");
    ConditionFields("Поле")[1].SelectedItem = "Размер ответа";
    ConditionFields("Сравнение")[1].SelectedItem = "диапазон";
    Values(dialog)[1].Text = "2000";
    var responseEnd = RangeEnd("Размер ответа");
    responseEnd.Text = "0,5 Б";
    Wait(() => !applySize.IsEnabled && responseEnd.Classes.Contains("invalid"));
    responseEnd.Text = "1 МБ";
    Wait(() => applySize.IsEnabled && HasText(dialog, "Будет показано 2 из"));
    if (shots != null)
    {
        foreach (var theme in new[] { "Paper", "Midnight", "Harbor" })
        {
            app.ApplyTheme(theme);
            dialog.UpdateLayout();
            using var frame = dialog.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(shots, $"size-range-{theme}.png"));
        }
        app.ApplyTheme(originalTheme);
    }
    Press(dialog, "Применить к журналу");
    Wait(() => RowCount() == 2);
    Check(journal.ItemsSource.Cast<Exchange>().Select(r => r.Path).Order().SequenceEqual(["/lower", "/next"]),
        "request and response size ranges are independent and include both byte boundaries");
    FilterAction("Приостановить условие «Запрос с 1 кБ по 1,5 кБ»");
    FilterAction("Приостановить условие «Ответ с 2 кБ по 1 МБ»").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => RowCount() == 3);
    dialog = Open();
    Check(RangeEnd("Размер запроса").Text == "1,5 кБ" && RangeEnd("Размер ответа").Text == "1 МБ",
        "both size ranges reopen with their original units after pausing one");
    Press(dialog, "Очистить все фильтры");
    Press(dialog, "Применить к журналу");
    Wait(() => RowCount() == 6);

    var requestIds = journal.ItemsSource.Cast<Exchange>().Select(r => r.Id).Order().ToArray();
    dialog = Open();
    ConditionFields("Поле").Single().SelectedItem = "№";
    var numberOp = ConditionFields("Сравнение").Single();
    var numberInput = Values(dialog).Single();
    var applyNumber = dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Применить к журналу"));
    Check(Equals(numberOp.SelectedItem, "="), "request numbers default to exact equality");
    numberInput.Text = "1,5";
    Wait(() => !applyNumber.IsEnabled && numberInput.Classes.Contains("invalid") && HasText(dialog, "номер запроса от 1"));
    numberInput.Text = requestIds[2].ToString();
    foreach (var (operation, expected) in new[] { ("=", 1), ("≠", 5), ("<", 2), ("≤", 3), ("≥", 4), (">", 3) })
    {
        numberOp.SelectedItem = operation;
        Wait(() => HasText(dialog, $"Будет показано {expected} из"));
    }
    numberOp.SelectedItem = "диапазон";
    var numberEnd = RangeEnd("Номер запроса");
    Wait(() => !applyNumber.IsEnabled && numberEnd.Classes.Contains("invalid"));
    numberEnd.Text = requestIds[1].ToString();
    Wait(() => !applyNumber.IsEnabled && HasText(dialog, "должно быть не меньше"));
    numberEnd.Text = requestIds[2].ToString();
    Wait(() => applyNumber.IsEnabled && HasText(dialog, "Будет показано 1 из"));
    numberEnd.Text = requestIds[4].ToString();
    Wait(() => HasText(dialog, "Будет показано 3 из"));
    if (shots != null)
    {
        foreach (var theme in new[] { "Paper", "Midnight", "Harbor" })
        {
            app.ApplyTheme(theme);
            dialog.UpdateLayout();
            using var frame = dialog.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(shots, $"number-range-{theme}.png"));
        }
        app.ApplyTheme(originalTheme);
    }
    Press(dialog, "Применить к журналу");
    Wait(() => RowCount() == 3);
    Check(journal.ItemsSource.Cast<Exchange>().Select(r => r.Id).Order().SequenceEqual(requestIds[2..5]),
        "request number uses the IDs from the journal, including both endpoints");
    var numberCaption = $"№ с {requestIds[2]} по {requestIds[4]}";
    FilterAction($"Приостановить условие «{numberCaption}»").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => RowCount() == 6);
    FilterAction($"Возобновить «{numberCaption}»").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => RowCount() == 3);
    dialog = Open();
    Check(Equals(ConditionFields("Сравнение").Single().SelectedItem, "диапазон") &&
        Values(dialog).Single().Text == requestIds[2].ToString() && RangeEnd("Номер запроса").Text == requestIds[4].ToString(),
        "request number restores both limits in one condition");
    Press(dialog, "Очистить все фильтры");
    Press(dialog, "Применить к журналу");
    Wait(() => RowCount() == 6);
    search.Clear();
    Wait(() => RowCount() == total + 25);
}

static void CheckPhoneCertificateUi(MainWindow owner)
{
    var session = Field<TraceSession>(owner, "session");
    if (session.Certificates.RequiresPassphrase && !session.Certificates.IsReady)
        session.UnlockCertificates(Guid.NewGuid().ToString("N"));
    Call(owner, "OpenHttpsCertificates", null, new RoutedEventArgs());
    var certificates = owner.OwnedWindows.Single(w => w.Title == "Сертификат HTTPS");
    certificates.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Установить на телефон…"))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    var phone = certificates.OwnedWindows.Single(w => w.Title == "Установить сертификат на телефон");
    Check(phone.GetVisualDescendants().OfType<TextBox>().Any(box => box.IsReadOnly && box.Text == TraceSession.PhoneCertificateUrl) &&
        phone.GetVisualDescendants().OfType<Image>().Any(image => image.Source is global::Avalonia.Media.Imaging.Bitmap),
        "phone certificate dialog shows a QR image and a selectable download URL");
    phone.Close();
    certificates.Close();

    Check(!owner.GetVisualDescendants().OfType<Button>().Any(button => AutomationProperties.GetName(button) == "Справка TraceDesk"),
        "the main title bar has no separate help button");
    owner.KeyPress(Key.F1, RawInputModifiers.None, PhysicalKey.F1, null);
    owner.KeyRelease(Key.F1, RawInputModifiers.None, PhysicalKey.F1, null);
    var help = owner.OwnedWindows.Single(w => w.Title == "Справка TraceDesk");
    Check(owner.IsEnabled && help.GetVisualDescendants().OfType<SelectableTextBlock>()
        .Any(label => label.Text == TraceSession.SampleUrl),
        "non-modal help opens the phone topic and shows the HTTP check");
    var copyButtons = help.GetVisualDescendants().OfType<Button>()
        .Where(button => AutomationProperties.GetName(button)?.StartsWith("Скопировать", StringComparison.Ordinal) == true).ToArray();
    Check(copyButtons.Length == 3 && copyButtons.All(button => button.Content is IconGlyph { Kind: "Copy" }),
        "host, port and test URL use labeled copy icons");
    var android = help.GetVisualDescendants().OfType<Expander>().Single(expander => Equals(expander.Header, "Показать экран Android"));
    android.IsExpanded = true;
    Check(android.Content is Image { Source: global::Avalonia.Media.Imaging.CroppedBitmap } &&
        File.Exists(MainWindow.AndroidSetupGuidePath), "the Android screenshot is included in the help bundle");
    help.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "iPhone"))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(!android.IsVisible && help.GetVisualDescendants().OfType<TextBlock>().Any(label =>
        label.IsEffectivelyVisible && label.Text?.Contains("Настройка прокси", StringComparison.Ordinal) == true),
        "the platform switch shows the iPhone settings path");
    help.Close();
}

static void CheckLivePhoneHelp(MainWindow owner)
{
    var session = Field<TraceSession>(owner, "session");
    var include = session.IncludeInJournal;
    Call(owner, "ShowFullHelp", null, new RoutedEventArgs());
    var help = owner.OwnedWindows.Single(w => w.Title == "Справка TraceDesk");

    Button Action(string text) => help.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, text));
    void Press(string text) => Action(text).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    bool HasHelpText(string text) => help.GetVisualDescendants().OfType<TextBlock>().Any(label =>
        label.IsEffectivelyVisible && label.Text?.Contains(text, StringComparison.Ordinal) == true);
    try
    {
        Press("Настройки подключения");
        var general = help.OwnedWindows.Single(w => w.Title == "Настройки");
        var network = general.GetVisualDescendants().OfType<ComboBox>().Single(box => box.Name == "NetworkProxyAddress");
        if (network.ItemCount <= 1)
        {
            general.Close();
            Console.WriteLine("SKIP live phone help: no external IPv4 address");
            return;
        }

        using var freePort = new TcpListener(IPAddress.Loopback, 0);
        freePort.Start();
        int port = ((IPEndPoint)freePort.LocalEndpoint).Port;
        freePort.Stop();
        network.SelectedIndex = 1;
        general.GetVisualDescendants().OfType<NumericUpDown>().First().Value = port;
        general.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Сохранить"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(() => !general.IsVisible && Action("Запустить вручную").IsVisible);
        Press("Запустить вручную");
        Wait(() => session.Running && HasHelpText("Ожидаем тестовый запрос"));
        Check(help.GetVisualDescendants().OfType<SelectableTextBlock>().Any(text =>
                text.Text == session.NetworkAddress?.ToString()) &&
            help.GetVisualDescendants().OfType<SelectableTextBlock>().Any(text => text.Text == port.ToString()),
            "help shows the address and port of the running network capture");

        var local = session.SendAsync(new Packet { Url = TraceSession.SampleUrl });
        Wait(() => local.IsCompleted);
        local.GetAwaiter().GetResult();
        Check(HasHelpText("Ожидаем тестовый запрос"), "a local test request does not complete the phone check");

        const string peer = "192.0.2.42";
        var process = typeof(TraceSession).GetMethod("Process", BindingFlags.NonPublic | BindingFlags.Instance)!;
        void RemoteRequest()
        {
            var received = (Task)process.Invoke(session,
                [new Packet { Url = TraceSession.SampleUrl, DeviceId = peer }, null, CancellationToken.None])!;
            Wait(() => received.IsCompleted);
            received.GetAwaiter().GetResult();
        }

        session.IncludeInJournal = _ => false;
        RemoteRequest();
        Wait(() => HasHelpText(peer));
        Check(HasHelpText("Проверьте правила записи") && !Action("Открыть в журнале").IsVisible,
            "the remote check completes even when journal recording excludes the host");

        const string previousSearch = "не совпадает с тестовым URL";
        var search = owner.FindControl<TextBox>("UrlSearch")!;
        search.Text = previousSearch;
        var grid = owner.FindControl<DataGrid>("Journal")!;
        Wait(() => grid.ItemsSource is System.Collections.ICollection { Count: 0 });
        session.IncludeInJournal = include;
        RemoteRequest();
        Wait(() => Action("Открыть в журнале").IsVisible);
        Press("Открыть в журнале");
        Wait(() => !help.IsVisible && grid.SelectedItem is Exchange { DeviceId: peer });
        Check(search.Text == TraceSession.SampleUrl, "the phone check opens a separate journal when filters hide the matching entry");
        Call(owner, "ShowJournalWorkspace", null, new RoutedEventArgs());
        Check(search.Text == previousSearch, "the previous journal keeps its filters");
    }
    finally
    {
        session.IncludeInJournal = include;
        help.Close();
        var stop = session.StopAsync();
        Wait(() => stop.IsCompleted);
        stop.GetAwaiter().GetResult();
    }
}

static void CheckCertificatePrompt(MainWindow owner, string directory)
{
    using var certificates = new Certificates(directory, requiresPassphrase: true);
    var store = CertificatePasswordStore.Create(directory, Guid.NewGuid().ToString("N"));
    foreach (bool skip in new[] { false, true })
    {
        var result = owner.RequestCertificateUnlock(owner, certificates, password => certificates.Unlock(password),
            store, startingCapture: true);
        var dialog = owner.OwnedWindows.Single(w => w.Title == "Создать сертификат HTTPS");
        var controls = dialog.GetVisualDescendants().ToList();
        Check(controls.OfType<CheckBox>().Any(c => Equals(c.Content, "Запомнить в Связке ключей macOS")) == OperatingSystem.IsMacOS(),
            "remember password is offered only on macOS");
        controls.OfType<Button>().Single(b => Equals(b.Content, skip ? "Начать без расшифровки HTTPS" : "Отмена"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(() => result.IsCompleted);
        Check(result.GetAwaiter().GetResult() == skip && !certificates.HasStoredAuthority,
            "skipping and cancelling are distinct and neither creates a certificate");
    }
}

static void CheckProxymanImport(MainWindow owner, string directory)
{
    string source = Path.Combine(directory, "source");
    Check(ProxymanProfile.ReadIfPresent(source) == null, "missing default profile triggers manual selection");
    Directory.CreateDirectory(source);
    Check(ProxymanProfile.ReadIfPresent(source) == null, "empty default folder triggers manual selection");
    void Write(string name, string content)
    {
        string path = Path.Combine(source, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
    Write("config.json", """{"PROXY_PORT":18222,"APP_CONFIG_KEY_SCRIPTING_TOOL_IS_ENABLED":false,"APP_CONFIG_KEY_ALLOW_LIST_TOOL_IS_ENABLED":false}""");
    Write("user-data/SourceListService.json", """{"pinnedDomains":["pinned.test"]}""");
    Write("user-data/AllowListFile", """[{"url":"allow.test"},{"url":"*.skip.test"}]""");
    Write("user-data/BlockListFile", """[{"url":"block.test"},{"url":"https://extra.test:443/path"}]""");
    Write("user-data/ssl-proxying-list-tool.json", """{"entries":[{"type":"DOMAIN","name":"tls.test"}]}""");
    Write("debugging-rules/BreakpointFiles-RuleTree.json", """
        {"nodes":[{"isEnabled":false,"children":[{"name":"bp","entry":{"id":"b","method":{"matchingMode":"exact","exactHTTPMethod":{"name":"GET"}},"matcher":{"pattern":"^http://localhost/b$"},"responseEnablded":true}}]}]}
        """);
    Write("debugging-rules/ScriptingFiles-RuleTree.json", """
        {"nodes":[{"name":"js","entry":{"id":"s","method":{"matchingMode":"any"},"matcher":{"pattern":"^http://localhost/b$"},"filePath":"old/path/test.js","isEnableRequest":false,"isEnableResponse":true}}]}
        """);
    Write("scripts/test.js","function onResponse(context,url,request,response){return response;}");
    Write("debugging-rules/MapLocalFiles-RuleTree.json", """
        {"nodes":[{"name":"map","entry":{"id":"m","method":{"matchingMode":"any"},"matcher":{"pattern":"^http://localhost/b$"},"localFile":{"path":"reply.json"},"advanceSettings":{"delayMs":450}}},
        {"name":"missing","entry":{"id":"x","method":{"matchingMode":"any"},"matcher":{"pattern":".*"},"localFile":{"path":"missing.json"}}}]}
        """);
    Write("map-local/reply.json","HTTP/1.1 201 Created\r\nContent-Type: application/json\r\nContent-Encoding: gzip\r\nContent-Length: 42\r\n\r\n{\"ok\":true}");
    var profile = ProxymanProfile.Read(source);
    Check(profile.Warnings.Count(w => w.Result == ProxymanProfile.Outcome.Skipped) == 3
        && profile.Warnings.Any(w => w.Result == ProxymanProfile.Outcome.Adjusted && w.MapId == profile.Maps.Single().Rule.Id)
        && profile.Included.SetEquals(["allow.test"]), "import preview identifies a map with a delay");
    var session = Field<TraceSession>(owner, "session");
    Window Open()
    {
        Call(owner, "PreviewProxyman", profile, source);
        return owner.OwnedWindows.Single(w => w.Title == "Импорт настроек Proxyman");
    }
    var preview = Open();
    Check(preview.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("Будут пропущены: 3") == true),
        "import outcomes are visible before opening the report");
    Check(preview.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Сменить папку…")), "profile folder can be changed after discovery");
    Wait(() => preview.GetVisualDescendants().OfType<SelectableTextBlock>().Any(t => t.Text == "*.skip.test"));
    Check(preview.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("Восстановите файл") == true),
        "details identify the original entry and how to fix it");
    Write("map-local/missing.json", "{}");
    preview.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Перечитать профиль"))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => preview.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Замечания (3)"));
    Check(!preview.GetVisualDescendants().OfType<SelectableTextBlock>().Any(t => t.Text == "missing"),
        "rereading the profile replaces resolved notices before import");
    preview.Close();
    Check(!session.Rules.Read().Maps.Any(), "cancel leaves destination rules intact");
    void Apply(int added)
    {
        var dialog = Open();
        var sourceRow = (StackPanel)dialog.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Single(t => t.Text == "https://extra.test:443/path").Parent!;
        var hostBox = sourceRow.GetVisualDescendants().OfType<TextBox>().Single();
        Check(hostBox.Text == "extra.test", "preview extracts the exact host from a URL");
        void Choose(string label) => sourceRow.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, label))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Choose("Преобразовать в хост");
        Choose("Пропустить");
        Choose("Преобразовать в хост");
        dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content,"Импортировать"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(() => owner.FindControl<TextBlock>("Feedback")!.Text?.Contains($"Добавлено правил: {added}.") == true);
    }
    Apply(3);
    var rules = session.Rules.Read();
    Check(rules.Breakpoints.Single() is { Enabled:false, Stage:"Response", Method:"GET" }
        && rules.Scripts.Single() is { Format: ScriptRule.HooksFormat, ProxymanRequest:false, ProxymanResponse:true } && !rules.ScriptsEnabled,
        "group state, tool state, method and stages survive");
    var map = rules.Maps.Single();
    Check(map.Status == 201 && rules.Delays.Count == 0 && map.MatchesUrl("http://localhost/b") && !map.MatchesUrl("http://localhost/c")
        && File.ReadAllText(map.FilePath) == "{\"ok\":true}" && map.Headers.Single().Name == "Content-Type",
        "local response body, headers, status and matcher survive");
    using var journal = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "journal-ui.json")));
    var cfg = journal.RootElement;
    Check(cfg.GetProperty("PinnedHosts").EnumerateArray().Any(v => v.GetString() == "pinned.test")
        && cfg.GetProperty("ExcludeHosts").EnumerateArray().Select(v => v.GetString()).ToHashSet().SetEquals(["block.test", "extra.test"])
        && !cfg.GetProperty("IncludeHostsEnabled").GetBoolean() && session.InspectHosts.Contains("tls.test"),
        "journal policies, pinned hosts and HTTPS selection are applied separately");
    Check(!owner.FindControl<Button>("IncludeHostsIndicator")!.IsVisible && owner.FindControl<Button>("ExcludeHostsIndicator")!.IsVisible,
        "only the enabled host list appears in the footer after import");
    using var prefs = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(directory,"window.json")));
    Check(prefs.RootElement.GetProperty("Port").GetInt32() == 18222, "proxy port persists");
    Apply(0);
    Check(session.Rules.Read().Maps.Single().FilePath == map.FilePath, "repeat import reuses existing records and body");
}

static void CheckCompactMainCaption(MainWindow owner)
{
    CheckWindowCorners(owner);
    var app = (App)Application.Current!;
    var menu = owner.FindControl<Menu>("CaptionMenu")!;
    var brand = owner.FindControl<StackPanel>("CaptionBrand")!;
    var mark = brand.Children.OfType<Border>().Single();
    var label = brand.Children.OfType<TextBlock>().Single();
    var buttons = owner.FindControl<StackPanel>("CaptionButtons")!;
    owner.Width = 830;
    owner.Height = 480;
    buttons.SetCurrentValue(Visual.IsVisibleProperty, true);
    owner.UpdateLayout();
    Check(label.FontSize == 18 && mark.Bounds.Size == new Size(14, 14) && menu.Bounds.Right < buttons.Bounds.Left,
        "the default Studio title leaves room for the menu at the minimum width");
    AppearanceChecks.ToggleCompact(owner, Wait);
    owner.UpdateLayout();
    Check(mark.Bounds.Size == new Size(12, 12) && mark.Padding == new Thickness(1) &&
        mark.CornerRadius == new CornerRadius(3) && mark.Child is IconGlyph wave &&
        wave.Bounds.Size == new Size(10, 10) && wave.StrokeThickness == 2.4 &&
        label.FontSize == 14 && label.FontWeight == FontWeight.Bold && label.Bounds.Left - mark.Bounds.Right == 6,
        "the main caption centers a 10-DIP wave in a 12-DIP badge beside the TraceDesk title");
    Check(menu.Bounds.Height == 35 && buttons.Children.OfType<Button>().All(b =>
            b.Bounds.Size == new Size(44, 35) && b.Content is IconGlyph glyph && glyph.Bounds.Size == new Size(13, 13)) &&
        menu.Bounds.Right < buttons.Bounds.Left,
        "the 830-DIP main caption fits its menu, drag region and three window actions in 35 DIP");
    AppearanceChecks.ToggleCompact(owner, Wait);
    foreach (int percent in new[] { 125, 150, 100 })
    {
        app.ApplyAppearance(new AppearanceSettings(Scale: percent));
        Call(app, "ScaleContent", owner);
        owner.UpdateLayout();
        double height = menu.TranslatePoint(new Point(0, menu.Bounds.Height), owner)!.Value.Y -
            menu.TranslatePoint(default, owner)!.Value.Y;
        Check(Math.Abs(height - 35 * percent / 100d) <= 1 &&
            Math.Abs(height - owner.ExtendClientAreaTitleBarHeightHint) <= 1,
            $"the main caption and Windows title-bar hint follow interface scale {percent}%");
    }
}

static void CheckNativeCaptionMenu(MainWindow owner)
{
    var windowMenu = owner.FindControl<Menu>("CaptionMenu")!;
    if (OperatingSystem.IsWindows())
        Check(windowMenu.IsVisible && NativeMenu.GetMenu(owner) == null, "Windows keeps its menu in the window");

    var nativeMenu = NativeMenu.GetMenu(owner) ?? owner.CreateNativeCaptionMenu();
    var groups = nativeMenu.Items.OfType<NativeMenuItem>().ToArray();
    Check(groups.Select(item => item.Header).SequenceEqual(["Файл", "Вид", "Инструменты", "Справка"]),
        "macOS does not duplicate Settings in the window menu");
    Check(groups.Single(item => item.Header == "Справка").Menu!.Items.OfType<NativeMenuItem>()
        .Any(item => item.Header == "Проверить обновления…" && item.Command?.CanExecute(null) == true),
        "macOS native Help menu can check for updates");
    var view = groups.Single(item => item.Header == "Вид").Menu!;
    var file = groups.Single(item => item.Header == "Файл").Menu!;
    var settings = owner.CreateNativeSettingsItem();
    Check(settings.Header == "Настройки" && settings.Menu == null && settings.Gesture?.Key == Key.OemComma &&
          settings.Gesture.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control),
        "the app menu opens Settings directly with the platform shortcut");
    NativeMenuItem Find(NativeMenu menu, string header) => menu.Items.OfType<NativeMenuItem>().Single(item => item.Header == header);
    var themes = Find(view, "Тема оформления").Menu!.Items.OfType<NativeMenuItem>().ToArray();
    var app = (App)Application.Current!;
    var themeKey = app.CurrentThemeKey;
    Check(themes.Select(item => item.Header).SequenceEqual(App.Themes.Select(theme =>
        theme.Key == themeKey ? $"{theme.Label} (текущая)" : theme.Label)) &&
        view.Items.OfType<NativeMenuItem>().All(item => item.Header != "Фильтры журнала…"),
        "macOS native View menu includes the themes and omits the journal filters");
    app.ApplyTheme("Harbor");
    var paper = themes.Single(item => item.Header == "Фарфор");
    paper.Command!.Execute(null);
    Check(app.CurrentThemeKey == "Paper" && paper.Header == "Фарфор (текущая)" &&
        themes.All(item => item.ToggleType == NativeMenuItemToggleType.None),
        "selecting a native theme updates the palette and current theme label");
    app.ApplyTheme(themeKey);
    Check(file.Items.OfType<NativeMenuItemSeparator>().Count() == 1 &&
        Find(file, "Импорт из Proxyman…").Command?.CanExecute(null) == true, "macOS File offers Proxyman import");
    var wrapItem = owner.FindControl<MenuItem>("WrapMenu")!;
    string oldLabel = (string)wrapItem.Header!;
    var wrap = Find(view, oldLabel);
    var beforeIcon = wrap.Icon;
    wrap.Command!.Execute(null);
    Check(wrap.ToggleType == NativeMenuItemToggleType.None && wrap.Header != oldLabel &&
        beforeIcon != null && wrap.Icon != null && wrap.Icon != beforeIcon &&
        wrap.Header == (string)wrapItem.Header! && Equals(wrap.Gesture, owner.WrapShortcut),
        "native View updates the wrap action and icon and displays its shortcut without a checkmark");
    wrap.Command.Execute(null);

    Check(view.Items.OfType<NativeMenuItem>().All(item => item.Header is not
        ("Включить компактный режим" or "Выключить компактный режим" or "Шрифт и масштаб…")),
        "native View leaves typography and density to Settings");

    var layout = owner.FindControl<MenuItem>("LayoutMenu")!;
    string layoutLabel = (string)layout.Header!;
    var nativeLayout = Find(view, layoutLabel);
    nativeLayout.Command!.Execute(null);
    Check(nativeLayout.Header != layoutLabel && Equals(nativeLayout.Header, layout.Header),
        "macOS native menu updates the inspector position label after changing the layout");
    nativeLayout.Command.Execute(null);

    var sidebar = owner.FindControl<Grid>("HostSidebar")!;
    var splitter = owner.FindControl<GridSplitter>("SidebarSplitter")!;
    var toggle = owner.FindControl<Button>("HostToggle")!;
    var glyph = owner.FindControl<IconGlyph>("HostToggleIcon")!;
    var capture = owner.FindControl<Button>("CaptureButton")!;
    var toolbarBand = owner.FindControl<Border>("JournalToolbarBand")!;
    var captureGroup = capture.FindAncestorOfType<Border>()!;
    var workspace = owner.FindControl<Grid>("JournalWorkspace")!;
    var hostPanel = Find(view, "Скрыть панель хостов");
    var hostPanelSource = owner.FindControl<MenuItem>("HostPanelMenu")!;
    var hostCounts = Find(view, "Скрыть счётчики запросов по хостам");
    var hostCountsSource = owner.FindControl<MenuItem>("HostCountsMenu")!;
    hostCounts.Command!.Execute(null);
    Check(hostCounts.ToggleType == NativeMenuItemToggleType.None && hostCounts.Header == "Показать счётчики запросов по хостам" &&
        Equals(hostCounts.Header, hostCountsSource.Header), "native View menu updates the counter action label");
    hostCounts.Command.Execute(null);
    owner.UpdateLayout();
    Point Center(Control control) => control.TranslatePoint(new Rect(control.Bounds.Size).Center, owner)!.Value;
    Check(toggle.Bounds.Size == new Size(28, 28) && glyph.Bounds.Size == new Size(20, 20) &&
        Center(glyph) == Center(toggle) &&
        toggle.Bounds.Height == captureGroup.Bounds.Height && Center(toggle).Y == Center(captureGroup).Y &&
        toggle.TranslatePoint(default, toolbarBand)?.X == 6 && captureGroup.TranslatePoint(default, toolbarBand)?.X == 48,
        "the host icon sits closer to the left edge while the capture group keeps its position");
    SkiaSharp.SKColor[] ReadHostIconRow()
    {
        using var rendered = owner.CaptureRenderedFrame()!;
        using var buffer = new MemoryStream();
        rendered.Save(buffer);
        buffer.Position = 0;
        using var pixels = SkiaSharp.SKBitmap.Decode(buffer);
        var start = toggle.TranslatePoint(new Point(-1, 14), owner)!.Value;
        return Enumerable.Range(0, 30).Select(x => pixels.GetPixel((int)start.X + x, (int)start.Y)).ToArray();
    }
    owner.MouseMove(default);
    foreach (string theme in new[] { "Signal", "Paper", "Midnight", "Harbor" })
    {
        app.ApplyTheme(theme);
        owner.UpdateLayout();
        Check(glyph.Foreground is ISolidColorBrush brush && brush.Color == ((ISolidColorBrush)app.Resources["Muted"]!).Color,
            $"the host icon uses the muted foreground in {theme}");
        var openIcon = ReadHostIconRow();
        hostPanel.Command!.Execute(null);
        var closedIcon = ReadHostIconRow();
        hostPanel.Command.Execute(null);
        var background = openIcon[0];
        Check(openIcon[1] == background && openIcon[^2] == background &&
            closedIcon[1] == background && closedIcon[^2] == background &&
            openIcon[6] != background && openIcon[^7] != background && !openIcon.SequenceEqual(closedIcon),
            $"the host icon changes arrow direction without adding a button border in {theme}");
    }
    app.ApplyTheme(themeKey);
    double sidebarWidth = sidebar.Bounds.Width;
    hostPanel.Command!.Execute(null);
    owner.UpdateLayout();
    Check(hostPanel.ToggleType == NativeMenuItemToggleType.None && hostPanel.Header == "Показать панель хостов" &&
        hostPanelSource.Icon is IconGlyph { Kind: "SidebarClosed" } && !sidebar.IsEffectivelyVisible && !splitter.IsEffectivelyVisible &&
        workspace.ColumnDefinitions[0].ActualWidth == 0 && workspace.ColumnDefinitions[1].ActualWidth == 0 &&
        toggle.Content is IconGlyph { Kind: "SidebarClosed" }, "hiding the host panel frees both columns and updates its toolbar icon");
    Check(toggle.Focus(NavigationMethod.Tab), "the host toggle accepts keyboard focus");
    owner.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    owner.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    Wait(() => sidebar.IsEffectivelyVisible && sidebar.Bounds.Width == sidebarWidth);
    Check(hostPanel.Header == "Скрыть панель хостов" && hostPanelSource.Icon is IconGlyph { Kind: "SidebarOpen" } &&
        splitter.IsEffectivelyVisible && toggle.Content is IconGlyph { Kind: "SidebarOpen" },
        "the toolbar button restores the host panel width and synchronizes the View menu");

    var export = owner.FindControl<MenuItem>("ExportHarMenu")!;
    var nativeExport = Find(file, (string)export.Header!);
    var enabled = export.IsEnabled;
    export.IsEnabled = false;
    Check(!nativeExport.Command!.CanExecute(null) && !nativeExport.IsEnabled, "macOS native menu disables unavailable actions");
    export.IsEnabled = true;
    Check(nativeExport.Command.CanExecute(null) && nativeExport.IsEnabled, "macOS native menu enables actions as they become available");
    export.IsEnabled = enabled;
}

static void CheckAppearanceMenu(MainWindow owner)
{
    var menu = owner.FindControl<Menu>("CaptionMenu")!;
    var file = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "_Файл"));
    var settings = owner.FindControl<MenuItem>("SettingsMenu")!;
    var view = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "_Вид"));
    var wrap = owner.FindControl<MenuItem>("WrapMenu")!;
    Check(view.Items.Contains(wrap) && view.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Цвета длительности…")) &&
        view.Items.Contains(owner.FindControl<MenuItem>("ThemeMenu")!) && view.Items.OfType<MenuItem>().All(item =>
            item.Header is not ("Включить компактный режим" or "Выключить компактный режим" or "Шрифт и масштаб…")),
        "View keeps wrap, duration colors and themes, leaving typography and density to Settings");
    Check(menu.Items.Contains(settings) && Equals(settings.Header, "_Настройки") && settings.Icon == null &&
        settings.Items.Count == 0, "Settings is a text-only action with no submenu");
    Check(settings.BorderThickness == view.BorderThickness && settings.Margin == view.Margin && settings.Padding == view.Padding,
        "Settings uses the same border and spacing as View");
    Check(file.Items.OfType<MenuItem>().Take(2).Select(item => item.Header).SequenceEqual([
        "Загрузить HAR…", "Импорт из Proxyman…"]), "File groups imports together");
    Check(view.Items.Concat(file.Items).OfType<MenuItem>().All(item =>
        item.Icon is IconGlyph glyph && Enum.GetValues<IconStyle>().All(style => IconArtwork.HasIcon(glyph.Kind, style))),
        "each View and File command has both icon styles");
    Check(wrap.ToggleType == MenuItemToggleType.None && Equals(wrap.InputGesture, owner.WrapShortcut),
        "wrap uses its configured gesture and no checkmark");
    var original = wrap.Header;
    var originalIcon = IconGlyph.GetMenuIcon(wrap);
    wrap.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    Check(!Equals(original, wrap.Header) && originalIcon != IconGlyph.GetMenuIcon(wrap), "wrap changes label and icon");
    wrap.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    file.IsSubMenuOpen = true;
    var popup = file.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().Single(p => p.Name == "PART_Popup");
    var background = (Border)popup.Child!;
    var app = (App)Application.Current!;
    foreach (var theme in new[] { "Paper", "Midnight", "Harbor" })
    {
        app.ApplyTheme(theme);
        Wait(() => Equals(background.Background, app.Resources["SurfaceAlt"]));
        Check(Equals(background.BorderBrush, app.Resources["Line"]), $"open menu uses active palette ({theme})");
    }
    file.IsSubMenuOpen = false;
    var dialog = SettingsChecks.Open(owner, "SettingsAppearance");
    dialog.UpdateLayout();
    var fonts = dialog.GetVisualDescendants().OfType<ComboBox>().Where(c => c.Items.Contains("Системный")).ToArray();
    Check(fonts.Length == 2 && fonts.All(c => c.Items.Contains("DejaVu Sans Mono") && c.Items.Contains("Monaco")),
        "both font selectors offer DejaVu Sans Mono and Monaco");
    var picker = fonts[1];
    picker.SelectedIndex = 2;
    var trigger = picker.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Background");
    Check(trigger.Background is ISolidColorBrush { Color.A: 0 }, "closed dropdown has a quiet background");
    picker.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F4 });
    Check(picker.IsDropDownOpen, "F4 opens the compact dropdown");
    Wait(() => picker.ContainerFromIndex(1) is ComboBoxItem { Bounds.Width: > 0 });
    var listPopup = picker.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().Single(p => p.Name == "PART_Popup");
    var listBorder = (Border)listPopup.Child!;
    var hovered = (ComboBoxItem)picker.ContainerFromIndex(1)!;
    var selected = (ComboBoxItem)picker.ContainerFromIndex(2)!;
    ((IPseudoClasses)hovered.Classes).Add(":pointerover");
    var hoverContent = hovered.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().Single(p => p.Name == "PART_ContentPresenter");
    var selectedContent = selected.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().Single(p => p.Name == "PART_ContentPresenter");
    var selectedBar = selected.GetVisualDescendants().OfType<Border>().Single(p => p.Name == "SelectionBar");
    var selectedCheck = selected.GetVisualDescendants().OfType<IconGlyph>().Single(p => p.Name == "SelectionCheck");
    var hoveredCheck = hovered.GetVisualDescendants().OfType<IconGlyph>().Single(p => p.Name == "SelectionCheck");
    foreach (var (theme, _, _) in App.Themes)
    {
        app.ApplyTheme(theme);
        Dispatcher.UIThread.RunJobs();
        Check(picker.IsDropDownOpen && Equals(trigger.Background, app.Resources["SurfaceAlt"])
            && Equals(listBorder.Background, app.Resources["Surface"]) && Equals(listBorder.BorderBrush, app.Resources["Line"]),
            $"compact dropdown updates the open field and popup palette ({theme})");
        Check(Equals(hoverContent.Background, app.Resources["Hover"]) && Equals(selectedContent.Background, app.Resources["SurfaceAlt"]),
            $"compact dropdown updates hover and selection backgrounds ({theme})");
        Check(selectedBar.IsVisible && Equals(selectedBar.Background, app.Resources["Accent"])
            && selectedCheck.IsVisible && Equals(selectedCheck.Foreground, app.Resources["Accent"]) && !hoveredCheck.IsVisible,
            $"compact dropdown updates the selected row markers ({theme})");
    }
    picker.SelectedIndex = 1;
    Check(hoveredCheck.IsVisible && !selectedCheck.IsVisible && !selectedBar.IsVisible,
        "compact dropdown marks follow the selected item");
    picker.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
    Check(!picker.IsDropDownOpen && picker.SelectedIndex == 1, "Escape closes the dropdown and preserves selection");
    app.ApplyTheme("Harbor");
    dialog.Close();
}

static void CheckThemeMenu(MainWindow owner)
{
    var app = (App)Application.Current!;
    var themeKey = app.CurrentThemeKey;
    var menu = owner.FindControl<Menu>("CaptionMenu")!;
    var view = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "_Вид"));
    var themeMenu = owner.FindControl<MenuItem>("ThemeMenu")!;
    var themes = themeMenu.Items.OfType<MenuItem>().ToArray();
    Check(view.Items.OfType<MenuItem>().All(i => !Equals(i.Header, "Фильтры журнала…")) &&
        owner.FindControl<Button>("FilterButton") is { IsEffectivelyEnabled: true },
        "journal filters remain available on the toolbar and are absent from View");
    view.IsSubMenuOpen = true;
    Wait(() => themeMenu.IsEffectivelyVisible && themeMenu.Bounds.Width > 0);
    themeMenu.IsSubMenuOpen = true;
    ContentControl? Tick(MenuItem item) => item.GetVisualDescendants().OfType<ContentControl>()
        .SingleOrDefault(c => c.Name == "PART_ToggleIconPresenter");
    Wait(() => themes.All(item => item.IsEffectivelyVisible && item.Bounds.Width > 0));
    app.ApplyTheme("Harbor");
    var paper = themes.Single(item => Equals(item.Header, "Фарфор"));
    var navy = themes.Single(item => Equals(item.Header, "Ночная гавань (текущая)"));
    Wait(() => navy.BorderThickness.Left == 3 && navy.IsArrangeValid);
    Check(themes.Length == App.Themes.Length && themes.Zip(App.Themes).All(pair =>
        pair.First.Icon is ThemePreview { IsEffectivelyVisible: true } preview &&
        preview.TranslatePoint(default, pair.First) is { } start &&
        preview.TranslatePoint(preview.Bounds.BottomRight, pair.First) is { } end &&
        end - start == new Vector(36, 22) &&
        pair.First.GetVisualDescendants().OfType<TextBlock>().Any(label =>
            label.Text == pair.Second.Label && label.TranslatePoint(default, pair.First)?.X > end.X)),
        "each theme shows its window preview beside its short name");
    Check(themes.Single(item => item.Classes.Contains("current")) == navy && navy.FontWeight == FontWeight.SemiBold,
        "the active theme is highlighted when the palette changes with the menu open");
    Check(view.Items.OfType<MenuItem>().Concat(themes).All(item =>
        item.ToggleType == MenuItemToggleType.None && Tick(item) is not { IsVisible: true }),
        "the View menu and theme choices do not render checkmarks");
    void Choose(MenuItem item)
    {
        var level = TopLevel.GetTopLevel(item)!;
        Wait(() => level.IsArrangeValid && item.IsArrangeValid && item.IsEffectivelyEnabled &&
            level.InputHitTest(item.TranslatePoint(new Rect(item.Bounds.Size).Center, level)!.Value)
                is Visual hit && (hit == item || item.IsVisualAncestorOf(hit)));
        var point = item.TranslatePoint(new Rect(item.Bounds.Size).Center, level)!.Value;
        level.MouseMove(point);
        level.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        level.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        Wait(() => item.Classes.Contains("current") && item.IsArrangeValid);
        Check(view.IsSubMenuOpen && themeMenu.IsSubMenuOpen && item.IsEffectivelyVisible,
            $"the theme menu stays open after selecting {item.Header}");
    }
    Choose(paper);
    Check(app.CurrentThemeKey == "Paper" && Equals(paper.Header, "Фарфор (текущая)") &&
        Equals(navy.Header, "Ночная гавань") && themes.Single(item => item.Classes.Contains("current")) == paper,
        "the current theme label and highlight follow a theme selected from the menu");
    Choose(navy);
    Check(app.CurrentThemeKey == "Harbor" && themes.Single(item => item.Classes.Contains("current")) == navy,
        "a second theme can be applied without reopening the menu");
    owner.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    owner.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    Check(!themeMenu.IsSubMenuOpen && app.CurrentThemeKey == "Harbor",
        "Escape dismisses the theme submenu and keeps the last choice");
    view.IsSubMenuOpen = false;
    app.ApplyTheme(themeKey);
}

static void CheckShortcutRecording(MainWindow owner)
{
    var window = SettingsChecks.Open(owner, "SettingsShortcuts");
    var recorder = window.GetVisualDescendants().OfType<ShortcutRecorder>().First();
    window.Activate();
    Wait(() => recorder.IsKeyboardFocusWithin);
    var original = recorder.Gesture;
    recorder.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    var modifiers = Avalonia.Input.RawInputModifiers.Control | Avalonia.Input.RawInputModifiers.Shift;
    window.KeyPress(Avalonia.Input.Key.K, modifiers, Avalonia.Input.PhysicalKey.K, "k");
    window.KeyRelease(Avalonia.Input.Key.K, modifiers, Avalonia.Input.PhysicalKey.K, "k");
    var gesture = Avalonia.Input.KeyGesture.Parse(recorder.Gesture);
    Check(gesture.Key == Avalonia.Input.Key.K && gesture.KeyModifiers == (Avalonia.Input.KeyModifiers.Control | Avalonia.Input.KeyModifiers.Shift),
        "shortcut recorder captures the pressed chord");
    recorder.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    window.KeyPress(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null);
    Check(window.IsVisible && recorder.Content?.ToString() == recorder.Gesture, "Escape cancels recording and keeps the dialog open");
    window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "По умолчанию")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(recorder.Gesture == original, "shortcut recorder restores the default");
    window.Close(false);
}

static void CheckDevices(MainWindow owner, string profile)
{
    const string first = "192.168.1.15", second = "192.168.1.16";
    var session = Field<TraceSession>(owner, "session");
    var devices = owner.FindControl<Expander>("Devices")!;
    var choices = owner.FindControl<StackPanel>("DeviceChoices")!;
    var journal = owner.FindControl<DataGrid>("Journal")!;
    var counts = Field<Dictionary<string, int>>(owner, "hostCounts");
    var paths = Field<Dictionary<string, Dictionary<string, int>>>(owner, "pathCounts");
    var total = owner.FindControl<TextBlock>("AllHostsCount")!;
    CheckBox Choice(string id) => choices.Children.OfType<CheckBox>().Single(box => Equals(box.Tag, id));
    int Count() => journal.ItemsSource.Cast<Exchange>().Count();
    void Add(string? device, string path)
    {
        session.Import([new(new Packet { Url = "https://" + path, DeviceId = device },
            new Packet { Status = 200 }, DateTimeOffset.UtcNow, 1)]);
        Call(owner, "RefreshJournal");
    }

    Add(ClientOrigin.Local, "desktop.test/home");
    Add(null, "older.test/home");
    Wait(() => Count() == 2);
    Check(!devices.IsVisible, "local and unassigned traffic alone keep devices hidden");
    Add(first, "api.example.com/orders");
    Wait(() => devices.IsEffectivelyVisible && Count() == 3);
    Add(second, "api.example.com/history");
    Add(second, "cdn.example.com/image");
    Check(AutomationProperties.GetName(Choice(first)) == first &&
        AutomationProperties.GetName(Choice(ClientOrigin.Local)) == "Этот компьютер" &&
        Choice("").ContextMenu == null, "device names default to IP, with separate local and unknown traffic");
    foreach (var theme in new[] { "Paper", "Midnight", "Harbor" })
    {
        ((App)Application.Current!).ApplyTheme(theme);
        owner.UpdateLayout();
        Check(Choice(first).Bounds.Width > 0 && Choice(first).Focus(NavigationMethod.Tab) &&
            devices.GetVisualDescendants().OfType<ToggleButton>().Any(button =>
                AutomationProperties.GetName(button) == "Устройства"), $"device controls and focus in {theme}");
    }
    owner.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    owner.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    Wait(() => Count() == 1 && total.Text == "1");
    Check(journal.ItemsSource.Cast<Exchange>().Single().DeviceId == first &&
        counts.Count == 1 && counts["api.example.com"] == 1 && paths["api.example.com"].Keys.Single() == "/orders",
        "device selection filters rows, host counts and paths");
    Add(second, "other.test/new");
    Add(first, "api.example.com/details");
    Wait(() => Count() == 2 && total.Text == "2");
    Check(counts.Count == 1 && counts["api.example.com"] == 2, "live host increments respect the current device");

    void Rename(string text)
    {
        Choice(first).ContextMenu!.Items.OfType<MenuItem>().Single().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Wait(() => owner.OwnedWindows.Any(w => w.Title == "Переименовать устройство"));
        var dialog = owner.OwnedWindows.Single(w => w.Title == "Переименовать устройство");
        dialog.GetVisualDescendants().OfType<TextBox>().Single().Text = text;
        dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Сохранить"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(() => AutomationProperties.GetName(Choice(first)) == (text.Length == 0 ? first : text));
    }
    Rename("iPhone 15 Pro");
    using (var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(profile, "journal-ui.json"))))
        Check(json.RootElement.GetProperty("DeviceNames").GetProperty(first).GetString() == "iPhone 15 Pro" &&
            ToolTip.GetTip(Choice(first))?.ToString()?.Contains(first) == true && Choice(first).IsChecked == true,
            "rename is saved by IP and preserves selection and tooltip");
    Rename("");
    Call(owner, "AddJournalTab", null, new RoutedEventArgs());
    Choice(second).IsChecked = true;
    Choice(first).IsChecked = false;
    Wait(() => Count() == 3 && total.Text == "3");
    owner.FindControl<Button>("JournalTab")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => Count() == 2 && total.Text == "2");
    Check(Choice(first).IsChecked == true && Choice(second).IsChecked == false,
        "journal tabs keep independent device filters and counts");
    Choice(second).IsChecked = true;
    Wait(() => Count() == 5 && total.Text == "5");
    var rows = Field<Dictionary<string, Control>>(owner, "hostRows");
    ((CheckBox)rows["api.example.com"]).IsChecked = true;
    Wait(() => Count() == 3);
    Call(owner, "ClearHosts", null, new RoutedEventArgs());
    Wait(() => Count() == 5);
    Call(owner, "ClearJournalSourceSelection", null, new RoutedEventArgs());
    Wait(() => Count() == 7 && total.Text == "7");
    Choice(first).IsChecked = true;
    session.Remove(session.Snapshot().Where(row => row.DeviceId == first).Select(row => row.Id));
    Call(owner, "RefreshJournal");
    Wait(() => Count() == 5);
    Check(devices.IsVisible && choices.Children.Count == 3, "removing the selected phone clears its filter");
    Choice(second).IsChecked = true;
    session.Remove(session.Snapshot().Where(row => row.DeviceId == second).Select(row => row.Id));
    Call(owner, "RefreshJournal");
    Wait(() => Count() == 2 && !devices.IsVisible);
    Add(first, "api.example.com/orders");
    Choice(ClientOrigin.Local).IsChecked = true;
    Wait(() => Count() == 1);
    session.Clear();
    Call(owner, "RefreshJournal");
    Wait(() => !devices.IsVisible && Count() == 0);
    Add(second, "api.example.com/new");
    Wait(() => Count() == 1 && devices.IsVisible);
    Check(Choice(second).IsChecked == false, "clear removes hidden device filters before capture resumes");
    Call(owner, "ActivateWorkspace", "journal-2");
    Check(Choice(second).IsChecked == false, "clear resets the device selection in inactive tabs too");
}

static void CheckJournalFooter(MainWindow owner, string? screenshots)
{
    T Find<T>(string name) where T : Control => owner.FindControl<T>(name)!;
    var footer = Find<Border>("JournalFooter");
    var capture = Find<TextBlock>("CaptureState");
    var address = Find<Button>("Listener");
    var feedback = Find<TextBlock>("Feedback");
    var scroll = Find<CheckBox>("AutoScroll");
    var count = Find<TextBlock>("CountLabel");
    var size = Find<TextBlock>("SizeLabel");
    var buttons = Find<Panel>("ToolIndicators").Children.OfType<Button>().ToArray();
    var target = new SystemProxyTarget("test", "Прокси текущего пользователя");
    var app = (App)Application.Current!;
    app.ApplyTheme("Harbor");
    Field<DispatcherTimer>(owner, "journalSizeTimer").Stop();
    Wait(() => !Field<bool>(owner, "refreshingJournalSize"));
    // Use fixed readings without starting capture or changing the system proxy.
    const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
    typeof(MainWindow).GetField("footerCount", flags)!.SetValue(owner, "116 из 418");
    typeof(MainWindow).GetField("footerSize", flags)!.SetValue(owner, (34_510_000L, 150));
    Call(owner, "DisplayFooterStatistics");
    capture.Text = "Прокси активен · Windows + localhost";
    address.Content = "192.168.1.224:9090";
    Find<Avalonia.Controls.Shapes.Ellipse>("CaptureLight").Fill = (IBrush)app.Resources["Live"]!;
    buttons.Single(b => b.Classes.Contains("pauseIndicator")).Content = "Ⅱ На паузе · 2";
    string[] labels = ["Хосты ✓", "Хосты ✕", "Брейкпоинты", "Подмены", "Задержка", "Скрипты", "Без кэша", "Ⅱ На паузе · 2"];
    Check(buttons.Select(button => button.Content).SequenceEqual(labels), "the pause queue follows all rule and host indicators");

    Rect Bounds(Control control) => new(control.TranslatePoint(default, footer)!.Value, control.Bounds.Size);
    bool Fits(Control control) => control.IsEffectivelyVisible && Bounds(control) is { Width: > 0, X: >= 0, Y: >= 0 } rect &&
        rect.Right <= footer.Bounds.Width && rect.Bottom <= footer.Bounds.Height;
    bool InOrder(params Control[] row) => row.All(Fits) && row.Zip(row.Skip(1)).All(pair =>
        Bounds(pair.First).Right <= Bounds(pair.Second).Left &&
        Math.Abs(Bounds(pair.First).Center.Y - Bounds(pair.Second).Center.Y) <= 1);

    foreach (var (width, active, cache, compact) in new[]
    {
        (830, false, false, true), (1360, false, false, false),
        (830, true, true, true), (1360, true, true, true),
        (1360, true, false, false), (1430, true, true, false)
    })
    {
        owner.Width = width;
        foreach (var button in buttons) button.IsVisible = active && (cache || button.Content is not "Без кэша");
        Wait(() => footer.Bounds.Width == width && buttons.Where(b => b.IsVisible).All(b => b.Bounds.Width > 0));
        owner.UpdateLayout();
        Call(owner, "ShowProxyStatus", target);
        using var frame = owner.CaptureRenderedFrame();
        string name = $"footer-{width}-{(active ? "on" : "off")}" + (cache ? "-cache" : "");
        if (screenshots != null)
        {
            Directory.CreateDirectory(screenshots);
            using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(PixelSize.FromSize(footer.Bounds.Size, 1));
            image.Render(footer);
            image.Save(Path.Combine(screenshots, name + ".png"));
        }
        var tools = buttons.Where(b => b.IsEffectivelyVisible).ToArray();
        Check(footer.Bounds.Height == (compact ? 60 : 32) && Find<Border>("FooterDivider").IsVisible == compact &&
            feedback.Text == (compact ? target.Name : active ? "" : $"Системный прокси подключён · {target.Name}") &&
            tools.Length == (cache ? labels.Length : active ? labels.Length - 1 : 0) && count.Text == (compact ? "116 из 418" : "Показано 116 из 418") &&
            size.Text == (compact ? "34,51 / 150 МБ" : "34,51 МБ / 150 МБ"), $"{name} height, labels and divider");
        Check(compact ? InOrder(capture, address, scroll, count, size) && InOrder([feedback, .. tools]) &&
                Bounds(feedback).Top > Bounds(scroll).Bottom :
            InOrder([capture, address, scroll, .. tools, count, size]), $"{name} has the expected row order without clipping");
    }
    owner.Width = 1140;
    Wait(() => footer.Bounds.Width == 1140 && Find<Border>("FooterDivider").IsVisible);
    foreach (var button in buttons) button.IsVisible = button.Name is "IncludeHostsIndicator" or "ExcludeHostsIndicator";
    Wait(() => !Find<Border>("FooterDivider").IsVisible);
    Call(owner, "ShowProxyStatus", target);
    Check(feedback.Text == target.Name, "fewer tools make room for a single row and the short proxy status");
    feedback.Text = "Журнал сохранён";
    Call(owner, "ShowProxyStatus", target);
    Check(feedback.Text == "Журнал сохранён", "proxy status preserves other feedback");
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
    var app = (App)Application.Current!;
    app.ApplyTheme("Harbor");
    Border? FocusUnderline() => owner.GetVisualDescendants().OfType<Border>()
        .SingleOrDefault(border => border.Name == "KeyboardFocusUnderline");
    var hostRows = Field<Dictionary<string, Control>>(owner, "hostRows");
    var root = (Grid)hostRows["a.test"];
    var choice = root.Children.OfType<CheckBox>().Single();
    var expand = root.Children.OfType<Button>().Single(b => b.Classes.Contains("sourceAction"));
    Wait(() => choice.GetVisualDescendants().OfType<Border>().Any(b => b.Name == "SourceIndicator"));
    var title = ((Grid)choice.Content!).Children.OfType<TextBlock>().Single();
    var marker = choice.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "SourceIndicator");
    var checkMark = choice.GetVisualDescendants().OfType<IconGlyph>().Single(icon => icon.Name == "SourceCheck");
    Check(title.Text == "a.test" && expand.Content is IconGlyph { Kind: "ChevronDown" },
        "pinned host has a checkbox, caption and disclosure chevron");
    foreach (var theme in new[] { "Studio", "Harbor", "Paper", "Signal", "Midnight" })
    {
        app.ApplyTheme(theme);
        Wait(() => marker.Bounds.Size == new Size(14, 14) && !checkMark.IsVisible &&
            Equals(title.Foreground, app.Resources["SideInk"]));
        Check(choice.Focus(NavigationMethod.Tab), $"host indicator accepts keyboard focus in {theme}");
        owner.UpdateLayout();
        Check(FocusUnderline() is { Bounds.Height: 3 } underline && Equals(underline.Background, app.Resources["Focus"]),
            $"host keyboard focus uses the theme underline in {theme}");
        owner.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        owner.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Wait(() => choice.IsChecked == true && Equals(marker.Background, app.Resources["Accent"]) && checkMark.IsVisible);
        Check(Equals(title.Foreground, app.Resources["SideInk"]) && !choice.GetVisualDescendants().OfType<Border>()
            .Single(border => border.Name == "SourceMinus").IsVisible, $"selected host has a checkmark in {theme}");
        choice.IsChecked = false;
        Dispatcher.UIThread.RunJobs();
    }
    expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    var panels = Field<Dictionary<string, StackPanel>>(owner, "pathPanels");
    var original = panels["a.test"].Children.Single();
    var applications = owner.FindControl<Expander>("Applications")!;
    var sourcesHeader = applications.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()
        .Single(button => button.Classes.Contains("sourceSection"));
    var applicationChoice = owner.FindControl<StackPanel>("ApplicationChoices")!.Children.OfType<CheckBox>().Single();
    foreach (var control in new[] { original, sourcesHeader, applicationChoice, owner.FindControl<Button>("AllHostsButton")! })
    {
        Check(control.Focus(NavigationMethod.Tab) && FocusUnderline() != null,
            $"{AutomationProperties.GetName(control) ?? control.Name} uses the shared keyboard focus underline");
    }
    var filters = owner.FindControl<Button>("FilterButton")!;
    Check(filters.Focus(NavigationMethod.Tab) && owner.GetVisualDescendants().OfType<Border>()
        .Any(border => border.Name == "CommandFocusRing" && Equals(border.BorderBrush, app.Resources["Focus"])),
        "toolbar commands show the theme focus ring on keyboard navigation");
    Add("b.test", "/one");
    Add("b.test", "/two");
    Add("a.test", "/first");
    Check(ReferenceEquals(original, panels["a.test"].Children.Single()), "unrelated traffic and duplicate paths preserve the expanded tree");
    Add("a.test", "/second");
    Check(panels["a.test"].Children.Count == 2, "new path in open host appears");
    session.Remove(session.Snapshot().Single(x => x.Path == "/second").Id);
    Call(owner, "RefreshJournal");
    Check(panels["a.test"].Children.Count == 1, "last removed path disappears");

    Call(owner, "TogglePinnedHost", "0-pinned.test");
    Add("0-journal.test", "/one");
    var hostChoices = owner.FindControl<StackPanel>("HostChoices")!;
    var groups = new[] { "Закреплённые", "В журнале" };
    var testHosts = new[] { "0-pinned.test", "a.test", "0-journal.test", "b.test" };
    string[] VisibleOrder() => hostChoices.Children.Select(control => control is TextBlock label ? label.Text :
        hostRows.FirstOrDefault(pair => ReferenceEquals(pair.Value, control)).Key ??
        control.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("sourceGroup")).Text)
        .OfType<string>().Where(name => groups.Contains(name) || testHosts.Contains(name) || name == "Выбранные").ToArray();
    string[] normalOrder = ["Закреплённые", "0-pinned.test", "a.test", "В журнале", "0-journal.test", "b.test"];
    string[] selectedOrder = ["Закреплённые", "a.test", "0-pinned.test", "В журнале", "b.test", "0-journal.test"];
    Check(VisibleOrder().SequenceEqual(normalOrder), "unselected hosts are alphabetical within their sections");
    var pinnedChoice = hostRows["a.test"].GetVisualDescendants().OfType<CheckBox>()
        .Single(box => AutomationProperties.GetName(box) == "a.test");
    var journalChoice = (CheckBox)hostRows["b.test"];
    owner.UpdateLayout();
    var sidebar = owner.FindControl<Grid>("HostSidebar")!;
    double CaptionX(Control row, string caption) => row.GetVisualDescendants().OfType<TextBlock>()
        .Single(t => t.Text == caption).TranslatePoint(default, sidebar)!.Value.X;
    Check(CaptionX(hostChoices, "Закреплённые") == 44 && CaptionX(hostChoices, "В журнале") == 30 &&
        CaptionX(pinnedChoice, "a.test") == 84 && CaptionX(journalChoice, "b.test") == 84 &&
        CaptionX(panels["a.test"], "/first") == 104, "host groups align host names and indent paths by one level");
    var appChoices = owner.FindControl<StackPanel>("ApplicationChoices")!;
    var source = appChoices.Children.OfType<CheckBox>().Single();
    Check(CaptionX(appChoices, "В журнале") == 30 && CaptionX(source, AutomationProperties.GetName(source)!) == 64,
        "application rows keep a smaller indent than host names");
    var hostPoint = journalChoice.TranslatePoint(new Rect(journalChoice.Bounds.Size).Center, owner)!.Value;
    owner.MouseDown(hostPoint, MouseButton.Left, RawInputModifiers.None);
    owner.MouseUp(hostPoint, MouseButton.Left, RawInputModifiers.None);
    Wait(() => VisibleOrder().TakeLast(2).SequenceEqual(["b.test", "0-journal.test"]));
    Check(journalChoice.IsFocused && !journalChoice.Classes.Contains(":focus-visible") && FocusUnderline() == null,
        "moving a host selected by mouse preserves pointer focus");
    pinnedChoice.IsChecked = true;
    Wait(() => VisibleOrder().SequenceEqual(selectedOrder));
    Check(panels.ContainsKey("a.test") && ReferenceEquals(hostRows["b.test"], journalChoice),
        "selected hosts move to the top of their own sections without collapsing their paths");
    pinnedChoice.IsChecked = false;
    journalChoice.IsChecked = false;
    Wait(() => VisibleOrder().SequenceEqual(normalOrder));
    ((CheckBox)panels["a.test"].Children.Single()).IsChecked = true;
    Wait(() => VisibleOrder().Take(3).SequenceEqual(["Закреплённые", "a.test", "0-pinned.test"]));
    Check(!VisibleOrder().Contains("Выбранные"), "selecting a path moves its host up within the pinned section");
    Call(owner, "ClearHosts", null, new RoutedEventArgs());
    Wait(() => VisibleOrder().SequenceEqual(normalOrder));

    var counts = Field<Dictionary<string, Border>>(owner, "hostBadges");
    var totalCount = owner.FindControl<TextBlock>("AllHostsCount")!;
    var countMenu = owner.FindControl<MenuItem>("HostCountsMenu")!;
    Check(Equals(countMenu.Header, "Скрыть счётчики запросов по хостам") && countMenu.ToggleType == MenuItemToggleType.None &&
        countMenu.Icon is IconGlyph { Kind: "Eye" } && totalCount.IsVisible && counts.Values.All(badge => badge.IsVisible),
        "host counts are visible by default");

    void ToggleCountsFromContextMenu(Control source, ContextMenu menu, bool visible)
    {
        owner.UpdateLayout();
        var point = source.TranslatePoint(new Rect(source.Bounds.Size).Center, owner)!.Value;
        owner.MouseMove(point);
        Wait(() => source.IsPointerOver);
        owner.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
        owner.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
        Wait(() => menu.IsOpen);
        var option = menu.ItemsView.OfType<MenuItem>().Single(item => Equals(item.Header, countMenu.Header));
        Check(option.ToggleType == MenuItemToggleType.None && option.Icon is IconGlyph icon &&
            icon.Kind == (visible ? "Eye" : "EyeOff"),
            "the host context menu reflects the current counter setting");
        option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
    }

    ToggleCountsFromContextMenu(owner.FindControl<Button>("AllHostsButton")!, sidebar.ContextMenu!, true);
    Add("c.test", "/one");
    Check(Equals(countMenu.Header, "Показать счётчики запросов по хостам") && countMenu.Icon is IconGlyph { Kind: "EyeOff" } &&
        !totalCount.IsVisible && counts.Values.All(badge => !badge.IsVisible),
        "the sidebar context menu hides total and per-host counters and updates the View menu");
    using (var config = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Field<string>(owner, "directory"), "journal-ui.json"))))
        Check(!config.RootElement.GetProperty("ShowHostCounts").GetBoolean(), "hidden host counters are saved");
    var hostRow = hostRows["b.test"];
    var hostMenu = hostRow.ContextMenu!;
    ToggleCountsFromContextMenu(hostRow, hostMenu, false);
    Check(hostMenu.ItemsView.OfType<MenuItem>().Any(item => Equals(item.Header, "Закрепить хост")),
        "the host row context menu keeps its host commands");
    Check(countMenu.Icon is IconGlyph { Kind: "Eye" } && totalCount.IsVisible &&
        counts["c.test"] is { IsVisible: true, Child: TextBlock { Text: "1" } },
        "the host row context menu restores current counts and updates the View menu");

    Add("a.test", "/projects/inco");
    Add("a.test", "/projects2");
    CheckBox Host() => hostRows["a.test"].GetVisualDescendants().OfType<CheckBox>()
        .Single(box => AutomationProperties.GetName(box) == "a.test");
    CheckBox PathChoice(string name) => panels["a.test"].GetVisualDescendants().OfType<CheckBox>()
        .Single(box => AutomationProperties.GetName(box) == name);
    static void ToggleBranch(CheckBox box) => ((Grid)box.Parent!).Children.OfType<Button>()
        .Single(button => button.Classes.Contains("sourceAction")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static bool HasMinus(CheckBox box) => box.IsChecked == null && box.GetVisualDescendants().OfType<Border>()
        .Any(b => b.Name == "SourceMinus" && b.IsVisible);
    var journal = owner.FindControl<DataGrid>("Journal")!;
    bool OnlyInco() => journal.ItemsSource.OfType<Exchange>().Select(row => row.Path).SequenceEqual(["/projects/inco"]);
    ToggleBranch(PathChoice("/projects"));
    PathChoice("/inco").IsChecked = true;
    Wait(() => OnlyInco() && HasMinus(Host()) && HasMinus(PathChoice("/projects")));
    Check(PathChoice("/projects2").IsChecked == false && PathChoice("/inco").IsChecked == true,
        "only ancestors of the checked path show a minus");
    ToggleBranch(PathChoice("/projects"));
    Wait(() => HasMinus(PathChoice("/projects")));
    ToggleBranch(Host());
    Wait(() => !panels.ContainsKey("a.test") && HasMinus(Host()));
    Check(OnlyInco(), "collapsing the path and its host preserves the active filter");
    var search = owner.FindControl<TextBox>("HostSearch")!;
    var clearSearch = owner.FindControl<Button>("ClearHostSearchButton")!;
    search.Text = "b.test";
    Wait(() => clearSearch.IsVisible && !hostRows.ContainsKey("a.test"));
    clearSearch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => !clearSearch.IsVisible && hostRows.ContainsKey("a.test") && HasMinus(Host()));
    Check(string.IsNullOrEmpty(search.Text) && OnlyInco(), "clearing the host search preserves the path filter");
    void ToggleHostWithKeyboard()
    {
        Check(Host().Focus(NavigationMethod.Tab), "host with a nested selection accepts keyboard focus");
        owner.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        owner.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    }
    ToggleHostWithKeyboard();
    Wait(() => Host().IsChecked == true && journal.ItemsSource.OfType<Exchange>().Any(row => row.Path == "/projects2"));
    ToggleHostWithKeyboard();
    Wait(() => HasMinus(Host()) && OnlyInco());
    ToggleBranch(Host());
    Wait(() => HasMinus(PathChoice("/projects")));
    Check(OnlyInco(), "unchecking the entire host restores the nested path selection");
    Call(owner, "ClearHosts", null, new RoutedEventArgs());
    Wait(() => Host().IsChecked == false && PathChoice("/projects").IsChecked == false);
    session.Remove(session.Snapshot().Where(row => row.Path is "/projects/inco" or "/projects2").Select(row => row.Id));
    Call(owner, "RefreshJournal");

    var include = owner.FindControl<Button>("IncludeHostsIndicator")!;
    var exclude = owner.FindControl<Button>("ExcludeHostsIndicator")!;
    Check(!include.IsVisible && !exclude.IsVisible, "empty host lists have no footer indicators");
    Call(owner, "MarkJournalHost", "a.test", true);
    Check(include.IsVisible && !exclude.IsVisible, "adding an allowed host shows its indicator");
    Call(owner, "MarkJournalHost", "b.test", false);
    Check(include.IsVisible && Equals(include.Content, "Хосты ✓") && exclude.IsVisible && Equals(exclude.Content, "Хосты ✕"),
        "both host list indicators show distinct labels");
    double previousWidth = owner.Width;
    owner.Width = owner.MinWidth;
    Wait(() => owner.Bounds.Width == owner.MinWidth && exclude.Bounds.Width > 0);
    Check(exclude.TranslatePoint(new Point(exclude.Bounds.Width, 0), owner)!.Value.X <= owner.ClientSize.Width,
        "both host lists fit in the narrow journal footer");
    owner.Width = previousWidth;
    exclude.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    var settings = owner.OwnedWindows.Single(w => w.Title == "Настройки");
    Wait(() => settings.GetVisualDescendants().OfType<TextBox>().Any(box => box.IsEffectivelyVisible && box.Text == "b.test"));
    settings.Close();
    Wait(() => !settings.IsVisible);
    Call(owner, "MarkJournalHost", "a.test", false);
    Check(!include.IsVisible && exclude.IsVisible, "moving the last allowed host hides only its indicator");
    Call(owner, "MarkJournalHost", "a.test", false);
    Call(owner, "MarkJournalHost", "b.test", false);
    Check(!include.IsVisible && !exclude.IsVisible, "removing the last excluded host clears the footer");
}

static void CheckImportedFileSources(MainWindow owner)
{
    const string fileName = "Сценарий.har";
    var session = Field<TraceSession>(owner, "session");
    using var file = new MemoryStream("""{"log":{"entries":[{"request":{"method":"GET","url":"https://import.test/from-file"},"response":{"status":200}}]}}"""u8.ToArray());
    session.Import(JournalImport.ReadHar(file), fileName);
    session.Import([new(new Packet { Url = "https://import.test/from-app", ClientApplication = fileName },
        new Packet { Status = 200 }, DateTimeOffset.Now, 0)]);
    Call(owner, "RefreshJournal");

    var choices = owner.FindControl<StackPanel>("ApplicationChoices")!;
    CheckBox FileChoice() => choices.Children.OfType<CheckBox>().Single(box =>
        AutomationProperties.GetName(box) == fileName && box.Content is Grid row &&
        row.Children.OfType<IconGlyph>().Any(icon => icon.Kind == "File"));
    foreach (string theme in new[] { "Paper", "Midnight" })
    {
        var app = (App)Application.Current!;
        app.ApplyTheme(theme);
        var row = (Grid)FileChoice().Content!;
        var icon = row.Children.OfType<IconGlyph>().Single();
        var name = row.Children.OfType<TextBlock>().Single(text => !text.Classes.Contains("sourceCount"));
        Wait(() => Equals(icon.Foreground, app.Resources["SideInk"]) && icon.Bounds.Width > 0);
        Check(icon.Kind == "File" && name.Text == fileName && icon.Bounds.Right < name.Bounds.Left,
            $"the import source shows a themed file icon before the complete filename in {theme}");
    }
    var journal = owner.FindControl<DataGrid>("Journal")!;
    var applications = owner.FindControl<Expander>("Applications")!;
    var badge = owner.FindControl<Border>("SelectedApplicationsBadge")!;
    var count = owner.FindControl<TextBlock>("SelectedApplicationsCount")!;
    CheckBox AppChoice() => choices.Children.OfType<CheckBox>().Single(box =>
        AutomationProperties.GetName(box) == fileName && box.Classes.Contains("withSymbol"));
    FileChoice().IsChecked = true;
    Wait(() => journal.ItemsSource.OfType<Exchange>().Select(row => row.Path).SequenceEqual(["/from-file"]));
    AppChoice().IsChecked = true;
    Wait(() => count.Text == "2" && journal.ItemsSource.OfType<Exchange>().Count() == 2);
    AppChoice().IsChecked = false;
    applications.IsExpanded = false;
    Wait(() => badge.IsEffectivelyVisible && count.Text == "1");
    Call(owner, "ClearHosts", null, new RoutedEventArgs());
    Check(badge.IsEffectivelyVisible && count.Text == "1" && FileChoice().IsChecked == true,
        "the collapsed applications section keeps its selection count when host filters are cleared");
    applications.IsExpanded = true;
    FileChoice().IsChecked = false;
    Wait(() => !badge.IsVisible);
    session.Remove(session.Snapshot().Where(row => row.Host == "import.test").Select(row => row.Id));
    Call(owner, "RefreshJournal");
    Dispatcher.UIThread.RunJobs();
}

static void CheckApplicationIcons(MainWindow owner)
{
    string[] brands = ["brave", "browser", "chrome", "chromium", "firefox", "msedge", "opera", "Safari", "Tor Browser", "vivaldi", "TraceDesk"];
    var session = Field<TraceSession>(owner, "session");
    session.Import(brands.Concat(["svchost.exe", "dotnet", "ChatGPT"]).Select(name => new JournalImport.Entry(
        new Packet { Url = "https://icons.test/", ClientApplication = name }, new Packet { Status = 200 }, DateTimeOffset.UtcNow, 1)));
    Call(owner, "RefreshJournal");
    var choices = owner.FindControl<StackPanel>("ApplicationChoices")!;
    CheckBox Choice(string name) => choices.Children.OfType<CheckBox>().Single(box => AutomationProperties.GetName(box) == name);
    Image? Logo(string name) => Choice(name).GetVisualDescendants().OfType<Image>().SingleOrDefault(i => i.IsEffectivelyVisible);
    bool HasGlyph(string name, string kind) => Choice(name).GetVisualDescendants().OfType<IconGlyph>()
        .Any(icon => icon.IsEffectivelyVisible && icon.Kind == kind);

    owner.UpdateLayout();
    Check(brands.All(name => Logo(name) is { Source: not null, Bounds.Width: 16, Bounds.Height: 16 }) &&
        brands.Select(name => Logo(name)!.Source).Distinct().Count() == brands.Length,
        "ten browsers and TraceDesk each display their own logo in the source column");
    Check(HasGlyph("svchost.exe", "SystemProcess") && HasGlyph("dotnet", "Applications") && HasGlyph("ChatGPT", "Applications"),
        "system processes have a gear and other applications keep the default icon");
    var chrome = Logo("chrome")!.Source;
    Check(SourceIcons.ForApplication(new(@"C:\Apps\CHROME.EXE")) is Image alias && ReferenceEquals(alias.Source, chrome) &&
        SourceIcons.ForApplication(new("chrome.har", IsFile: true)) == null &&
        SourceIcons.ForApplication(new("chrome.helper")) is IconGlyph { Kind: "Applications" },
        "process matching handles executable paths without mistaking files or unrelated applications for a browser");

    Choice("chrome").IsChecked = true;
    Wait(() => HasGlyph("chrome", "Check") && Logo("chrome") == null);
    Choice("chrome").IsChecked = false;
    Wait(() => ReferenceEquals(Logo("chrome")?.Source, chrome));
    Check(!HasGlyph("chrome", "Check"), "clearing an application filter restores its logo in place of the checkmark");
    session.Remove(session.Snapshot().Where(row => row.Host == "icons.test").Select(row => row.Id));
    Call(owner, "RefreshJournal");
    Dispatcher.UIThread.RunJobs();
}

static void CheckRequestEditor(MainWindow owner, bool replay)
{
    const string prefix = "https://api.example.test/items?dateFrom=2026-12-15&currencyName=";
    const string suffix = "&mode=2";
    const string original = prefix + "RUR" + suffix;
    var source = replay ? new Exchange { Id = 42, Request = new() { Url = original } } : null;
    Call(owner, "OpenRequestEditor", source);
    var page = Field<Control>(owner, "activeWorkspace");
    Wait(() => page.GetVisualDescendants().OfType<TabControl>().Any());
    var url = page.GetVisualDescendants().OfType<TextBox>().Single(box => AutomationProperties.GetName(box) == "Полный URL");
    if (!replay) url.Text = original;
    var tabs = page.GetVisualDescendants().OfType<TabControl>().Single();
    tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(tab => Equals(tab.Header, "Параметры URL"));
    Wait(() => page.GetVisualDescendants().OfType<DataGridRow>().Count(row => row.IsEffectivelyVisible) == 3);
    var parameters = page.GetVisualDescendants().OfType<HeaderEditor>().Single();
    var table = page.GetVisualDescendants().OfType<DataGrid>().Single();
    table.SelectedIndex = 1;
    table.CurrentColumn = table.Columns[1];
    table.Focus();
    Check(table.BeginEdit(), "start editing an existing URL parameter");
    Wait(() => table.GetVisualDescendants().OfType<TextBox>().Any(box => box.IsFocused));
    var cell = table.GetVisualDescendants().OfType<TextBox>().Single();
    cell.CaretIndex = cell.SelectionStart = cell.SelectionEnd = 3;
    void CheckEdit(string value)
    {
        Dispatcher.UIThread.RunJobs();
        Check(cell.IsFocused && cell.Text == value && cell.CaretIndex == value.Length,
            $"editing currencyName keeps focus and caret at '{value}'");
        Check(url.Text == prefix + value + suffix, "the full URL reflects the active cell");
    }
    foreach (string value in new[] { "RU", "R", "" })
    {
        owner.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        owner.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        CheckEdit(value);
    }
    foreach (string value in new[] { "U", "US", "USD" })
    {
        owner.KeyTextInput(value[^1..]);
        CheckEdit(value);
    }
    owner.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
    owner.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
    Dispatcher.UIThread.RunJobs();
    Check(!cell.IsFocused && parameters.Values()[1] == new Header("currencyName", "USD") && url.Text == prefix + "USD" + suffix,
        "Tab commits the new parameter value");
    url.Focus();
    url.Text = prefix + "EUR" + suffix;
    Dispatcher.UIThread.RunJobs();
    Check(parameters.Values()[1] == new Header("currencyName", "EUR"),
        "editing the full URL refreshes the parameter table");
    Call(owner, "CloseWorkspace", page);
}

static void CheckJournalReplay(MainWindow owner)
{
    var session = Field<TraceSession>(owner, "session");
    var journal = owner.FindControl<DataGrid>("Journal")!;
    Header[] credentials = [new("Authorization", "Bearer fixture"), new("Cookie", "sid=fixture"), new("cookie", "lang=ru")];
    var original = new Packet { Url = TraceSession.SampleUrl + "?replay=original", Headers = [.. credentials] };
    session.Start(0);
    try
    {
        var capture = session.SendAsync(original);
        Wait(() => capture.IsCompleted);
        var source = capture.GetAwaiter().GetResult();
        Call(owner, "RefreshJournal");
        var method = journal.Columns.Single(column => Equals(column.Header, "Метод"));
        Wait(() => method.GetCellContent(source)?.Bounds.Width > 0);
        var cell = method.GetCellContent(source)!;
        var point = cell.TranslatePoint(new Rect(cell.Bounds.Size).Center, owner)!.Value;
        owner.MouseMove(point);
        owner.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
        owner.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
        var menu = journal.ContextMenu!;
        Wait(() => menu.IsOpen);
        var repeat = menu.ItemsView.OfType<MenuItem>().Single(item => Equals(item.Header, "Повторить запрос"));
        var edit = menu.ItemsView.OfType<MenuItem>().Single(item => Equals(item.Header, "Изменить и повторить…"));
        Check(repeat.IsEnabled && repeat.ItemsView.Count == 0 && repeat.ToggleType == MenuItemToggleType.None,
            "repeat is a direct journal action");
        repeat.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        Wait(() => journal.SelectedItem is Exchange row && row.ParentId == source.Id);
        Check(((Exchange)journal.SelectedItem!).Request.Headers.SequenceEqual(credentials),
            "one click replays Authorization and all cookies");

        List<Header> SendEdited(long parentId, string query)
        {
            var page = Field<Control>(owner, "activeWorkspace");
            Wait(() => page.GetVisualDescendants().OfType<TabControl>().Any());
            Check(!page.GetVisualDescendants().OfType<CheckBox>().Any(box => box.Content is string text && text.Contains("Authorization")),
                "edit and replay needs no credential checkbox");
            var url = page.GetVisualDescendants().OfType<TextBox>().Single(box => AutomationProperties.GetName(box) == "Полный URL");
            url.Text = TraceSession.SampleUrl + "?replay=" + query;
            var send = page.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Отправить"));
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => send.IsEnabled);
            var edited = session.Snapshot().Single(row => row.ParentId == parentId && row.Request.Url == url.Text);
            Call(owner, "CloseWorkspace", page);
            return edited.Request.Headers;
        }

        edit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(SendEdited(source.Id, "edited").SequenceEqual(credentials), "editing the URL query keeps Authorization and all cookies");

        var other = new Exchange { Id = 42, Request = new() { Url = "http://other.test/items", Headers = [.. credentials] } };
        Call(owner, "OpenRequestEditor", other);
        Check(!SendEdited(other.Id, "changed-host").Any(h => CaptureTools.IsCredential(h.Name)),
            "editing the host does not forward the original credentials");
    }
    finally
    {
        var stop = session.StopAsync();
        Wait(() => stop.IsCompleted);
        stop.GetAwaiter().GetResult();
        session.Remove(session.Snapshot().Where(row => row.Request.Url.StartsWith(TraceSession.SampleUrl + "?replay=")).Select(row => row.Id));
        Call(owner, "RefreshJournal");
    }
}

static void CheckTrafficWorkspaces(MainWindow owner)
{
    ((App)Application.Current!).ApplyTheme("Violet");
    var session = Field<TraceSession>(owner, "session");
    var journal = owner.FindControl<DataGrid>("Journal")!;
    var search = owner.FindControl<TextBox>("UrlSearch")!;
    var now = DateTimeOffset.UtcNow;
    JournalImport.Entry Entry(string path, int status, int duration) => new(
        new Packet { Url = "https://demo.test/" + path, Headers = [new("X-Source", "journal")] },
        new Packet { Status = status, Text = """{"available":true}""", Headers = [new("Content-Type","application/json")] }, now, duration);
    session.Import([Entry("one", 200, 1), Entry("two", 503, 60), Entry("three", 404, 15)]);
    Call(owner, "RefreshJournal");
    Wait(() => journal.ItemsSource.Cast<Exchange>().Count() == 3);
    search.Text = "one";
    Wait(() => journal.ItemsSource.Cast<Exchange>().Count() == 1);
    var first = journal.ItemsSource.Cast<Exchange>().Single();
    journal.SelectedItem = first;
    var view = owner.FindControl<Menu>("CaptionMenu")!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "_Вид"));
    var addTab = view.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Добавить вкладку журнала"));
    addTab.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    Wait(() => Equals(journal.SelectedItem, first) && search.Text == "one");
    Check(view.Items.OfType<MenuItem>().All(item => item.Header is not string label || !label.StartsWith("Переименовать вкладку")),
        "the View menu omits the journal tab rename command");
    void Rename(string title, Button tab)
    {
        owner.UpdateLayout();
        var point = tab.TranslatePoint(new Rect(tab.Bounds.Size).Center, owner)!.Value;
        owner.MouseMove(point);
        Wait(() => tab.IsPointerOver);
        for (int click = 0; click < 2; click++)
        {
            owner.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            owner.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        }
        Wait(() => owner.OwnedWindows.Any(window => window.Title == "Переименовать вкладку журнала"));
        var rename = owner.OwnedWindows.Single(window => window.Title == "Переименовать вкладку журнала");
        rename.GetVisualDescendants().OfType<TextBox>().Single().Text = title;
        rename.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Переименовать"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(() => !owner.OwnedWindows.Contains(rename));
    }
    var header = owner.FindControl<StackPanel>("WorkspaceTabItems")!;
    var secondary = header.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Журнал 2");
    var secondaryHeader = header.Children.OfType<Border>().Single(tab => tab.IsVisualAncestorOf(secondary));
    var accent = Application.Current!.Resources["Accent"];
    Check(secondaryHeader.BorderThickness == new Thickness(0, 0, 0, 2) && Equals(secondaryHeader.BorderBrush, accent),
        "the selected secondary journal tab uses the accent underline");
    Rename("Телефон", secondary);
    Check(AutomationProperties.GetName(secondary) == "Телефон", "double-click renames an added journal tab");
    search.Text = "two";
    Wait(() => journal.ItemsSource.Cast<Exchange>().SingleOrDefault()?.Path == "/two");
    var second = journal.ItemsSource.Cast<Exchange>().Single();
    journal.SelectedItem = second;
    Field<HashSet<string>>(owner, "hosts").Add("demo.test");
    Call(owner, "ApplyFilters", false);
    Call(owner, "OpenTrafficSummary", null, new RoutedEventArgs());
    var panel = owner.FindControl<Panel>("ToolWorkspaces")!;
    Wait(() => panel.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.Contains("5xx 1") == true));
    var summaryCategory = panel.GetVisualDescendants().OfType<ComboBox>()
        .Single(box => AutomationProperties.GetName(box) == "Категория сводки");
    Check(Equals(summaryCategory.SelectedItem, "Методы API"), "a secondary journal opens its summary on API methods");
    summaryCategory.SelectedItem = "Долгие запросы";
    Wait(() => panel.GetVisualDescendants().OfType<ListBox>().Any(box => box.Items.OfType<Exchange>().Contains(second)));
    var scope = panel.GetVisualDescendants().OfType<Expander>().Single();
    Check(((TextBlock)scope.Header!).Text!.Contains("two") &&
        panel.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.StartsWith("Телефон") == true),
        "summary identifies named tab and search");
    scope.IsExpanded = true;
    Wait(() => scope.GetVisualDescendants().OfType<SelectableTextBlock>().Any(label =>
        label.Text?.Contains("Поиск: «two»") == true && label.Text.Contains("Хосты: demo.test")));
    panel.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Скопировать Markdown"))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    var markdown = owner.Clipboard!.TryGetTextAsync();
    Wait(() => markdown.IsCompleted);
    Check(markdown.Result is { } exported && exported.Contains("Телефон") && exported.Contains("Поиск: «two»") &&
        exported.Contains("Хосты: demo.test"), "copied Markdown includes the two active restrictions and named tab");
    var list = panel.GetVisualDescendants().OfType<ListBox>().Single();
    list.SelectedIndex = 0;
    panel.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Перейти к записи"))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(search.Text == "two" && Equals(journal.SelectedItem, second), "summary opens original journal tab and row");
    var primary = owner.FindControl<Button>("JournalTab")!;
    primary.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => search.Text == "one" && Equals(journal.SelectedItem, first));
    var primaryHeader = owner.FindControl<Border>("JournalTabHeader")!;
    Check(primaryHeader.BorderThickness == new Thickness(0, 0, 0, 2) && Equals(primaryHeader.BorderBrush, accent) &&
        !Equals(secondaryHeader.BorderBrush, accent), "the underline follows the active journal tab");
    Rename("Основной журнал", primary);
    Check(Equals(primary.Content, "Основной журнал") && AutomationProperties.GetName(primary) == "Основной журнал",
        "double-click renames the primary journal tab");
    session.Import([Entry("two/new/" + new string('x', 400), 200, 7)]);
    Call(owner, "RefreshJournal");
    Check(journal.ItemsSource.Cast<Exchange>().Single().Id == first.Id, "primary tab keeps its own search");
    header.GetVisualDescendants().OfType<Button>().Single(button =>
        AutomationProperties.GetName(button) == "Телефон" && AutomationProperties.GetHelpText(button)?.Contains("two") == true)
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => search.Text == "two" && journal.ItemsSource.Cast<Exchange>().Count() == 2 && Equals(journal.SelectedItem, second));
    addTab.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    var newTab = header.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Журнал 3");
    Rename("Браузер", newTab);
    search.Text = "three";
    Wait(() => journal.ItemsSource.Cast<Exchange>().Count() == 1 && journal.ItemsSource.Cast<Exchange>().Single().Path == "/three");
    var phone = header.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Телефон");
    var browser = header.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Браузер");
    Check(AutomationProperties.GetHelpText(browser)?.Contains("three") == true && AutomationProperties.GetHelpText(phone)?.Contains("two") == true,
        "two named copies of the same host expose separate descriptions");
    header.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Закрыть вкладку «Браузер»")
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => search.Text == "two" && journal.ItemsSource.Cast<Exchange>().Count() == 2);
    Field<HashSet<string>>(owner, "hosts").Clear();
    Call(owner, "ApplyFilters", false);
    Call(owner, "OpenTrafficSummary", null, new RoutedEventArgs());
    Wait(() => !((TextBlock)scope.Header!).Text!.Contains("Хосты:"));
    scope.IsExpanded = false;
    owner.Width = 830;
    owner.Height = 480;
    owner.UpdateLayout();
    Wait(() => list.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.Contains("/two/new/") == true));
    var path = list.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text?.Contains("/two/new/") == true);
    var line = (Grid)path.Parent!;
    var metric = line.Children.OfType<TextBlock>().Single(label => label != path);
    Check(path.TextTrimming == TextTrimming.CharacterEllipsis && metric.Text?.Contains("мс") == true &&
        metric.Bounds.Width > 0 && metric.Bounds.Right <= list.Bounds.Width && path.Bounds.Right <= metric.Bounds.Left,
        "right metric remains visible beside a long address at 830 pixels");
    Call(owner, "ShowWorkspace", Field<Control>(owner, "journalPane"));
    foreach (string command in new[] { "ClearJournal", "ClearJournalAndSteps" })
    {
        Call(owner, command, null, new RoutedEventArgs());
        Wait(() => owner.OwnedWindows.Any(window => window.Title?.StartsWith("Очистить") == true));
        var confirm = owner.OwnedWindows.Single(window => window.Title?.StartsWith("Очистить") == true);
        Check(confirm.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.Contains("записей: 4") == true),
            "shared clear shows total across tabs");
        confirm.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Отмена"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(() => owner.OwnedWindows.All(window => window != confirm) && owner.FindControl<Button>("ClearJournalButton")!.IsEnabled);
        Check(session.Snapshot().Length == 4, "cancel keeps rows in all tabs");
    }
    var summary = TrafficSummary.Create(System.Collections.Immutable.ImmutableList.Create(first, second));
    Check(summary.Http == 2 && summary.ServerErrors.Single().Id == second.Id && summary.Slow[0].Id == second.Id &&
        summary.Markdown("Выборка", 3).Contains($"№{second.Id}"), "summary ranks and exports matching exchanges");
    var snapshot = ToolScriptPreview.Capture(second);
    Check(snapshot.Description.Contains($"№{second.Id}") && snapshot.Request.Url == second.Request.Url &&
        snapshot.Request.Headers.Contains(new Header("X-Source", "journal")) && snapshot.Response.Status == 503, "script preview uses selected exchange");
    foreach (var example in ScriptExamples.All)
        foreach (bool compatible in new[] { false, true })
        {
            var rule = compatible ? new ScriptRule { Format = ScriptRule.HooksFormat, ProxymanCode = example.CompatibleCode,
                ProxymanRequest = !example.Response, ProxymanResponse = example.Response }
                : new ScriptRule { RequestCode = example.Response ? "" : example.NativeCode, ResponseCode = example.Response ? example.NativeCode : "" };
            var result = Task.Run(() => RuleEngine.PreviewScriptAsync(rule, snapshot.Request, snapshot.Response, default)).GetAwaiter().GetResult();
            Check(!result.Log.Any(line => line.Contains("Ошибка скрипта")) && (example == ScriptExamples.All[0]
                ? result.Request.Headers.Contains(new Header("X-Test", "local")) : example == ScriptExamples.All[1]
                ? result.Response.Text.Contains("false") : result.Log.Any(line => line.Contains("503"))), "executable example " + example.Title);
        }
    Check(second.Response.Text.Contains("true"), "preview leaves the captured exchange intact");
    header.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Закрыть вкладку «Телефон»")
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => search.Text == "one" && Equals(journal.SelectedItem, first));
    Console.WriteLine("Traffic workspace, summary and script example checks passed.");
    search.Text = "";
    session.Import(Enumerable.Range(0, 130).Select(i => Entry("scroll/" + i, 200, i)));
    Call(owner, "RefreshJournal");
    Wait(() => journal.ItemsSource.Cast<Exchange>().Count() == 134);
    owner.FindControl<CheckBox>("AutoScroll")!.IsChecked = false;
    journal.ScrollIntoView(journal.ItemsSource.Cast<Exchange>().ElementAt(80), null);
    owner.UpdateLayout();
    long FirstVisible()
    {
        var viewport = journal.GetVisualDescendants().OfType<DataGridRowsPresenter>().Single();
        return viewport.GetVisualDescendants().OfType<DataGridRow>().Where(row =>
            row.IsVisible && row.TranslatePoint(default, viewport) is { } point && point.Y < viewport.Bounds.Height &&
            point.Y + row.Bounds.Height > 0).OrderBy(row => row.Index).Select(row => ((Exchange)row.DataContext!).Id).First();
    }
    long originalAnchor = FirstVisible();
    addTab.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    Wait(() => { owner.UpdateLayout(); return FirstVisible() == originalAnchor; });
    journal.ScrollIntoView(journal.ItemsSource.Cast<Exchange>().ElementAt(10), null);
    owner.UpdateLayout();
    Check(FirstVisible() != originalAnchor, "journal copy scrolls independently");
    Call(owner, "ShowJournalWorkspace", null, new RoutedEventArgs());
    Wait(() => { owner.UpdateLayout(); return FirstVisible() == originalAnchor; });
    Console.WriteLine("Restored the original first visible row in a long journal.");
    CheckExampleInsertion(owner, second);
    CheckCompactMap(owner, second);
}

static void CheckCompactMap(MainWindow owner, Exchange entry)
{
    owner.Width = 830;
    owner.Height = 480;
    Call(owner, "OpenMapEditor", null, entry);
    var editor = Field<Control>(owner, "activeWorkspace");
    Wait(() => { owner.UpdateLayout(); return editor.GetVisualDescendants().OfType<ToolTextEditor>().Any(); });
    var body = editor.GetVisualDescendants().OfType<ToolTextEditor>().Single();
    var status = editor.GetVisualDescendants().OfType<TextBox>().Single(box => AutomationProperties.GetName(box) == "HTTP-статус");
    var save = editor.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Сохранить");
    Wait(() => { owner.UpdateLayout(); return body.TextArea.TextView.Bounds.Height >= body.TextArea.TextView.DefaultLineHeight * 3; });
    body.Text = """{"available":"changed"}""";
    save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    var map = Field<TraceSession>(owner, "session").Rules.Read().Maps.Single(rule => rule.Pattern == entry.Request.Url);
    Check(File.ReadAllText(map.FilePath) == body.Text, "compact map editor saves the edited response");
    double compact = body.TextArea.TextView.Bounds.Height;
    var app = (App)Application.Current!;
    app.ApplyAppearance(new AppearanceSettings(FontSize: 20));
    owner.UpdateLayout();
    var parameters = editor.GetVisualDescendants().OfType<ScrollViewer>().First(scroll => scroll.GetVisualDescendants().Contains(status));
    Check(parameters.Extent.Height > parameters.Viewport.Height && save.IsEffectivelyVisible, "large-font parameters can scroll while save stays available");
    parameters.Offset = new Vector(0, parameters.Extent.Height);
    Wait(() => parameters.Offset.Y > 0);
    app.ApplyAppearance(new());
    owner.Width = 1150;
    owner.Height = 760;
    Wait(() => { owner.UpdateLayout(); return body.TextArea.TextView.Bounds.Height > compact; });
    Call(owner, "CloseWorkspace", editor);
    Call(owner, "OpenMapEditor", map, null);
    var reopened = Field<Control>(owner, "activeWorkspace");
    Wait(() => reopened.GetVisualDescendants().OfType<ToolTextEditor>().Any());
    Check(!reopened.GetVisualDescendants().OfType<TextBox>().Any(box => AutomationProperties.GetName(box) == "Задержка ответа, мс") &&
        reopened.GetVisualDescendants().OfType<ToolTextEditor>().Single().Text == body.Text, "reopened map editor preserves its body and has no delay setting");
    Call(owner, "OpenMaps", null, new RoutedEventArgs());
    var maps = Field<Control>(owner, "activeWorkspace");
    Wait(() => maps.GetVisualDescendants().OfType<ListBoxItem>().Any(item => item.Content is MapRule));
    Check(maps.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "DetailHeader").Text == "HTTP-статус",
        "local maps show the HTTP status instead of a delay");
    Console.WriteLine("Map body visible at 830×480 and expands at 1150×760.");
}

static void CheckBuilderEditor(MainWindow owner, string? screenshots)
{
    owner.Width = 1360;
    owner.Height = 820;
    ((App)Application.Current!).ApplyTheme("Signal");
    var engine = Field<TraceSession>(owner, "session").Rules;
    const string url = "https://api.example.com/v1/orders?test=true";
    const string balance = "data.account.balance";
    var source = new Exchange
    {
        Id = 1248,
        Request = new() { Method = "POST", Url = url, Text = """{"orderId":12345}""",
            Headers = [new("Content-Type","application/json"),new("X-Environment","demo")] },
        Response = new() { Status = 200, Text = """{"data":{"account":{"id":12345,"balance":1500,"currency":"RUB","active":true}}}""",
            Headers = [new("Content-Type","application/json"),new("X-Trace-Id","fixture")] }
    };
    var rule = new ScriptRule
    {
        Format = ScriptRule.BuilderFormat, Name = "Тестовый баланс", Method = "POST", Pattern = url,
        RequestSteps = [new() { Target = BuilderTarget.Host, Value = "test.example.com" },
            new() { Target = BuilderTarget.Path, Value = "/v2/orders" }],
        ResponseSteps =
        [
            new() { Target = BuilderTarget.Header, Name = "X-Trace-Id", Value = "test-01" },
            new() { Target = BuilderTarget.Json, Name = balance, Value = "100000", ValueType = "Number",
                Mode = BuilderMode.All, Conditions =
                [
                    new() { Operator = BuilderOperator.Greater, Value = "1000", ValueType = "Number" },
                    new() { Source = BuilderSource.Message, Target = BuilderTarget.Json, Name = "data.account.currency", Value = "RUB" }
                ] },
            new() { Target = BuilderTarget.Json, Name = "data.debug", Operation = BuilderOperation.Remove }
        ]
    };
    engine.Save(new() { Scripts = [rule] });
    Call(owner, "OpenScriptEditor", rule, source);
    var editor = Field<Control>(owner, "activeWorkspace");
    var builder = editor.GetVisualDescendants().OfType<ScriptBuilderEditor>().Single();
    T Find<T>(string name) where T : Control => editor.GetVisualDescendants().OfType<T>()
        .First(c => c.IsEffectivelyVisible && (AutomationProperties.GetName(c) == name || c is Button b && Equals(b.Content, name)));
    void Click(string text) => Find<Button>(text).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    BuilderPreview? Preview() => Field<BuilderPreview?>(builder, "preview");
    void Capture(string name)
    {
        owner.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        if (screenshots == null) return;
        Directory.CreateDirectory(screenshots);
        using var bitmap = owner.CaptureRenderedFrame()!;
        bitmap.Save(Path.Combine(screenshots, "builder-" + name + ".png"));
    }
    Wait(() => Preview()?.BeforeRequest?.Url == url);
    Capture("request");
    var tree = Find<ListBox>("Поля образца");
    Check(tree.Items.Cast<object>().Any(x => x.ToString()!.Contains("Host")) &&
        tree.Items.Cast<object>().Any(x => x.ToString()!.Contains("Path")), "host and path available in request tree");
    Click("Ответ (3)");
    Wait(() => Preview()?.BeforeResponse != null);
    Click("2. Изменить data.account.balance");
    Wait(() => Preview()?.ResponseSteps[1].Status == "Выполнено");
    Capture("response");
    var edit = Find<TextBox>("На какое значение");
    Check(edit.Text == "100000", "second step retains its own target");
    var low = source.Response.Clone();
    low.Text = low.Text.Replace("1500", "960");
    Field<TraceSession>(owner, "session").Import([new(source.Request.Clone(), low, DateTimeOffset.Now, 10)]);
    Click("Выбрать другой…");
    Wait(() => owner.OwnedWindows.Any(w => w.Title == "Выбрать образец из журнала"));
    var dialog = owner.OwnedWindows.Single(w => w.Title == "Выбрать образец из журнала");
    var list = dialog.GetVisualDescendants().OfType<ListBox>().Single();
    Wait(() => list.SelectedItem is Exchange);
    dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Выбрать"))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => Preview()?.ResponseSteps[1] is { Status: "Пропущено", Before: "960" });
    Check(Find<TextBox>("Значение условия").Text == "1000" && edit.Text == "100000",
        "picking a different journal sample preserves conditions and values");
    Capture("skip");
    Find<TextBox>("Значение условия").Text = "1600";
    Find<ComboBox>("При каких условиях").SelectedIndex = 2;
    Wait(() => Preview()?.ResponseSteps[1].Status == "Выполнено");
    Check(Preview()!.ResponseSteps[2].Status == "Пропущено", "changing one condition does not affect a different step");
    Click("Добавить изменение");
    Wait(() => Preview()?.BeforeResponse?.Text.Contains("100000") == true);
    Check(Find<TextBox>("На какое значение").Text == "", "new step cannot restore the original value by default");
    Find<TextBox>("На какое значение").Text = "200000";
    Click("Добавить изменение");
    Wait(() => Preview()?.ResponseSteps.Count == 4 && Preview()!.ResponseSteps[3].Before == "100000");
    Click("Сохранить");
    Check(engine.Read().Scripts.Single().ResponseSteps[3].Value == "200000", "save repeated change with independent conditions");
    owner.Width = 830;
    owner.Height = 480;
    ((App)Application.Current!).ApplyTheme("Paper");
    Wait(() => builder.Bounds.Width < 830 && Field<Button>(builder,"quickAdd").IsEffectivelyVisible);
    Capture("narrow");
    Click("Развернуть (4)");
    owner.UpdateLayout();
    Check(Find<Button>("2. Изменить data.account.balance").Bounds.Width > 0, "change list opens at full width on narrow screens");
    Capture("narrow-list");
    Click("2. Изменить data.account.balance");
    Wait(() => Preview()?.BeforeResponse?.Text.Contains("960") == true);
    Capture("narrow-conditions");
    Check(tree.Bounds.Height > 65 && Preview()!.ResponseSteps[1].Checks.Count == 2,
        "compact editor keeps the sample and both conditions");
    Click("Убрать образец");
    Wait(() => Preview()?.ResponseSteps[3].Status == "Без проверки");
    Check(!tree.Items.Cast<object>().Any(x => x.ToString()!.Contains(balance)), "no stale JSON fields without sample");
    Call(owner, "CloseWorkspace", editor);
    Call(owner, "OpenScriptEditor", rule, null);
    var reopened = Field<Control>(owner,"activeWorkspace").GetVisualDescendants().OfType<ScriptBuilderEditor>().Single();
    var saved = new ScriptRule { Format = ScriptRule.BuilderFormat };
    reopened.Apply(saved);
    Check(!reopened.HasSample && saved.ResponseSteps.Count == 4 && saved.ResponseSteps[1].Mode == BuilderMode.Any,
        "reopening the rule restores steps but not the sample");
    Call(owner, "CloseWorkspace", Field<Control>(owner, "activeWorkspace"));
    owner.Width = 1360;
    owner.Height = 820;
    Call(owner, "OpenScriptEditor", null, source);
    editor = Field<Control>(owner, "activeWorkspace");
    builder = editor.GetVisualDescendants().OfType<ScriptBuilderEditor>().Single();
    Wait(() => Preview()?.BeforeRequest?.Url == url);
    Click("Найти поле");
    Wait(() => Preview()?.BeforeRequest?.Url == url);
    tree = Find<ListBox>("Поля образца");
    tree.SelectedItem = tree.Items.Cast<object>().Single(x => x.ToString()!.Contains("orderId") &&
        x.ToString()!.Contains("Number"));
    Click("Изменить");
    Check(Find<TextBlock>("Что изменить").Text == "Изменить orderId" && Find<TextBox>("На какое значение").Text == "",
        "new script takes a JSON path from the journal, leaving the replacement blank");
    Find<TextBox>("На какое значение").Text = "42";
    Click("Добавить изменение");
    Wait(() => Preview()?.RequestSteps.SingleOrDefault()?.After == "42");
    Click("Сравнить до и после");
    Wait(() => owner.OwnedWindows.Any(w => w.Title?.StartsWith("Сравнить до и после") == true));
    var comparison = owner.OwnedWindows.Single(w => w.Title?.StartsWith("Сравнить до и после") == true);
    Wait(() => comparison.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.Contains("Изменено строк") == true));
    comparison.Close();
    Click("Сохранить");
    var created = engine.Read().Scripts.Single(r => r.Id != rule.Id);
    Check(created.Format == ScriptRule.BuilderFormat && created.Pattern == url && created.Method == "POST" &&
        created.RequestSteps.Single() is { Name: "orderId", Value: "42", ValueType: "Number" } &&
        source.Request.Text.Contains("12345"), "save a new typed change without changing the journal sample");
    Call(owner, "CloseWorkspace", editor);
    var accounts = new Exchange
    {
        Id = 1260, Request = new() { Method = "POST", Url = "https://api.example.com/accounts" },
        Response = new() { Status = 200, Headers = [new("Content-Type","application/json")], Text = """
            [{"AccountId":101,"FreeInstrumentAmount":25},
             {"AccountId":102,"FreeInstrumentAmount":50},
             {"AccountId":9330553,"Name":"Тестовый счёт","FreeInstrumentAmount":0,"Currency":"RUB"}]
            """ }
    };
    void OpenAccounts(ScriptRule? existing)
    {
        Call(owner, "OpenScriptEditor", existing, accounts);
        editor = Field<Control>(owner, "activeWorkspace");
        builder = editor.GetVisualDescendants().OfType<ScriptBuilderEditor>().Single();
        Wait(() => Preview()?.BeforeRequest != null);
        if (existing == null) Click("Ответ (0)");
        Wait(() => Preview()?.BeforeResponse != null);
        Capture(existing == null ? "overview" : "overview-index");
        if (existing == null) Click("Найти поле");
        Wait(() => Preview()?.BeforeResponse != null);
        tree = Find<ListBox>("Поля образца");
    }
    void SelectAccountField(string key)
    {
        tree.SelectedItem = tree.Items.Cast<object>().Single(x => x.ToString()!.Contains("[2]." + key) &&
            x.ToString()!.Contains("Number"));
    }
    var portfolio = new Exchange
    {
        Id = 44815, Request = new() { Method = "POST", Url = "https://api.example.test/v1/portfolio?mode=all&mode=active",
            Headers = [new("X-Client", "Desktop")], Text = """{"limit":50,"options":{"compact":true}}""" },
        Response = new() { Status = 200, Headers = [new("Cache-Control", "private")], Text = """
            [{"Ticker":"CNYM","AssetType":1,"MarketValue":282.12,"Quantity":30,"AccountId":9330553,"CustomName":null},
             {"Ticker":"CNYM","AssetType":7,"MarketValue":461.3,"Quantity":5,"AccountId":1082743,"CustomName":null},
             {"Ticker":"SBER","AssetType":1,"MarketValue":12450,"Quantity":50,"AccountId":9330553,"CustomName":null},
             {"Ticker":"GAZP","AssetType":1,"MarketValue":3890.61,"Quantity":30,"AccountId":1082743,"CustomName":null}]
            """ }
    };
    Call(owner, "OpenScriptEditor", null, portfolio);
    editor = Field<Control>(owner, "activeWorkspace");
    builder = editor.GetVisualDescendants().OfType<ScriptBuilderEditor>().Single();
    Wait(() => Preview()?.BeforeRequest != null);
    Click("Параметр URL");
    Wait(() => Preview() != null);
    Capture("add-param");
    Find<TextBox>("Имя поля").Text = "mode";
    Find<ComboBox>("Как изменить").SelectedItem = "Добавить или изменить";
    Wait(() => Preview() != null);
    Capture("occurrence");
    var occurrence = Find<NumericUpDown>("Вхождение · 0 = все");
    var minus = Find<RepeatButton>("Уменьшить номер вхождения");
    var plus = Find<RepeatButton>("Увеличить номер вхождения");
    Check(occurrence.Value == 0 && !minus.IsEffectivelyEnabled && plus.IsEffectivelyEnabled &&
        minus.Bounds.Width >= 24 && plus.Bounds.Width >= 24 &&
        occurrence.Bounds.Height == Find<TextBox>("Имя поля").Bounds.Height,
        "occurrence buttons align with the field and the lower limit disables only minus");
    void PressOccurrence(RepeatButton button)
    {
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), owner)!.Value;
        owner.MouseMove(point);
        owner.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        owner.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
    }
    PressOccurrence(plus);
    Check(occurrence.Value == 1 && minus.IsEffectivelyEnabled, "plus advances from all occurrences to the first");
    Capture("occurrence-hover");
    ((App)Application.Current!).ApplyTheme("Signal");
    Capture("occurrence-dark");
    PressOccurrence(minus);
    Check(occurrence.Value == 0 && !minus.IsEffectivelyEnabled, "minus returns to all occurrences");
    owner.MouseMove(default);
    var numberInput = occurrence.GetVisualDescendants().OfType<TextBox>().Single();
    numberInput.Focus();
    owner.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
    owner.KeyRelease(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
    Check(occurrence.Value == 1, "the occurrence field still accepts keyboard steps");
    Capture("occurrence-focus");
    ((App)Application.Current!).ApplyTheme("Paper");
    Find<ComboBox>("Как изменить").SelectedItem = "Добавить";
    Find<TextBox>("Имя поля").Text = "page";
    Find<TextBox>("На какое значение").Text = "2";
    Click("Добавить изменение");
    Wait(() => Preview()?.Request?.Url.EndsWith("&page=2") == true);
    Capture("hybrid-query");
    Find<CheckBox>("Запрос · включить подмену № 1").IsChecked = false;
    Wait(() => Preview()?.Request?.Url == portfolio.Request.Url);
    Click("Отменить");
    Wait(() => Preview()?.Request?.Url.EndsWith("&page=2") == true);
    Check(Preview()!.RequestSteps[0].Status == "Выполнено", "undo restores the enabled request change");
    Click("Ответ (0)");
    void Cell(string path)
    {
        if (Field<bool>(builder, "editing")) Click("К образцу");
        Wait(() => editor.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible &&
            AutomationProperties.GetName(b) == "Значение · " + path));
        Click("Значение · " + path);
        Wait(() => Preview() != null);
    }
    void Change(string path, string value, int count)
    {
        Cell(path);
        Find<TextBox>("На какое значение").Text = value;
        Wait(() => Preview()?.ResponseSteps.Count == count);
        Click("Добавить изменение");
        Wait(() => Preview()?.ResponseSteps.Count == count);
    }
    Change("[0].MarketValue", "555", 1);
    Change("[1].MarketValue", "640", 2);
    Change("[2].MarketValue", "1000", 3);
    Change("[3].Quantity", "200", 4);
    var applied = new ScriptRule { Format = ScriptRule.BuilderFormat };
    builder.Apply(applied);
    Check(applied.ResponseSteps[1] is { Name: "[*].MarketValue", Conditions: [
        { Source: BuilderSource.Item, Name: "Ticker", Value: "CNYM" },
        { Source: BuilderSource.Item, Name: "AssetType", Value: "7", ValueType: "Number" }] } &&
        Preview()!.ResponseSteps[0].Before == "282.12" && Preview()!.ResponseSteps[1].Before == "461.3",
        "each clicked cell has independent record criteria");
    Capture("hybrid");
    Cell("[1].MarketValue");
    Check(Find<TextBox>("На какое значение").Text == "640", "click opens the matching change");
    Capture("hybrid-edit");
    var history = Field<ScrollViewer>(builder, "changeList");
    var historyHeight = history.Bounds.Height;
    Check(history.IsEffectivelyVisible && historyHeight > 70 &&
          Find<Button>("3. Изменить MarketValue").Bounds.Width > 0, "editing keeps the change list visible");
    Click("Свернуть или раскрыть [0]");
    owner.UpdateLayout();
    Check(Field<TextBlock>(builder, "result").Text?.Contains("AssetType = 1 вместо 7") == true &&
        Find<TextBox>("На какое значение").Text == "640", "inspecting a skipped record explains its own condition without changing the draft");
    Capture("record-skip");
    Click("3. Изменить MarketValue");
    Wait(() => Preview()?.ResponseSteps[2].FirstItemIndex == 2);
    Check(Find<TextBox>("На какое значение").Text == "1000" &&
        Field<BuilderField?>(builder, "selectedField")?.Name == "[2].MarketValue", "switching rows reveals the matching record");
    var changesOnly = Find<CheckBox>("Только изменения");
    changesOnly.IsChecked = true;
    var rows = Find<ListBox>("Поля образца").Items.Cast<object>().Select(x => x.ToString()!).ToArray();
    Check(rows.Any(x => x.Contains("[1].MarketValue")) && rows.Any(x => x.Contains("[3].Quantity")) &&
        !rows.Any(x => x.Contains("[1].AssetType")), "tree shows changes from all enabled replacements");
    Capture("all-changes");
    changesOnly.IsChecked = false;
    var findChange = Find<TextBox>("Поиск подмен");
    findChange.Text = "Quantity";
    owner.UpdateLayout();
    Check(Find<Button>("4. Изменить Quantity").IsEffectivelyVisible &&
        !builder.GetVisualDescendants().OfType<Button>().Any(b => AutomationProperties.GetName(b) == "3. Изменить MarketValue"),
        "filtering the list keeps original numbers");
    findChange.Text = "";
    Click("2. Изменить MarketValue");
    Wait(() => Preview()?.ResponseSteps[1].FirstItemIndex == 1);
    owner.UpdateLayout();
    Check(Find<TextBox>("На какое значение").Text == "640" && history.Bounds.Height == historyHeight,
        "switching between conditions keeps the list height fixed");
    Click("Развернуть список подмен");
    owner.UpdateLayout();
    Check(history.Bounds.Height > historyHeight && Field<Border>(builder, "sourcePane").IsEffectivelyVisible,
        "the list expands without duplicating or hiding the tree");
    Click("К редактору");
    owner.UpdateLayout();
    Check(history.Bounds.Height == historyHeight && Find<TextBox>("На какое значение").Text == "640",
        "restoring the editor preserves the current replacement");
    Click("Выбрать по позиции…");
    Wait(() => owner.OwnedWindows.Any(w => w.Title == "Выбрать по позиции"));
    var positionDialog = owner.OwnedWindows.Single(w => w.Title == "Выбрать по позиции");
    positionDialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Оставить условия"))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => !owner.OwnedWindows.Contains(positionDialog));
    Check(Preview()?.ResponseSteps[1].Checks.Count == 2, "canceling positional selection preserves item conditions");
    Click("К образцу");
    Wait(() => Preview()?.ResponseSteps.Count == 4);
    Click("Заголовок");
    Wait(() => Preview() != null);
    Find<TextBox>("Имя поля").Text = "X-Demo";
    Find<TextBox>("На какое значение").Text = "yes";
    Click("Добавить изменение");
    Wait(() => Preview()?.ResponseSteps.Count == 5);
    Check(Preview()!.Response!.Headers.Any(h => h.Name == "X-Demo" && h.Value == "yes"), "add response header");
    Click("1. Изменить MarketValue");
    Wait(() => Preview() != null);
    Click("Выбрать по позиции…");
    Wait(() => owner.OwnedWindows.Any(w => w.Title == "Выбрать по позиции"));
    positionDialog = owner.OwnedWindows.Single(w => w.Title == "Выбрать по позиции");
    positionDialog.GetVisualDescendants().OfType<ComboBox>().Single().SelectedIndex = 2;
    positionDialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Выбрать позицию"))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => Preview()?.ResponseSteps[0].Before == "12450");
    Click("К образцу");
    Wait(() => Preview()?.ResponseSteps[2].Before == "555");
    owner.UpdateLayout();
    Check(Find<Button>("Значение · [2].MarketValue").Flyout is MenuFlyout { Items.Count: 3 } &&
        editor.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == "Перезапись в № 3"),
        "concrete and wildcard changes expose both editors and name the override");
    Capture("hybrid-conflict");
    Call(owner, "CloseWorkspace", editor);
    var quotes = new Exchange
    {
        Id = 50312, Request = new() { Method = "GET",
            Url = "https://api.example.test/v1/quotes?secCode=VTBR&classCode=TQBR&length=1d&mode=length&offset=0&pageSize=1",
            Headers = [new("Accept", "application/json"), new("Accept-Language", "ru-RU"),
                new("X-Tag", "first"), new("X-Tag", "second"), new("Content-Length", "0"),
                .. Enumerable.Range(1, 17).Select(i => new Header("X-Example-" + i, "sample"))] },
        Response = new() { Status = 200, Headers = [new("Content-Type","application/json")], Text = """
            [{"Instrument":{"Ticker":"TEST01"},"MarketValue":81},
             {"Instrument":{"Ticker":"TEST02"},"MarketValue":1377}]
            """ }
    };
    Call(owner, "OpenScriptEditor", null, quotes);
    editor = Field<Control>(owner, "activeWorkspace");
    builder = editor.GetVisualDescendants().OfType<ScriptBuilderEditor>().Single();
    Wait(() => Preview()?.BeforeRequest != null);
    Capture("sections");
    bool VisibleValue(string label) => editor.GetVisualDescendants().OfType<Button>().Any(b =>
        b.IsEffectivelyVisible && AutomationProperties.GetName(b) == "Значение · " + label);
    Check(VisibleValue("secCode") && VisibleValue("pageSize") && !VisibleValue("Accept"),
        "request overview includes every URL parameter under the expanded title");
    var querySection = Find<Button>("Параметры URL");
    querySection.Focus();
    owner.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    owner.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    owner.UpdateLayout();
    Check(querySection.IsFocused && !VisibleValue("secCode"), "Space folds parameters and keeps keyboard focus on the title");
    Click("Адрес");
    Click("Заголовки");
    Capture("headers-open");
    ((App)Application.Current!).ApplyTheme("Signal");
    Capture("headers-dark");
    ((App)Application.Current!).ApplyTheme("Paper");
    Check(!VisibleValue("secCode") && !VisibleValue("Host · Хост назначения") && VisibleValue("Accept") &&
        !Field<bool>(builder, "editing") && !builder.Adding, "chevrons expand in place without opening a draft");
    Check(VisibleValue("Content-Length") && !builder.GetVisualDescendants().OfType<Button>().Any(b =>
        AutomationProperties.GetName(b)?.StartsWith("Удалить заголовок Content-Length") == true),
        "automatic headers have no removal action");
    var removeTag = Find<Button>("Удалить заголовок X-Tag [2]");
    removeTag.Focus(NavigationMethod.Tab);
    owner.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    owner.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    Wait(() => Preview()?.RequestSteps.Count == 1);
    Check(builder.Adding && Find<Button>("Добавить изменение").IsFocused &&
        Equals(Find<ComboBox>("Как изменить").SelectedItem, "Удалить") &&
        Preview()!.Request!.Headers.Single(h => h.Name == "X-Tag").Value == "first" &&
        quotes.Request.Headers.Count(h => h.Name == "X-Tag") == 2,
        "keyboard removal previews only the chosen occurrence and leaves the sample intact");
    Capture("remove-header");
    Check(Field<TextBlock>(builder, "result").Text?.Contains("Заголовок X-Tag удалён") == true,
        "preview names the deleted header");
    Click("Значение · Accept-Language");
    Click("Сменить поле");
    Wait(() => Preview()?.RequestSteps.SingleOrDefault()?.Before == "ru-RU");
    Check(Find<TextBox>("Имя поля").Text == "Accept-Language" &&
        !Preview()!.Request!.Headers.Any(h => h.Name == "Accept-Language") &&
        Preview()!.Request!.Headers.Count(h => h.Name == "X-Tag") == 2,
        "switching the draft header keeps removal and restores the previous target");
    Click("Отмена");
    Wait(() => Preview()?.RequestSteps.Count == 0 && VisibleValue("Accept"));
    Click("Значение · Accept");
    Wait(() => Preview()?.BeforeRequest != null);
    Check(builder.Adding && Find<TextBlock>("Исходное значение").Text == "application/json" &&
        Find<TextBlock>("Что изменить").Text == "Изменить Accept [1]", "expanded header opens its own editor");
    Capture("change-header");
    Find<TextBox>("На какое значение").Text = "demo.test";
    Wait(() => Preview()?.RequestSteps.Count == 1);
    Click("Значение · secCode");
    Capture("change-selection");
    Click("Сменить поле");
    Wait(() => Preview()?.Request?.Url.Contains("secCode=demo.test") == true);
    Check(Preview()!.RequestSteps.Count == 1 && Find<TextBlock>("Исходное значение").Text == "VTBR" &&
        Preview()!.Request!.Headers.Single(h => h.Name == "Accept").Value == "application/json",
        "the selected query parameter replaces the header target in the same draft");
    void PickTargetField(string name, bool cancel = false)
    {
        Click("Сменить поле…");
        Wait(() => owner.OwnedWindows.Any(w => w.Title == "Выбрать поле из образца"));
        var picker = owner.OwnedWindows.Single(w => w.Title == "Выбрать поле из образца");
        var choices = picker.GetVisualDescendants().OfType<ListBox>().Single();
        Check(!choices.Items.OfType<BuilderField>().Any(f => f.Name == "Content-Length"),
            "automatic headers are excluded from replacement targets");
        choices.SelectedItem = choices.Items.OfType<BuilderField>().Single(f => f.Name == name);
        picker.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, cancel ? "Отмена" : "Выбрать"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(() => !owner.OwnedWindows.Contains(picker));
    }
    PickTargetField("Host", cancel: true);
    Check(Find<TextBlock>("Что изменить").Text == "Изменить secCode [1]", "cancel keeps the current target");
    PickTargetField("Host");
    Wait(() => Preview()?.Request?.Url.StartsWith("https://demo.test/") == true);
    Check(Find<TextBox>("На какое значение").Text == "demo.test" && Preview()!.RequestSteps.Count == 1,
        "changing to Host keeps the typed replacement and does not add a second step");
    PickTargetField("Path");
    Wait(() => Find<TextBlock>("Что изменить").Text == "Изменить Path");
    Find<TextBox>("На какое значение").Text = "/new";
    Wait(() => Preview()?.Request?.Url.StartsWith("https://api.example.test/new?") == true);
    PickTargetField("Accept");
    Wait(() => Preview()?.RequestSteps.SingleOrDefault()?.Before == "application/json");
    Click("Удалить заголовок");
    Wait(() => Preview()?.RequestSteps.Count == 1);
    Check(!Preview()!.Request!.Headers.Any(h => h.Name == "Accept"), "simple editor can switch directly to header removal");
    Click("Отмена");
    Wait(() => Preview()?.BeforeRequest != null);
    Capture("sections-return");
    Check(!VisibleValue("secCode") && VisibleValue("Accept"), "cancel preserves expanded and collapsed sections");
    Click("Найти поле");
    Wait(() => Preview()?.BeforeRequest != null);
    Capture("request-tree");
    var child = Find<Button>("Значение · secCode");
    var key = child.GetVisualAncestors().OfType<Grid>().First().GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "secCode");
    var parent = Find<Button>("Параметры URL").GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Параметры URL");
    Check(key.TranslatePoint(default, owner)!.Value.X >= parent.TranslatePoint(default, owner)!.Value.X + 16,
        "the query key is visibly indented from the section name");
    Click("Параметры URL");
    owner.UpdateLayout();
    Check(!VisibleValue("secCode") && Find<Button>("Добавить · Параметр URL").IsEnabled,
        "collapsed tree sections still allow adding a parameter");
    Click("Параметры URL");
    owner.UpdateLayout();
    Check(VisibleValue("secCode"), "tree chevron reopens the parameters");
    Click("К образцу");
    Wait(() => Preview()?.BeforeRequest != null);
    Click("Ответ (0)");
    Wait(() => Preview()?.BeforeResponse != null);
    Click("Тело ответа");
    owner.UpdateLayout();
    Check(!VisibleValue("[1].MarketValue"), "response body collapses in place");
    Click("Тело ответа");
    Cell("[1].MarketValue");
    var draftValue = Find<TextBox>("На какое значение");
    void CheckEmptyReplacement()
    {
        Check(Find<TextBlock>("Исходное значение").Text == "1377" &&
            Field<List<(TextBlock Mark, SelectableTextBlock Value)>>(builder, "checkResults").Single()
                is { Mark.Text: "✓", Value.Text: "TEST02" } &&
            !Find<Button>("Добавить изменение").IsEnabled && Preview()!.ResponseSteps.Count == 0,
            "an empty replacement still shows the selected value and its nested condition without applying a change");
    }
    CheckEmptyReplacement();
    Capture("draft-value");
    Find<TextBox>("Найти поле или значение").Text = "TEST01";
    CheckEmptyReplacement();
    Find<TextBox>("Найти поле или значение").Text = "";
    draftValue.Text = "100";
    Wait(() => Preview()?.ResponseSteps.SingleOrDefault()?.After == "100");
    Check(Find<TextBlock>("Исходное значение").Text == "1377", "typing a replacement keeps the same original value");
    var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
    string? CopySelection(bool all = false)
    {
        if (all)
        {
            owner.KeyPress(Key.A, modifier, PhysicalKey.A, "a");
            owner.KeyRelease(Key.A, modifier, PhysicalKey.A, "a");
        }
        owner.KeyPress(Key.C, modifier, PhysicalKey.C, "c");
        owner.KeyRelease(Key.C, modifier, PhysicalKey.C, "c");
        return ClipboardText();
    }
    owner.UpdateLayout();
    var original = Find<SelectableTextBlock>("Исходное значение");
    Point ValuePoint(int index)
    {
        var rect = original.TextLayout.HitTestTextPosition(index);
        return original.TranslatePoint(new Point(rect.X + 0.1, rect.Center.Y), owner)!.Value;
    }
    owner.MouseMove(ValuePoint(1));
    owner.MouseDown(ValuePoint(1), MouseButton.Left, RawInputModifiers.None);
    owner.MouseMove(ValuePoint(3), RawInputModifiers.LeftMouseButton);
    owner.MouseUp(ValuePoint(3), MouseButton.Left, RawInputModifiers.None);
    Check(CopySelection() == "37", "drag and copy only the selected digits in the original value");
    Check(CopySelection(all: true) == "1377" && draftValue.Text == "100",
        "select all copies the original value without its type and leaves the replacement unchanged");
    Capture("copy-original");
    var tickerValue = builder.GetVisualDescendants().OfType<SelectableTextBlock>()
        .Single(t => t.IsEffectivelyVisible && t.Text == "TEST02");
    Check(tickerValue.Focus() && CopySelection(all: true) == "TEST02", "copy a condition value without its check mark");
    Click("Копировать исходное значение");
    Check(ClipboardText() == "1377", "copy button uses the original value regardless of the focused field");
    draftValue.Text = "";
    Wait(() => Preview()?.ResponseSteps.Count == 0);
    CheckEmptyReplacement();
    Click("Отмена");
    Wait(() => Preview()?.BeforeResponse != null);
    Click("Заголовки");
    owner.UpdateLayout();
    Click("Удалить заголовок Content-Type [1]");
    Wait(() => Preview()?.ResponseSteps.Count == 1);
    Click("Добавить изменение");
    Wait(() => !builder.Adding && Preview()?.ResponseSteps.Count == 1);
    var removal = new ScriptRule { Format = ScriptRule.BuilderFormat };
    builder.Apply(removal);
    Check(removal.RequestSteps.Count == 0 && removal.ResponseSteps.Single() is
        { Target: BuilderTarget.Header, Name: "Content-Type", Operation: BuilderOperation.Remove, Occurrence: 1 } &&
        !Preview()!.Response!.Headers.Any(h => h.Name == "Content-Type"), "confirm removes only the response header");
    Click("Убрать образец");
    Wait(() => !builder.HasSample);
    var addMenu = (MenuFlyout)Find<Button>("Добавить подмену").Flyout!;
    addMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Удалить заголовок запроса"))
        .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    Find<TextBox>("Имя поля").Text = "X-Tag";
    Check(Find<Button>("Добавить изменение").IsEnabled, "manual removal needs only a header name");
    Click("Добавить изменение");
    builder.Apply(removal);
    Check(removal.RequestSteps.Single() is { Name: "X-Tag", Operation: BuilderOperation.Remove, Occurrence: 0 } &&
        removal.ResponseSteps.Count == 1, "manual removal targets all occurrences on the chosen side without a sample");
    Call(owner, "CloseWorkspace", editor);
    // Keep the editor usable when the list is longer than its own viewport.
    var many = new ScriptRule { Name = "Портфель по инструментам", Format = ScriptRule.BuilderFormat, Pattern = portfolio.Request.Url };
    var instruments = Enumerable.Range(1, 30).Select(i => new
    {
        Instrument = new { Ticker = $"TEST{i:00}", LotSize = 10 },
        AccountId = i % 2 + 7310021, MarketValue = 100 + i, Quantity = i
    }).ToArray();
    portfolio.Response.Text = System.Text.Json.JsonSerializer.Serialize(instruments);
    foreach (var item in instruments)
    {
        many.ResponseSteps.Add(new BuilderStep
        {
            Name = "[*].MarketValue", Target = BuilderTarget.Json, Value = (item.MarketValue * 2).ToString(),
            ValueType = "Number", Mode = BuilderMode.All,
            Conditions = [new() { Source = BuilderSource.Item, Name = "Instrument.Ticker", Value = item.Instrument.Ticker }]
        });
    }
    engine.Save(new() { Scripts = [many] });
    Call(owner, "OpenScriptEditor", many, portfolio);
    editor = Field<Control>(owner, "activeWorkspace");
    builder = editor.GetVisualDescendants().OfType<ScriptBuilderEditor>().Single();
    Wait(() => Preview()?.ResponseSteps.Count == 30);
    history = Field<ScrollViewer>(builder, "changeList");
    owner.UpdateLayout();
    Check(history.Bounds.Height == historyHeight && history.Extent.Height > history.Viewport.Height,
        "30 changes scroll inside the same list area as four");
    Find<TextBox>("Поиск подмен").Text = "TEST30";
    Click("30. Изменить MarketValue");
    Wait(() => Preview()?.ResponseSteps[29].FirstItemIndex == 29);
    Check(Field<BuilderField?>(builder, "selectedField")?.Name == "[29].MarketValue",
        "searching for a nested condition selects the corresponding record");
    Click("Показать выбранную подмену в списке");
    Wait(() => history.Offset.Y > 0);
    Capture("long-list");
    Call(owner, "CloseWorkspace", editor);
    OpenAccounts(null);
    Check(Preview()?.BeforeResponse?.Text.Contains("9330553") == true, "account example loaded");
    Capture("empty");
    SelectAccountField("FreeInstrumentAmount");
    Click("Изменить");
    Find<TextBox>("На какое значение").Text = "100000";
    Wait(() => Preview() != null);
    Capture("accounts-choose");
    Check(!Find<Button>("Добавить изменение").IsEnabled && !Find<Button>("Сохранить").IsEnabled &&
        Preview()!.ResponseSteps.Count == 0, "cannot silently save a positional edit");
    Click("Где AccountId = 9330553");
    Wait(() => Preview()?.ResponseSteps.SingleOrDefault()?.ChangedCount == 1);
    Click("Добавить изменение");
    Wait(() => Preview()?.ResponseSteps.SingleOrDefault()?.FirstItemIndex == 2);
    Capture("accounts");
    Check(Find<Button>("1. Изменить FreeInstrumentAmount").IsEffectivelyVisible, "added change appears in list");
    Click("1. Изменить FreeInstrumentAmount");
    Wait(() => Preview()?.ResponseSteps.SingleOrDefault()?.FirstItemIndex == 2);
    var labels = editor.GetVisualDescendants().OfType<TextBlock>().Where(c => c.IsEffectivelyVisible)
        .Select(c => c.Text ?? "").ToArray();
    Check(new[] { "Изменить FreeInstrumentAmount", "В образце", "Новое значение", "Условия", "К образцу" }.All(labels.Contains) &&
        labels.All(s => !s.Contains("шаг", StringComparison.OrdinalIgnoreCase)), "builder describes changes in plain language");
    Click("Сохранить");
    var byId = engine.Read().Scripts.Single(x => x.Pattern == accounts.Request.Url);
    Check(byId.ResponseSteps.Single() is { Name: "[*].FreeInstrumentAmount", Conditions: [
        { Source: BuilderSource.Item, Name: "AccountId", Value: "9330553", ValueType: "Number" }] },
        "clicking the suggested ID saves a record-relative condition");
    PickTargetField("Content-Type");
    Wait(() => owner.OwnedWindows.Any(w => w.Title == "Сменить поле"));
    var warning = owner.OwnedWindows.Single(w => w.Title == "Сменить поле");
    warning.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Отмена"))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => !owner.OwnedWindows.Contains(warning));
    Check(Preview()?.ResponseSteps.Single() is { FirstItemIndex: 2, Checks.Count: 1 } &&
        Find<TextBox>("На какое значение").Text == "100000", "canceling the scope warning preserves the record condition and value");
    Click("Добавить условие");
    Wait(() => owner.OwnedWindows.Any(w => w.Title == "Выбрать поле этой записи"));
    var picker = owner.OwnedWindows.Single(w => w.Title == "Выбрать поле этой записи");
    var candidates = picker.GetVisualDescendants().OfType<ListBox>().Single();
    var choices = candidates.Items.Cast<BuilderField>().ToArray();
    Check(choices.Count(f => f.Name == "AccountId") == 1 && choices.All(f => !f.Name.Contains('[')),
        "picker only offers fields in the matched record");
    candidates.SelectedItem = choices.Single(f => f.Name == "Currency");
    picker.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Выбрать"))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => Preview()?.ResponseSteps[0].Checks.Count == 2);
    Check(Preview()!.ResponseSteps[0].Checks.All(c => c.Passed == true), "both record conditions use one account");
    Capture("accounts-two");
    Click("Отменить изменения");
    Wait(() => Preview()?.ResponseSteps[0].Checks.Count == 1);
    SelectAccountField("FreeInstrumentAmount");
    Click("Добавить изменение");
    SelectAccountField("AccountId");
    Click("В условие");
    Find<TextBox>("На какое значение").Text = "70";
    Wait(() => Preview()?.ResponseSteps.Count == 2);
    Check(Preview()!.ResponseSteps[1] is { ChangedCount: 1, Before: "100000", After: "70" } &&
        Find<TextBox>("Значение условия").Text == "9330553", "adding a sibling from the tree automatically binds it to the record");
    Click("Отмена");
    Call(owner, "CloseWorkspace", editor);
    byId.ResponseSteps[0].Name = "[2].FreeInstrumentAmount";
    var oldCheck = byId.ResponseSteps[0].Conditions[0];
    oldCheck.Name = "[2].AccountId";
    oldCheck.Source = BuilderSource.Message;
    engine.Save(new() { Scripts = [byId] });
    OpenAccounts(byId);
    Capture("accounts-legacy");
    Click("Искать по AccountId вместо позиции");
    Wait(() => Preview()?.ResponseSteps.SingleOrDefault()?.MatchedCount == 1);
    Click("Сохранить");
    Check(engine.Read().Scripts.Single().ResponseSteps[0].Conditions[0].Source == BuilderSource.Item,
        "existing indexed rule only changes on explicit conversion");
    Call(owner, "CloseWorkspace", editor);
    ((App)Application.Current!).ApplyTheme("Signal");
    accounts.Response.Text = """[{"AccountId":9330553,"FreeInstrumentAmount":5},{"AccountId":101,"FreeInstrumentAmount":0}]""";
    OpenAccounts(byId);
    Wait(() => Preview()?.ResponseSteps.SingleOrDefault()?.FirstItemIndex == 0);
    Check(Preview()!.Response!.Text.Contains("\"FreeInstrumentAmount\":100000") &&
        Preview()!.ResponseSteps[0].Before == "5", "reopened script follows the account to another position");
    Capture("accounts-reordered");
    owner.Width = 830;
    owner.Height = 480;
    Wait(() => builder.Bounds.Width < 830 && Field<Button>(builder,"quickAdd").IsEffectivelyVisible);
    Capture("accounts-small");
    Call(owner, "CloseWorkspace", editor);
    owner.Width = 1360;
    owner.Height = 820;
    Wait(() => owner.ClientSize.Width > 830 && owner.ClientSize.Height > 480);
    ((App)Application.Current!).ApplyTheme("Paper");
    string longValue = new string('A', 240) + "\nВторая строка";
    accounts.Request.Url = "https://api.example.com/v1/accounts/list?mode=1";
    accounts.Response.Text = System.Text.Json.JsonSerializer.Serialize(Enumerable.Range(0, 90).Select(i =>
        new { AccountId = 10802743 + i, Name = $"SPBFUT{i:00000}", CustomName = (string?)null, Currency = "RUB",
            Active = true, Balance = i * 10, Description = longValue }));
    OpenAccounts(null);
    void SelectFirst(string name)
    {
        tree.SelectedItem = tree.Items.Cast<object>().Single(x => x.ToString()!.Contains("Name = [0]" + name + ","));
        owner.UpdateLayout();
    }
    string? ClipboardText()
    {
        var read = owner.Clipboard!.TryGetTextAsync();
        Wait(() => read.IsCompleted);
        return read.Result;
    }
    SelectFirst(".Description");
    tree.ScrollIntoView(tree.SelectedItem!);
    Wait(() => tree.ContainerFromIndex(tree.SelectedIndex) is ListBoxItem { Bounds.Width: > 0 });
    var selected = (ListBoxItem)tree.ContainerFromIndex(tree.SelectedIndex)!;
    selected.Focus();
    Wait(() => tree.IsKeyboardFocusWithin);
    var copied = CopySelection();
    Check(copied?.ReplaceLineEndings("\n") == longValue, $"copy full multiline text from the sample with the keyboard ({copied?.Length} characters)");
    var menu = selected.GetVisualDescendants().OfType<Grid>().Single(g => g.ContextMenu != null).ContextMenu!;
    menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Копировать путь")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    Check(ClipboardText() == "[0].Description", "copy a path from the tree context menu");
    Click("Изменить");
    Wait(() => Preview() != null);
    var description = Find<SelectableTextBlock>("Исходное значение");
    Check(description.Focus() && CopySelection(all: true)?.ReplaceLineEndings("\n") == longValue,
        "the full multiline value can be selected and copied even when visually truncated");
    Click("Отмена");
    Wait(() => Preview() != null);
    SelectFirst(".CustomName");
    Click("Копировать значение");
    Check(ClipboardText() == "null", "copy JSON null");
    SelectFirst("");
    Click("Копировать значение");
    Wait(() => ClipboardText()?.StartsWith('{') == true);
    Check(System.Text.Json.Nodes.JsonNode.Parse(ClipboardText()!)!["AccountId"]!.GetValue<int>() == 10802743,
        "copy a whole JSON object instead of its row count");
    SelectFirst(".Name");
    Click("Изменить");
    Find<ComboBox>("Тип нового значения").SelectedItem = "null";
    Click("Где AccountId = 10802743");
    Wait(() => Preview()?.ResponseSteps.SingleOrDefault() is { ChangedCount: 1, After: "null" });
    Find<TextBox>("На какое значение").Text = "SPBFUT11111";
    Wait(() => Preview()?.ResponseSteps.SingleOrDefault()?.After == "SPBFUT11111");
    SelectFirst(".CustomName");
    Click("В условие");
    Wait(() => Preview()?.ResponseSteps[0].Checks.Count == 2);
    Click("Добавить изменение");
    Wait(() => Preview()?.ResponseSteps[0].ChangedCount == 1);
    Capture("null-condition");
    Click("1. Изменить Name");
    Wait(() => Preview()?.ResponseSteps.SingleOrDefault()?.ChangedCount == 1);
    T LastNamed<T>(string name) where T : Control => builder.GetVisualDescendants().OfType<T>()
        .Last(x => x.IsEffectivelyVisible && AutomationProperties.GetName(x) == name);
    var expected = LastNamed<TextBox>("Значение условия");
    Check(expected.IsEnabled && Equals(LastNamed<ComboBox>("Тип условия").SelectedItem, "null"),
        "null condition has an editable value and a visible type");
    expected.Text = "null";
    Wait(() => Preview()?.ResponseSteps[0].Status == "Пропущено");
    Check(Equals(LastNamed<ComboBox>("Тип условия").SelectedItem, "Текст"), "literal null text is different from JSON null");
    LastNamed<ComboBox>("Тип условия").SelectedItem = "null";
    Wait(() => Preview()?.ResponseSteps[0].ChangedCount == 1);
    SelectFirst(".CustomName");
    Click("Изменить");
    var replacement = Find<TextBox>("На какое значение");
    Check(replacement.IsEnabled && replacement.Text == "", "editable replacement for a null field");
    replacement.Text = "Основной счёт";
    Click("Где AccountId = 10802743");
    Wait(() => Preview()?.ResponseSteps.Count == 2 && Preview()!.ResponseSteps[1].ChangedCount == 1);
    Capture("null-value");
    Find<ComboBox>("Тип нового значения").SelectedItem = "Число";
    Find<TextBox>("На какое значение").Text = "42";
    Wait(() => Preview()?.ResponseSteps.Count == 2 && Preview()!.ResponseSteps[1].After == "42");
    Find<ComboBox>("Тип нового значения").SelectedItem = "null";
    Wait(() => Preview()?.ResponseSteps.Count == 2 && Preview()!.ResponseSteps[1].Status == "Без изменений");
    Find<TextBox>("На какое значение").Text = "Основной счёт";
    Click("Добавить изменение");
    Wait(() => Preview()?.ResponseSteps.Count == 2 && Preview()!.ResponseSteps[1].ChangedCount == 1);
    Click("Сохранить");
    var stored = engine.Read().Scripts.Single(r => r.Pattern == accounts.Request.Url);
    Check(stored.ResponseSteps[0].Conditions[1].ValueType == "Null" &&
        stored.ResponseSteps[1] is { ValueType: "String", Value: "Основной счёт" },
        "save a null comparison and an independent replacement of a null field");
    Capture("changes");
    Call(owner, "CloseWorkspace", editor);
    stored.RequestSteps = [new() { Target = BuilderTarget.Host, Value = "test.example.com" },
        new() { Target = BuilderTarget.Query, Name = "mode", Value = "2" }];
    engine.Save(new() { Scripts = [stored] });
    Call(owner, "OpenScriptEditor", stored, accounts);
    editor = Field<Control>(owner, "activeWorkspace");
    builder = editor.GetVisualDescendants().OfType<ScriptBuilderEditor>().Single();
    Wait(() => builder.HasSample);
    Click("В JavaScript…");
    Wait(() => Field<Control>(owner, "activeWorkspace") != editor);
    editor = Field<Control>(owner, "activeWorkspace");
    Wait(() => editor.GetVisualDescendants().OfType<ComboBox>().Any(c => Equals(c.SelectedItem, ScriptRule.NativeFormat)));
    Check(engine.Read().Scripts.Count == 1 && Find<Button>("Сохранить").IsEnabled, "export opens a separate unsaved JS draft");
    var requestEditor = editor.GetVisualDescendants().OfType<ToolTextEditor>().Single(control =>
        control.IsEffectivelyVisible && AutomationProperties.GetName(control) == "Код обработчика запроса");
    requestEditor.Text = requestEditor.Text.Replace("test.example.com", "edited.example.com");
    Click("Сохранить");
    var javascript = engine.Read().Scripts.Single(s => s.Format == ScriptRule.NativeFormat);
    Check(!javascript.Enabled && javascript.RequestCode.Contains("message.path =") && javascript.ResponseCode.Contains("AccountId") &&
        javascript.ResponseCode.Contains("item.CustomName =") && !javascript.ResponseCode.Contains("applyChanges") &&
        javascript.RequestCode.Contains("edited.example.com"), "save exported query, item conditions and edited JavaScript host");
    Call(owner, "CloseWorkspace", editor);
    Call(owner, "OpenScriptEditor", javascript, accounts);
    editor = Field<Control>(owner, "activeWorkspace");
    Wait(() => editor.GetVisualDescendants().OfType<ComboBox>().Any(c => Equals(c.SelectedItem, ScriptRule.NativeFormat)));
    Click("Пробный запуск…");
    Wait(() => owner.OwnedWindows.Any(w => w.Title == "Пробный запуск скрипта"));
    var trial = owner.OwnedWindows.Single(w => w.Title == "Пробный запуск скрипта");
    trial.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Выполнить"))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => trial.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "Пробный запуск завершён."));
    Check(trial.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.Contains("edited.example.com/v1/accounts/list?mode=2") == true),
        "reopened script uses a new host without a second export");
    trial.Close();
}

static void CheckExampleInsertion(MainWindow owner, Exchange entry)
{
    Call(owner, "OpenScriptEditor", null, entry);
    var editor = owner.GetVisualDescendants().OfType<ScriptRuleEditor>().Single();
    var format = editor.GetVisualDescendants().OfType<ComboBox>().Single(box => AutomationProperties.GetName(box) == "Формат скрипта");
    Check(Equals(format.SelectedItem, "Конструктор"), "new script opens builder");
    format.SelectedItem = ScriptRule.NativeFormat;
    static ToolTextEditor Code(Control view, string title) => view.GetVisualDescendants().OfType<ToolTextEditor>()
        .Single(control => AutomationProperties.GetName(control) == title);
    var request = Code(editor, "Код обработчика запроса");
    var response = Code(editor, "Код обработчика ответа");
    const string userCode = "console.log('мой код');\n";
    request.Text = "// исходный запрос";
    response.Text = userCode;
    response.CaretOffset = userCode.Length;
    int savedRules = Field<TraceSession>(owner, "session").Rules.Read().Scripts.Count;
    Window Examples()
    {
        Click(editor, "Примеры…");
        Wait(() => owner.OwnedWindows.Any(window => window.Title == "Примеры скриптов"));
        return owner.OwnedWindows.Single(window => window.Title == "Примеры скриптов");
    }
    static void Click(Control control, string label) =>
        control.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, label) || AutomationProperties.GetName(button) == label)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    var dialog = Examples();
    var choices = dialog.GetVisualDescendants().OfType<ComboBox>().Single();
    choices.SelectedIndex = 1;
    Check(dialog.GetVisualDescendants().OfType<ToolTextEditor>().Single().Text == ScriptExamples.All[1].NativeCode,
        "example dialog previews the selected code");
    Click(dialog, "Вставить");
    Wait(() => response.IsEffectivelyVisible && response.Text.Contains("JSON.parse"));
    Check(response.Text.StartsWith(userCode) && request.Text == "// исходный запрос", "insertion targets the response and preserves existing text");
    response.Undo();
    Check(response.Text == userCode, "one undo restores the entire original draft");
    dialog = Examples();
    Click(dialog, "Отмена");
    Wait(() => !owner.OwnedWindows.Contains(dialog));
    Check(request.Text == "// исходный запрос" && response.Text == userCode &&
        Field<TraceSession>(owner, "session").Rules.Read().Scripts.Count == savedRules, "cancel and insertion keep the rule unsaved");
    format.SelectedItem = "JavaScript Hooks";
    var original = Code(editor, "Код скрипта JavaScript Hooks");
    const string hook = """function onResponse(context, url, request, response) { response.headers["X-Original"] = "yes"; return response; }""";
    original.Text = hook;
    foreach (int caret in new[] { hook.IndexOf("return", StringComparison.Ordinal), hook.Length })
    {
        original.CaretOffset = caret;
        dialog = Examples();
        dialog.GetVisualDescendants().OfType<ComboBox>().Single().SelectedIndex = 2;
        Click(dialog, "Открыть в новом черновике");
        Wait(() => Field<Control>(owner, "activeWorkspace") is ScriptRuleEditor fresh && fresh != editor);
        var draft = Field<ScriptRuleEditor>(owner, "activeWorkspace");
        var code = Code(draft, "Код скрипта JavaScript Hooks");
        Check(original.Text == hook && code.Text == ScriptExamples.All[2].CompatibleCode, "separate draft preserves occupied Proxyman handler");
        var capture = ToolScriptPreview.Capture(entry);
        ScriptPreview Run(string script) => Task.Run(() => RuleEngine.PreviewScriptAsync(new ScriptRule {
            Format = ScriptRule.HooksFormat, ProxymanCode = script, ProxymanRequest = false, ProxymanResponse = true
        }, capture.Request, capture.Response, default)).GetAwaiter().GetResult();
        Check(Run(original.Text).Response.Headers.Contains(new Header("X-Original", "yes")) &&
            Run(code.Text).Log.Any(line => line.Contains("503")) && Field<TraceSession>(owner, "session").Rules.Read().Scripts.Count == savedRules,
            "both Proxyman drafts execute their own handler while remaining unsaved");
        Click(draft, "Закрыть");
        Wait(() => Field<Control>(owner, "activeWorkspace") == editor);
    }
}

static void CheckJournalAutoScrollSelection(MainWindow owner, string? screenshots = null)
{
    var session = Field<TraceSession>(owner, "session");
    session.Clear();
    Call(owner, "RefreshJournal");
    var journal = owner.FindControl<DataGrid>("Journal")!;
    var autoScroll = owner.FindControl<CheckBox>("AutoScroll")!;
    autoScroll.IsChecked = true;
    var bar = owner.FindControl<Border>("JournalSelectionBar")!;
    var title = owner.FindControl<TextBlock>("ExchangeTitle")!;
    var started = DateTimeOffset.Now;

    var pending = owner.FindControl<Button>("NewJournalRows")!;
    void AddRows(int first, int count, string host = "journal-autoscroll.test")
    {
        session.Import(Enumerable.Range(first, count).Select(number => new JournalImport.Entry(
            new Packet { Url = $"https://{host}/{number}" },
            new Packet { Status = 200 }, started.AddSeconds(number), 0)));
        Call(owner, "RefreshJournal");
        owner.UpdateLayout();
    }

    DataGridRow? DisplayedRow(Exchange entry) => journal.GetVisualDescendants().OfType<DataGridRow>()
        .FirstOrDefault(row => row.IsEffectivelyVisible && ReferenceEquals(row.DataContext, entry));

    AddRows(1, 50);
    var entries = journal.ItemsSource.Cast<Exchange>().ToArray();
    var first = entries[1];
    var second = entries[3];
    journal.ScrollIntoView(first, null);
    journal.SelectedItem = first;
    owner.UpdateLayout();
    Check(DisplayedRow(first) is { IsSelected: true }, "the chosen journal row is highlighted");

    AddRows(51, 2);
    Check(ReferenceEquals(journal.SelectedItem, first) && DisplayedRow(first) is { IsSelected: true }
        && title.Text == $"#{first.Id}", "autoscroll retains the single selected row and its inspector");

    journal.SelectedItems.Add(second);
    AddRows(53, 50);
    Check(DisplayedRow(first) == null, "autoscroll returns to the newest rows");
    Check(journal.SelectedItems.Count == 2 && journal.SelectedItems.Contains(first)
        && journal.SelectedItems.Contains(second) && bar.IsVisible && title.Text == $"#{first.Id}",
        "autoscroll retains both selected entries and their actions after the rows scroll out of view");

    journal.ScrollIntoView(second, null);
    owner.UpdateLayout();
    Check(DisplayedRow(first) is { IsSelected: true } && DisplayedRow(second) is { IsSelected: true },
        "selected rows are highlighted when scrolled back into view");

    var viewport = journal.GetVisualDescendants().OfType<DataGridRowsPresenter>().Single();
    (long Id, double Y)[] VisibleRows() => viewport.Children.OfType<DataGridRow>()
        .Where(r => r.IsVisible && r.DataContext is Exchange)
        .Select(r => (Id: ((Exchange)r.DataContext!).Id, Y: r.TranslatePoint(default, viewport)!.Value.Y, r.Bounds.Height))
        .Where(r => r.Y < viewport.Bounds.Height && r.Y + r.Height > 0)
        .OrderBy(r => r.Y).Select(r => (r.Id, r.Y)).ToArray();

    autoScroll.IsChecked = false;
    journal.SelectedItems.Clear();
    journal.ScrollIntoView(journal.ItemsSource.Cast<Exchange>().First(), null);
    owner.UpdateLayout();
    var top = VisibleRows();
    AddRows(103, 1);
    Check(top.Length > 1 && VisibleRows().SequenceEqual(top) && journal.SelectedItem == null,
        "auto-scroll off keeps the same rows at the top without a selection");
    Check(pending.IsVisible && pending.Content is "↑  1 новая запись", "one hidden request shows the jump button");

    var newest = journal.ItemsSource.Cast<Exchange>().First();
    journal.ScrollIntoView(newest, null);
    journal.SelectedItem = newest;
    owner.UpdateLayout();
    Check(!pending.IsVisible, "scrolling to the newest row manually clears the button");
    top = VisibleRows();
    AddRows(104, 5);
    AddRows(109, 50);
    Check(top[0].Id == newest.Id && VisibleRows().SequenceEqual(top) && journal.SelectedItem == newest &&
        title.Text == $"#{newest.Id}", "new batches keep the top row, selection and inspector stationary");
    Check(pending.IsVisible && pending.Content is "↑  55 новых записей", "hidden batches accumulate above the selection");
    Wait(() => pending.Opacity == 0.88);
    if (screenshots != null)
    {
        Directory.CreateDirectory(screenshots);
        var app = (App)Application.Current!;
        string original = app.CurrentThemeKey;
        foreach (var theme in new[] { "Paper", "Midnight", "Harbor" })
        {
            app.ApplyTheme(theme);
            owner.UpdateLayout();
            using var frame = owner.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(screenshots, $"journal-new-{theme}.png"));
        }
        app.ApplyTheme(original);
        owner.UpdateLayout();
    }

    var point = viewport.TranslatePoint(new Point(120, 50), owner)!.Value;
    owner.MouseWheel(point, new Vector(0, -1), RawInputModifiers.None);
    owner.UpdateLayout();
    var manual = VisibleRows();
    AddRows(159, 2);
    Check(!manual.SequenceEqual(top) && VisibleRows().SequenceEqual(manual),
        "manual scrolling remains available and keeps the partial row offset on arrival");
    autoScroll.IsChecked = true;
    Check(!pending.IsVisible, "enabling auto-scroll dismisses the new row count");
    AddRows(161, 1);
    Check(VisibleRows()[0].Id == journal.ItemsSource.Cast<Exchange>().First().Id && journal.SelectedItem == newest,
        "re-enabling auto-scroll follows new traffic without changing the selection");

    session.Clear();
    Call(owner, "RefreshJournal");
    autoScroll.IsChecked = false;
    AddRows(162, 1);
    AddRows(163, 1);
    AddRows(164, 2);
    Check(VisibleRows().Length == 4 && !pending.IsVisible && VisibleRows()[0].Id == journal.ItemsSource.Cast<Exchange>().First().Id,
        "after clear, successive batches fill unused space with the newest request first");
    var oldest = journal.ItemsSource.Cast<Exchange>().Last();
    AddRows(166, 50);
    var filled = VisibleRows();
    Check(filled.Length > 4 && filled[^1].Id == oldest.Id && pending.IsVisible &&
        pending.Content is string text && text.StartsWith($"↑  {54 - filled.Length} "),
        "an overflowing batch fills the grid and counts only rows above the viewport");
    journal.SelectedItem = oldest;
    owner.UpdateLayout();
    pending.Focus();
    owner.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
    owner.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
    owner.UpdateLayout();
    Check(!pending.IsVisible && autoScroll.IsChecked == false && journal.SelectedItem == oldest &&
        VisibleRows()[0].Id == journal.ItemsSource.Cast<Exchange>().First().Id,
        "jumping to new requests preserves selection and leaves auto-scroll off");
    var search = owner.FindControl<TextBox>("UrlSearch")!;
    var beforeSearch = journal.ItemsSource;
    search.Text = "journal-autoscroll.test";
    Wait(() => journal.ItemsSource != beforeSearch);
    owner.UpdateLayout();
    AddRows(216, 1, "other.test");
    AddRows(217, 2);
    Check(pending.IsVisible && pending.Content is "↑  2 новые записи", "only matching requests count");
    session.Clear();
    Call(owner, "RefreshJournal");
    owner.UpdateLayout();
    Check(!pending.IsVisible, "clear also resets the new request count");
    beforeSearch = journal.ItemsSource;
    search.Text = "";
    Wait(() => journal.ItemsSource != beforeSearch);
    AddRows(219, 1);
    AddRows(220, 1);
    int capacity = (int)Math.Ceiling(viewport.Bounds.Height / VisibleRows()[1].Y);
    for (int i = 2; i < capacity; i++) AddRows(219 + i, 1);
    var stationary = VisibleRows();
    Check(stationary.Length == capacity && stationary[0].Y == 0 && !pending.IsVisible,
        "single arrivals fill the journal before the new request button appears");
    for (int i = 0; i < 4; i++) AddRows(219 + capacity + i, 1);
    Check(VisibleRows().SequenceEqual(stationary) && pending.IsVisible && pending.Content is "↑  4 новые записи",
        "single arrivals preserve the filled page and count each hidden request");
    var click = pending.TranslatePoint(new Point(pending.Bounds.Width / 2, pending.Bounds.Height / 2), owner)!.Value;
    owner.MouseDown(click, MouseButton.Left);
    owner.MouseUp(click, MouseButton.Left);
    owner.UpdateLayout();
    Check(!pending.IsVisible && VisibleRows()[0].Id == journal.ItemsSource.Cast<Exchange>().First().Id,
        "clicking the counter shows the newest request");
    autoScroll.IsChecked = true;

    var inspector = owner.FindControl<Grid>("Inspector")!;
    journal.SelectedItem = journal.ItemsSource.Cast<Exchange>().First();
    owner.UpdateLayout();
    Check(inspector.IsVisible, "selecting a request opens the inspector");
    Call(owner, "ClearJournalSelection", null, new RoutedEventArgs());
    owner.UpdateLayout();
    Check(!inspector.IsVisible && journal.SelectedItem == null, "closing details clears the selection");
    AddRows(223 + capacity, 1);
    Check(journal.SelectedItem == null && !inspector.IsVisible, "a new request leaves closed details hidden");
    AddRows(224 + capacity, capacity);
    var latest = journal.ItemsSource.Cast<Exchange>().First();
    Check(VisibleRows()[0].Id == latest.Id && journal.SelectedItems.Count == 0 && !inspector.IsVisible,
        "autoscroll follows incoming requests without reopening closed details");
    journal.SelectedItem = latest;
    owner.UpdateLayout();
    Check(inspector.IsVisible && title.Text == $"#{latest.Id}", "explicit selection reopens the inspector");

    session.Clear();
    Call(owner, "RefreshJournal");
    AddRows(1, 2, "isfavorite.test");
    AddRows(3, 1, "other.test");
    journal.CollectionView.SortDescriptions.Add(Avalonia.Collections.DataGridSortDescription.FromPath(
        nameof(Exchange.Started), System.ComponentModel.ListSortDirection.Ascending));
    Call(owner, "AddJournalCondition", new JournalFilters.JournalCondition("", "URL", "содержит", "isfavorite", false));
    owner.UpdateLayout();
    var match = journal.ItemsSource.Cast<Exchange>().Last();
    journal.SelectedItem = match;
    Call(owner, "ClearJournalSelection", null, new RoutedEventArgs());
    owner.UpdateLayout();

    void ToggleCondition(string action)
    {
        var eye = owner.FindControl<StackPanel>("FilterTags")!.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button)?.StartsWith(action) == true);
        eye.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        owner.UpdateLayout();
    }

    void Search(string query)
    {
        var previous = journal.ItemsSource;
        if (query.Length == 0) owner.FindControl<Button>("ClearUrlSearchButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        else search.Text = query;
        Wait(() => journal.ItemsSource != previous);
        owner.UpdateLayout();
    }

    bool ClosedWithRows(int count) => !inspector.IsVisible && journal.SelectedItems.Count == 0 &&
        journal.ItemsSource.Cast<Exchange>().Count() == count && journal.CollectionView.SortDescriptions.Count == 1;
    Check(ClosedWithRows(3), "sorted journal starts with closed details and a paused condition");
    ToggleCondition("Возобновить");
    Check(ClosedWithRows(2), "enabling a condition keeps sorted journal details closed");
    ToggleCondition("Приостановить");
    Check(ClosedWithRows(3), "pausing a condition keeps sorted journal details closed");
    autoScroll.IsChecked = false;
    Search("isfavorite");
    Check(ClosedWithRows(2), "typing a search keeps sorted journal details closed");
    Search("");
    Check(ClosedWithRows(3), "clearing a search keeps sorted journal details closed");
    journal.SelectedItem = match;
    Search("isfavorite");
    Check(journal.SelectedItem == match && journal.SelectedItems.Count == 1 && title.Text == $"#{match.Id}" && inspector.IsVisible,
        "filtering a sorted journal keeps only the manually selected matching request");
    Search("other.test");
    Check(ClosedWithRows(1), "filtering out the selected request closes details without selecting another row");
    Search("");
    Check(ClosedWithRows(3), "clearing the search does not restore an excluded selection");
    Call(owner, "ClearSimpleFilters", null, new RoutedEventArgs());
    journal.CollectionView.SortDescriptions.Clear();
    autoScroll.IsChecked = true;
}

static void CheckReproductionSteps(MainWindow owner)
{
    const string fullExport = "Экспорт всего журнала в HAR…";
    const string stepExport = "Экспорт шага в HAR…";
    const string filterDialogTitle = "Фильтры журнала";
    const string selectedHost = "EXAMPLE.test";
    var session = Field<TraceSession>(owner, "session");
    var journal = owner.FindControl<DataGrid>("Journal")!;
    var search = owner.FindControl<TextBox>("UrlSearch")!;
    var stepButton = owner.FindControl<Button>("ReproductionStepsButton")!;
    var export = owner.FindControl<Button>("ExportReproductionStepButton")!;
    var fileExport = owner.FindControl<MenuItem>("ExportHarMenu")!;
    var close = owner.FindControl<Button>("CloseReproductionStepButton")!;
    var finish = owner.FindControl<Button>("FinishReproductionStepButton")!;
    var cancel = owner.FindControl<Button>("CancelReproductionStepButton")!;
    var filterButton = owner.FindControl<Button>("FilterButton")!;
    bool Dimmed() => owner.GetVisualDescendants().OfType<ModalScrim>().Any();
    var nativeMenu = NativeMenu.GetMenu(owner) ?? owner.CreateNativeCaptionMenu();
    NativeMenuItem NativeItem(string group, string title) => nativeMenu.Items.OfType<NativeMenuItem>()
        .Single(item => item.Header == group).Menu!.Items.OfType<NativeMenuItem>().Single(item => item.Header == title);
    var nativeExport = NativeItem("Файл", fullExport);

    void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    void ChooseCommand(string label, string? scope = null)
    {
        Click(stepButton);
        var menu = (MenuFlyout)Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout(stepButton)!;
        var item = menu.Items.OfType<MenuItem>().Single(control => Equals(control.Header, label));
        if (scope != null)
            item = item.Items.OfType<MenuItem>().Single(control => Equals(control.Header, scope));
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
    }
    Window OpenDialog(string title)
    {
        Wait(() => owner.OwnedWindows.Any(window => window.Title == title));
        return owner.OwnedWindows.Single(window => window.Title == title);
    }
    DateTimeOffset SaveStep(string title)
    {
        var now = DateTimeOffset.UtcNow;
        Wait(() => DateTimeOffset.UtcNow > now.AddMilliseconds(10));
        Click(finish);
        var dialog = OpenDialog("Сохранить шаг воспроизведения");
        var nameEntered = DateTimeOffset.UtcNow;
        dialog.GetVisualDescendants().OfType<TextBox>().Single().Text = title;
        Click(dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Сохранить")));
        Wait(() => close.IsVisible && journal.IsEnabled);
        return nameEntered;
    }
    void PressFilterShortcut()
    {
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        owner.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F,
            KeyModifiers = modifier | KeyModifiers.Shift });
    }
    JournalImport.Entry Entry(string url, DateTimeOffset time) =>
        new(new Packet { Url = url, Method = "GET", Headers = [new("Authorization", "Bearer fixture-secret")] },
            new Packet { Status = 200 }, time, 0);
    Exchange[] Rows() => journal.ItemsSource?.OfType<Exchange>().ToArray() ?? [];

    var hosts = Field<HashSet<string>>(owner, "hosts");
    hosts.Add(selectedHost);
    search.Text = "first-attempt";
    Check(Equals(fileExport.Header, fullExport) && fileExport.IsEnabled, "the File menu labels the full journal export");
    ChooseCommand("Начать шаг", selectedHost);
    Check(finish.IsVisible && cancel.IsVisible, "a single selected host can be chosen from the step submenu");
    var nameEntered = SaveStep("Промокод, попытка 2");
    var saved = session.ReadReproductionSteps().Single();
    Check(saved.Name == "Промокод, попытка 2" && saved.Host == selectedHost && saved.End <= nameEntered,
        "saving records the selected host and freezes the end before editing the name");
    Check(!export.IsVisible && !fileExport.IsEnabled && Equals(fileExport.Header, stepExport) &&
        nativeExport.Header == stepExport && nativeExport.Command?.CanExecute(null) == false &&
        owner.FindControl<TextBlock>("EmptyJournal")!.Text == "За этот шаг запросов не найдено",
        "an empty step disables the scoped HAR command in the File and native menus");
    PressFilterShortcut();
    Check(!filterButton.IsEnabled && !Dimmed() &&
        owner.OwnedWindows.All(window => window.Title != filterDialogTitle),
        "the filter button and shortcut are blocked while a step is open");

    session.Import([
        Entry("https://example.test/first-attempt", saved.Start.AddTicks(-1)),
        Entry("https://example.test/on-start", saved.Start),
        Entry("https://other.test/another-host", saved.Start),
        Entry("https://example.test/on-end", saved.End),
        Entry("https://example.test/late-response", saved.End.AddTicks(-1))]);
    Call(owner, "RefreshJournal");
    Wait(() => Rows().Length == 2 && export.IsVisible);
    Check(Rows().Select(row => row.Path).SequenceEqual(new[] { "/late-response", "/on-start" }),
        "the opened step uses its host and half-open interval for late entries");
    Check(!search.IsEffectivelyEnabled && fileExport.IsEnabled && nativeExport.Command?.CanExecute(null) == true,
        "the opened step suspends the ordinary search and enables HAR export after a row arrives");
    using var archive = new MemoryStream();
    CaptureTools.WriteHar(archive, Rows());
    archive.Position = 0;
    var har = JournalImport.ReadHar(archive).ToArray();
    Check(har.Select(entry => entry.Request.Url).SequenceEqual(Rows().Select(row => row.Request.Url)) &&
        har.All(entry => entry.Request.Headers.Any(header => header.Name == "Authorization" && header.Value == "[REDACTED]")),
        "the visible step rows round-trip through the standard masked HAR export");

    Click(close);
    Wait(() => search.IsEffectivelyEnabled && Rows().Length == 1 && Rows()[0].Path == "/first-attempt");
    Check(Equals(fileExport.Header, fullExport) && nativeExport.Header == fullExport && filterButton.IsEnabled &&
        hosts.SetEquals([selectedHost]),
        "leaving a step restores the full export and the ordinary filters");
    PressFilterShortcut();
    OpenDialog(filterDialogTitle).Close();
    Wait(() => !Dimmed());

    ChooseCommand("Начать шаг", selectedHost);
    Click(cancel);
    Check(session.ReadReproductionSteps().Length == 1 && session.Snapshot().Length == 5 && !finish.IsVisible,
        "cancelling the next draft keeps the saved step and the traffic");
    ChooseCommand("Открыть шаг…");
    var listDialog = OpenDialog("Шаги воспроизведения");
    Click(listDialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Открыть")));
    Wait(() => close.IsVisible && Rows().Length == 2);

    ChooseCommand("Начать шаг", "Все хосты");
    SaveStep("Все хосты, второй шаг");
    var allHosts = session.ReadReproductionSteps().Single(step => step.Name == "Все хосты, второй шаг");
    session.Import([
        Entry("https://example.test/selected-host", allHosts.Start),
        Entry("https://other.test/other-host", allHosts.Start)]);
    Call(owner, "RefreshJournal");
    Wait(() => Rows().Length == 2 && Rows().Any(row => row.Path == "/other-host"));
    Check(allHosts.Host == null && hosts.SetEquals([selectedHost]) &&
        Rows().Select(row => row.Host).ToHashSet().SetEquals(["example.test", "other.test"]) &&
        owner.FindControl<TextBlock>("ReproductionStepScope")!.Text!.Contains("Все хосты", StringComparison.Ordinal),
        "choosing all hosts from the single-host submenu captures both hosts without changing the ordinary selection");
    Console.WriteLine("PASS Avalonia: reproduction step commands, late rows, filters, empty state and HAR");
}

static void CheckJournalSelectionActions(MainWindow owner)
{
    const string host = "selection-actions.test";
    var session = Field<TraceSession>(owner, "session");
    session.Import(Enumerable.Range(1, 2).Select(number => new JournalImport.Entry(
        new Packet { Url = $"https://{host}/{number}" }, new Packet { Status = 200, Text = $"item {number}" },
        DateTimeOffset.Now, 0)));
    Call(owner, "RefreshJournal");
    var journal = owner.FindControl<DataGrid>("Journal")!;
    var bar = owner.FindControl<Border>("JournalSelectionBar")!;
    var rows = journal.ItemsSource.Cast<Exchange>().Where(row => row.Host == host).ToArray();
    journal.SelectedItem = rows[0];
    Check(!bar.IsVisible, "the selection bar is hidden for a single entry");
    journal.SelectedItems.Add(rows[1]);
    var actions = ((StackPanel)bar.Child!).Children.OfType<Button>().ToArray();
    Wait(() => bar.IsEffectivelyVisible && actions[0].Bounds.Width > 0);
    Check(actions.Select(button => button.Content as string).SequenceEqual(["Сравнить", "Удалить", "Экспорт"]),
        "the selection bar shows compare, delete and export in order");

    Check(actions[0].Focus(NavigationMethod.Tab), "the compare button accepts keyboard focus");
    owner.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    owner.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    ExchangeComparison? comparison = null;
    Wait(() => (comparison = Field<Control?>(owner, "activeWorkspace") as ExchangeComparison) is { Left: not null, Right: not null });
    Check(new[] { comparison!.Left!.Id, comparison.Right!.Id }.Order().SequenceEqual(rows.Select(row => row.Id).Order()),
        "the compare button opens both selected journal entries");
    Call(owner, "CloseWorkspace", comparison);
    Wait(() => bar.IsEffectivelyVisible);
    actions[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => !bar.IsVisible && !journal.ItemsSource.Cast<Exchange>().Any(row => row.Host == host));
    Check(!session.Snapshot().Any(row => row.Host == host), "the delete button removes the selected journal entries");
}

static void CheckComparisonInlineChanges(MainWindow owner)
{
    var app = (App)Application.Current!;
    string originalTheme = app.CurrentThemeKey;
    var originalWrap = app.Resources["ToolWordWrap"];
    app.Resources["ToolWordWrap"] = true;
    var compare = new ExchangeComparison(owner);
    var window = new Window { Width = 900, Height = 400, Content = compare };
    string unchanged = string.Concat(Enumerable.Repeat("Одинаковый текст между ссылками. ", 40));
    window.Show();
    try
    {
        compare.AddEntries(new[] { "втб.рф", "www.vtb.ru" }.Select((domain, index) => new Exchange
        {
            Id = index + 1,
            Request = new Packet { Url = "https://example.test/items" },
            Response = new Packet { Status = 200,
                Text = $"{{\"text\":\"https://{domain}/one {unchanged}https://{domain}/two\"}}" }
        }));
        foreach (var (theme, _, _) in App.Themes)
        {
            app.ApplyTheme(theme);
            foreach (string side in new[] { "Removed", "Added" })
            {
                Color background = ResourceColor("Surface"), row = ResourceColor($"Comparison{side}Row");
                Color fragment = ResourceColor($"Comparison{side}Fragment");
                var foregrounds = new[] { "Ink", "JsonKey", "ComparisonJsonString", "JsonNumber", "JsonLiteral", "JsonNull" };
                Check(Contrast(background, row) >= 1.20 && Contrast(row, fragment) >= 1.25 &&
                      Contrast(fragment, ResourceColor("Ink")) >= 4.5 && foregrounds.All(key => Contrast(row, ResourceColor(key)) >= 4.5),
                    $"{theme} {side} row, fragment and text are visually distinct");
            }
        }

        foreach (var (theme, stringColor) in new[] { ("Harbor", "#F7BF8B"), ("Signal", "#F7BF8B"), ("Paper", "#8B401B") })
        {
            app.ApplyTheme(theme);
            compare.UpdatePalette();
            CheckPane("LeftEditor", "втбрф", "ComparisonRemovedFragment", Color.Parse(stringColor));
            CheckPane("RightEditor", "wwwvtbru", "ComparisonAddedFragment", Color.Parse(stringColor));
            foreach (bool soft in new[] { false, true }) CheckPaintedRows(soft);
        }

        Color ResourceColor(string name) => ((ISolidColorBrush)app.Resources[name]!).Color;

        void CheckPaintedRows(bool soft)
        {
            var left = compare.FindControl<DiffText>("LeftEditor")!;
            var right = compare.FindControl<DiffText>("RightEditor")!;
            left.SetAppearance(soft, false);
            right.SetAppearance(soft, false);
            var a = left.TextArea.TextView;
            var b = right.TextArea.TextView;
            Wait(() => a.VisualLinesValid && b.VisualLinesValid && a.VisualLines.Count > 1 && b.VisualLines.Count > 1);
            using var frame = window.CaptureRenderedFrame()!;
            using var encoded = new MemoryStream();
            frame.Save(encoded);
            encoded.Position = 0;
            using var bitmap = SkiaSharp.SKBitmap.Decode(encoded);
            Color Paint(global::AvaloniaEdit.Rendering.TextView view, int index)
            {
                var line = view.VisualLines[index];
                var point = view.TranslatePoint(new Point(view.Bounds.Width - 5, line.VisualTop - view.VerticalOffset + 2), window)!.Value;
                var pixel = bitmap.GetPixel((int)point.X, (int)point.Y);
                return Color.FromRgb(pixel.Red, pixel.Green, pixel.Blue);
            }
            Check(Paint(a, 0) == ResourceColor("Surface") && Paint(b, 0) == ResourceColor("Surface") &&
                  Paint(a, 1) == ResourceColor("ComparisonRemovedRow") && Paint(b, 1) == ResourceColor("ComparisonAddedRow"),
                $"{app.CurrentThemeKey} paints the full changed row in {(soft ? "soft" : "underlined")} mode");
        }

        void CheckPane(string name, string expected, string diffBrush, Color stringColor)
        {
            var editor = compare.FindControl<DiffText>(name)!;
            var view = editor.TextArea.TextView;
            Wait(() => view.VisualLinesValid && view.VisualLines.Any(line =>
                editor.Document.GetText(line.FirstDocumentLine).Contains(unchanged, StringComparison.Ordinal)));
            var line = view.VisualLines.Single(line =>
                editor.Document.GetText(line.FirstDocumentLine).Contains(unchanged, StringComparison.Ordinal));
            var runs = line.TextLines.SelectMany(textLine => textLine.TextRuns).ToArray();
            var prose = runs.Where(run => run.Text.ToString().Contains("Одинаковый", StringComparison.Ordinal)).ToArray();
            Check(prose.Length != 0 && prose.All(run => (run.Properties?.ForegroundBrush as ISolidColorBrush)?.Color == stringColor),
                $"{app.CurrentThemeKey} {name} renders unchanged JSON strings in {stringColor}");
            var palette = App.Palettes[app.CurrentThemeKey];
            var highlights = runs.Where(run => (run.Properties?.BackgroundBrush as ISolidColorBrush)?.Color == ResourceColor(diffBrush) &&
                (run.Properties?.ForegroundBrush as ISolidColorBrush)?.Color == palette["Ink"]);
            string diffText = string.Concat(highlights.Select(run => run.Text.ToString())).Replace(".", "", StringComparison.Ordinal);
            Check(diffText == expected + expected,
                $"{app.CurrentThemeKey} {name} renders the diff colors on both changed domains: expected '{expected + expected}', got '{diffText}'");
        }
    }
    finally
    {
        window.Close();
        compare.Stop();
        app.ApplyTheme(originalTheme);
        app.Resources["ToolWordWrap"] = originalWrap;
    }
}

static void CheckJsonComparisonAlignment(MainWindow owner, bool ignoreOrder)
{
    var resources = Application.Current!.Resources;
    var originalWrap = resources["ToolWordWrap"];
    var originalOptions = owner.ComparisonOptions;
    resources["ToolWordWrap"] = true;
    owner.ComparisonOptions = new(Mode: ignoreOrder ? ComparisonMode.FullText : ComparisonMode.Context, IgnoreJsonOrder: ignoreOrder);
    var comparison = new ExchangeComparison(owner);
    var window = new Window { Width = 1000, Height = 670, Content = comparison };
    string longValue = string.Concat(Enumerable.Repeat("Длинное значение настройки с пробелами. ", 8));
    string context = string.Concat(Enumerable.Range(0, 12).Select(i => $"\"PRESET_{i:D2}\":\"same\","));
    string left = ignoreOrder
        ? """{"entries":{"DEMO":"same","FEATURE":"{\"version\":\"4.7.0\"}","NEXT":"same"}}"""
        : $$$"""{"entries":{"prefix":0,{{{context}}}"DEMO":"same","FEATURE":"{\"note\":\"{{{longValue}}}\"}","NEXT":"same"}}""";
    string right = ignoreOrder
        ? $$$"""{"entries":{"NEXT":"same","FEATURE":"{\"version\":\"4.6.0\",\"note\":\"{{{longValue[..72]}}}\"}","EXTRA":"{{{longValue}}}","CURRENCY":"{{{longValue}}}","DEMO":"same"}}"""
        : $$$"""{"entries":{"prefix":0,{{{context}}}"DEMO":"same","FEATURE":"{\"note\":\"short\"}","NEXT":"same"}}""";
    window.Show();
    try
    {
        comparison.AddEntries(new[] { left, right }.Select((body, index) => new Exchange
        {
            Id = index + 1,
            Request = new Packet { Url = "https://example.test/config" },
            Response = new Packet { Status = 200, Text = body }
        }));
        var a = comparison.FindControl<DiffText>("LeftEditor")!;
        var b = comparison.FindControl<DiffText>("RightEditor")!;
        Wait(() => a.Rows.Any(row => row.RightText?.Contains("\"NEXT\"", StringComparison.Ordinal) == true));
        var changed = a.Rows.Single(row => row.LeftText?.Contains("\"FEATURE\"", StringComparison.Ordinal) == true);
        Check(changed.Changed && changed.RightText?.Contains("\"FEATURE\"", StringComparison.Ordinal) == true,
            "JSON comparison puts changed values of the same key on one row");
        if (ignoreOrder)
        {
            var additions = a.Rows.Where(row => row.RightText?.Contains("\"CURRENCY\"", StringComparison.Ordinal) == true ||
                                                row.RightText?.Contains("\"EXTRA\"", StringComparison.Ordinal) == true).ToArray();
            Check(additions.Length == 2 && additions.All(row => row.LeftText == null),
                "unordered JSON comparison leaves added keys opposite empty cells");
        }
        else
        {
            Check(a.Rows.Any(row => row.IsFold), "ordinary JSON comparison reproduces the collapsed context");
        }

        void CheckPositions()
        {
            var av = a.TextArea.TextView;
            var bv = b.TextArea.TextView;
            int Row(string key) => 1 + a.Rows.ToList().FindIndex(row => row.RightText?.Contains($"\"{key}\"", StringComparison.Ordinal) == true);
            double? Y(global::AvaloniaEdit.Rendering.TextView view, string key) => view.VisualLinesValid
                ? view.VisualLines.FirstOrDefault(line => line.FirstDocumentLine.LineNumber == Row(key))?.VisualTop - view.VerticalOffset : null;
            var keys = new[] { "DEMO", "FEATURE", "NEXT" };
            try
            {
                var longView = ignoreOrder ? bv : av;
                Wait(() => longView.VisualLinesValid && longView.VisualLines.Any(line => line.FirstDocumentLine.LineNumber == Row("FEATURE") && line.TextLines.Count > 1) &&
                    keys.All(key => Math.Abs((Y(av, key) - Y(bv, key)) ?? double.MaxValue) < 1));
            }
            catch (TimeoutException ex)
            {
                string Positions(global::AvaloniaEdit.Rendering.TextView view) => string.Join(", ", view.VisualLines.Select(line =>
                    $"{line.FirstDocumentLine.LineNumber} at {line.VisualTop:F1} ({line.Height:F1}px, {line.TextLines.Count} segments)"));
                throw new InvalidOperationException($"JSON pane rows at widths {av.Bounds.Width}/{bv.Bounds.Width}: {Positions(av)} vs {Positions(bv)}", ex);
            }
        }

        CheckPositions();
        window.Width = 750;
        Wait(() => a.Bounds.Width < 400);
        CheckPositions();
        Check(true, $"{(ignoreOrder ? "Unordered" : "Ordinary")} JSON keys stay aligned after a wrapped value and after resizing both panes");
    }
    finally
    {
        window.Close();
        comparison.Stop();
        resources["ToolWordWrap"] = originalWrap;
        owner.ComparisonOptions = originalOptions;
    }
}

static void CheckInlineComparison(MainWindow owner, string? screenshots = null)
{
    var onboarding = new ComparedLine(1, "setting: " + new string('x', 240) + " / same end", 1, "setting: new value / same end");
    var longChange = InlineComparison.Build([onboarding], default)[onboarding].Single();
    Check(onboarding.LeftText![longChange.LeftStart..longChange.LeftEnd] == new string('x', 240) &&
          onboarding.RightText![longChange.RightStart..longChange.RightEnd] == "new value",
        "large inline replacements highlight the changed span between the common boundaries");

    var changed = new ComparedLine(1, " a b  old", 1, "ab\tnew");
    var highlight = InlineComparison.Build([changed], default, ignoreWhitespace: true)[changed].Single();
    Check(changed.LeftText![highlight.LeftStart..highlight.LeftEnd] == "old" &&
          changed.RightText![highlight.RightStart..highlight.RightEnd] == "new",
        "whitespace is omitted from inline highlights on a changed line");

    var jsonLeft = new Exchange { Response = new Packet { Text = """{"values":["a zz","ab"]}""" } };
    var jsonRight = new Exchange { Response = new Packet { Text = """{"values":["azz","ab"]}""" } };
    foreach (bool formatJson in new[] { false, true })
    {
        var options = new ComparisonViewOptions(FormatJson: formatJson, IgnoreJsonOrder: true, IgnoreWhitespace: true);
        Check(ExchangeDiff.Build(jsonLeft, jsonRight, options, null, default).Rows.All(row => !row.Changed) &&
              ExchangeDiff.Build(jsonLeft, jsonRight, options with { IgnoreWhitespace = false }, null, default).Rows.Any(row => row.Changed),
            $"unordered JSON honors the whitespace option with formatting {formatJson}");
    }

    var originalOptions = owner.ComparisonOptions;
    owner.ComparisonOptions = new();
    var compare = new ExchangeComparison(owner);
    var window = new Window { Width = 1040, Height = 560, Content = compare };
    var context = string.Join('\n', Enumerable.Range(1, 12).Select(i => $"context {i}"));
    string[] bodies = [context + "\nvalue needle old\nstatus  ok\nshared needle", context + "\nvalue needle new\n\nstatus\tok\nshared needle"];
    window.Show();
    try
    {
        compare.AddEntries(bodies.Select((body, index) => new Exchange
        {
            Id = index + 1,
            Request = new Packet { Url = "https://example.test/inline" },
            Response = new Packet { Status = 200, Text = body }
        }));
        var editor = compare.FindControl<DiffText>("InlineEditor")!;
        var left = compare.FindControl<DiffText>("LeftEditor")!;
        var overview = compare.FindControl<DiffOverview>("Overview")!;
        Wait(() => overview.Count > 1);
        var layout = compare.FindControl<RadioButton>("InlineLayout")!;
        var split = compare.FindControl<RadioButton>("SideBySide")!;
        void SelectLayout(RadioButton button, string kind, string label)
        {
            window.UpdateLayout();
            Check(button.Content is IconGlyph icon && icon.Kind == kind && icon.Foreground != null &&
                AutomationProperties.GetName(button) == label && Equals(ToolTip.GetTip(button), label),
                $"comparison layout icon has a tooltip and accessible name: {label}");
            var center = button.TranslatePoint(new Rect(button.Bounds.Size).Center, window)!.Value;
            window.MouseMove(center);
            window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
            Check(button.IsChecked == true && split.IsChecked != layout.IsChecked,
                $"clicking the icon selects only {label}");
            if (screenshots != null)
            {
                window.MouseMove(new Point(20, 200));
                using var frame = window.CaptureRenderedFrame()!;
                frame.Save(Path.Combine(screenshots, $"comparison-{kind}.png"));
            }
        }
        SelectLayout(layout, "OneColumn", "В одну колонку");
        Wait(() => editor.IsEffectivelyVisible && editor.Bounds.Width > window.Bounds.Width * .9 &&
            editor.Text.Contains("value needle new", StringComparison.Ordinal));
        Check(!left.IsEffectivelyVisible && editor.Rows.Any(row => row.IsFold),
            "Inline uses one editor across both panes and keeps collapsed context");
        Check(editor.Text.Contains("value needle old\nvalue needle new", StringComparison.Ordinal) &&
            editor.Text.Split('\n').Count(line => line == "shared needle") == 1,
            "Inline presents each replacement as removal then addition and includes shared text once");
        int oldLine = editor.Text.Split('\n').ToList().IndexOf("value needle old");
        Check(!editor.IsRightRow(oldLine) && editor.IsRightRow(oldLine + 1), "Inline uses the original side for replacement colors and line numbers");

        var whitespace = compare.FindControl<MenuItem>("IgnoreWhitespace")!;
        whitespace.IsChecked = true;
        whitespace.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Wait(() => overview.Count == 1 && editor.Text.Contains("status\tok", StringComparison.Ordinal));
        Check(!editor.Text.Contains("status  ok", StringComparison.Ordinal), "ignoring whitespace hides the replacement for spacing and the added blank line");

        var next = compare.FindControl<Button>("NextDifference")!;
        next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(overview.ActiveOrdinal == 1, "Inline navigates to a replacement as a single logical change");
        compare.FindControl<Button>("InlineSearchButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var pane = compare.FindControl<StackPanel>("InlinePane")!;
        pane.GetVisualDescendants().OfType<TextBox>().Single().Text = "needle";
        Wait(() => pane.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "1 из 3"));
        Check(true, "Inline search finds removed and added text and counts a shared line once");

        SelectLayout(split, "TwoColumns", "В две колонки");
        Wait(() => left.IsEffectivelyVisible && left.Text.Contains("value needle old", StringComparison.Ordinal));
        Check(!editor.IsEffectivelyVisible && overview.Count == 1 && owner.ComparisonOptions.IgnoreWhitespace,
            "returning to side by side keeps the whitespace option and logical change count");
    }
    finally
    {
        window.Close();
        compare.Stop();
        owner.ComparisonOptions = originalOptions;
    }
}

static void CheckComparisonFieldInspector(MainWindow owner)
{
    var app = (App)Application.Current!;
    string originalTheme = app.CurrentThemeKey;
    app.ApplyTheme("Signal");
    const string onboarding = "FEATURE_ONBOARDING", showcase = "FEATURE_SHOWCASE_EXCHANGE", moon = "FEATURE_MOON";
    const string onboardingBefore = """{"state":1,"buttonTitle":"Открыть брокерский счет","link":"vtbinvest://LoginOpeningBrokerAccount","buttonOption":[{"id":1},{"id":2}]}""";
    const string onboardingAfter = """{"state":1,"buttonTitle":"Открыть брокерский счет в ВТБ Онлайн","link":"https://online.vtb.ru/i/ba"}""";
    const string favorites = """{"type":200,"key":"Favorites","title":"Избранное"}""";
    const string euroBondBefore = """{"type":16,"key":"EuroBond","title":"Еврооблигации"}""";
    const string euroBondAfter = """{"type":16,"key":"EuroBond","title":"Облигации в валюте"}""";
    string Showcase(string types) => "{\"availableTypes\":[" + types + "]}";
    string context = string.Concat(Enumerable.Repeat(" unchanged text ", 25));
    string longBefore = "OLD" + context + "AA", longAfter = "NEW" + context + "ZZ";
    string Moon(string version, string description) => System.Text.Json.JsonSerializer.Serialize(new { version, description });
    string Body(string settings, string types, string moonValue) => System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
    {
        [onboarding] = settings,
        [showcase] = Showcase(types),
        [moon] = moonValue
    });
    string ShowcaseLine(string types) => $"\"{showcase}\": " + System.Text.Json.JsonSerializer.Serialize(Showcase(types));
    const string euroBondPath = "availableTypes[key=\"EuroBond\"].title";
    var rearranged = new ComparedLine(1, ShowcaseLine(favorites + "," + euroBondBefore),
        1, ShowcaseLine(euroBondAfter + "," + favorites));
    var unordered = JsonComparison.InspectFields(rearranged, ignoreOrder: true, ignoreWhitespace: false, default)!;
    Check(unordered.Fields is [{ Name: euroBondPath }] &&
        JsonComparison.InspectFields(rearranged, ignoreOrder: false, ignoreWhitespace: false, default)!.Fields.Count > 1,
        "array field comparison pairs reordered entries by their unique key in unordered mode");
    var spacing = new ComparedLine(1, ShowcaseLine("\"a b\",\"c\""), 1, ShowcaseLine("\"added\",\"ab\",\"c\""));
    var inserted = JsonComparison.InspectFields(spacing, ignoreOrder: false, ignoreWhitespace: true, default)!.Fields;
    Check(inserted is [{ Name: "availableTypes[0]", After.Text: "added" }],
        "ordered arrays preserve matching elements on insertions with whitespace ignored");

    string before = Body(onboardingBefore, favorites + "," + euroBondBefore, Moon("4.7.0", longBefore));
    string after = Body(onboardingAfter, favorites + "," + euroBondAfter, Moon("4.6.0", longAfter));
    var originalOptions = owner.ComparisonOptions;
    owner.ComparisonOptions = new(Mode: ComparisonMode.FullText, Inline: true);
    var compare = new ExchangeComparison(owner);
    var window = new Window { Width = 760, Height = 535, Content = compare };
    window.Show();
    try
    {
        compare.AddEntries(new[] { before, after }.Select((body, index) => new Exchange
        {
            Id = index + 1,
            Request = new Packet { Url = "https://example.test/config" },
            Response = new Packet { Status = 200, Text = body }
        }));
        var editor = compare.FindControl<DiffText>("InlineEditor")!;
        var panel = compare.FindControl<Border>("FieldInspector")!;
        var view = editor.TextArea.TextView;
        bool IsChangedRow(int lineNumber, string name = onboarding) => (uint)(lineNumber - 1) < (uint)editor.Rows.Count &&
            editor.Rows[lineNumber - 1].Changed && editor.Rows[lineNumber - 1].LeftText?.Contains(name, StringComparison.Ordinal) == true;
        Wait(() => view.VisualLinesValid && view.VisualLines.Any(line => IsChangedRow(line.FirstDocumentLine.LineNumber)));

        Point RowPoint(double x, string name = onboarding)
        {
            var line = view.VisualLines.First(item => IsChangedRow(item.FirstDocumentLine.LineNumber, name));
            return view.TranslatePoint(new Point(x, line.VisualTop - view.VerticalOffset + view.DefaultLineHeight / 2), window)!.Value;
        }

        void ClickRow(double x, string name = onboarding)
        {
            var point = RowPoint(x, name);
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        }

        ClickRow(15);
        Check(!panel.IsVisible, "clicking changed JSON requires opting into field comparison");
        var soft = compare.FindControl<MenuItem>("SoftHighlight")!;
        soft.IsChecked = true;
        soft.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var fields = compare.FindControl<MenuItem>("InspectJsonFields")!;
        fields.IsChecked = true;
        fields.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Wait(() => view.VisualLinesValid && view.VisualLines.Any(line => IsChangedRow(line.FirstDocumentLine.LineNumber)));
        var changedRuns = view.VisualLines.Where(line => IsChangedRow(line.FirstDocumentLine.LineNumber))
            .SelectMany(line => line.TextLines).SelectMany(line => line.TextRuns)
            .Where(run => run.Properties?.BackgroundBrush is ISolidColorBrush).ToArray();
        Check(changedRuns.Length != 0 && changedRuns.All(run => run.Properties!.Typeface.Weight == FontWeight.Normal),
            "soft highlighting renders a fragment background in the regular code font");

        var start = RowPoint(13);
        window.MouseMove(start);
        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(RowPoint(115), RawInputModifiers.LeftMouseButton);
        window.MouseUp(RowPoint(115), MouseButton.Left, RawInputModifiers.None);
        Check(editor.SelectionLength > 0 && !panel.IsVisible, "dragging still selects text with field comparison enabled");
        ClickRow(155);
        var items = compare.FindControl<ItemsControl>("FieldChanges")!;
        Wait(() => panel.IsVisible && items.ItemsSource?.OfType<ComparedFieldDisplay>().Count() == 3);
        var changes = items.ItemsSource!.OfType<ComparedFieldDisplay>().ToArray();
        Check(changes.Select(row => row.Name).SequenceEqual(new[] { "buttonTitle", "link", "buttonOption" }) &&
            changes[0].After.Value.Text.EndsWith("в ВТБ Онлайн", StringComparison.Ordinal) &&
            changes[2].Before.Value.CanExpand && changes[2].After.Value is { Text: "Удалено", IsMissing: true },
            "click opens changed nested fields and exposes the removed array");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Wait(() => !panel.IsVisible);

        Wait(() => view.VisualLinesValid && view.VisualLines.Any(line => IsChangedRow(line.FirstDocumentLine.LineNumber, showcase)));
        ClickRow(190, showcase);
        Wait(() => panel.IsVisible && items.ItemsSource?.OfType<ComparedFieldDisplay>().Count() == 1);
        var title = items.ItemsSource!.OfType<ComparedFieldDisplay>().Single();
        Check(title is { Name: euroBondPath, Before.Value.Text: "Еврооблигации", After.Value.Text: "Облигации в валюте" } &&
            !title.Before.Value.CanExpand && !title.After.Value.CanExpand,
            "click displays the exact change in EuroBond title without expanding the full array");

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Wait(() => !panel.IsVisible);
        int moonRow = editor.Rows.ToList().FindIndex(row => row.Changed && row.LeftText?.Contains(moon, StringComparison.Ordinal) == true);
        editor.GoToRow(moonRow);
        Wait(() => view.VisualLinesValid && view.VisualLines.Any(line => IsChangedRow(line.FirstDocumentLine.LineNumber, moon)));
        ClickRow(190, moon);
        Wait(() => panel.IsVisible && items.ItemsSource?.OfType<ComparedFieldDisplay>().Count() == 2);
        IEnumerable<SelectableTextBlock> Values() => panel.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Where(block => block.Inlines?.OfType<Run>().Any(run => run.Background is ISolidColorBrush) == true);
        Wait(() => panel.IsVisible && Values().Count() == 4);

        void CheckValue(string value, string changed, string resource)
        {
            var block = Values().Single(item => string.Concat(item.Inlines!.OfType<Run>().Select(run => run.Text)) == value);
            var brush = (ISolidColorBrush)Application.Current!.Resources[resource]!;
            var highlighted = block.Inlines!.OfType<Run>().Where(run => run.Background is not null).ToArray();
            Check(string.Concat(highlighted.Select(run => run.Text)) == changed &&
                highlighted.All(run => run.Background is ISolidColorBrush actual && actual.Color == brush.Color),
                "field value highlights only the changed characters using the color for its side");
            block.SelectAll();
            Check(block.SelectedText == value, "highlighting preserves selection and copying of the full field value");
        }

        CheckValue("4.7.0", "7", "ComparisonRemovedFragment");
        CheckValue("4.6.0", "6", "ComparisonAddedFragment");
        CheckValue(longBefore, "OLDAA", "ComparisonRemovedFragment");
        CheckValue(longAfter, "NEWZZ", "ComparisonAddedFragment");
        app.ApplyTheme("Paper");
        CheckValue("4.7.0", "7", "ComparisonRemovedFragment");
        CheckValue("4.6.0", "6", "ComparisonAddedFragment");

        using var settings = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Field<string>(owner, "directory"), "journal-ui.json")));
        Check(settings.RootElement.GetProperty("SoftComparisonHighlight").GetBoolean() && settings.RootElement.GetProperty("InspectComparisonJsonFields").GetBoolean(),
            "both comparison preferences are saved in the desktop profile");
        window.Width = 620;
        var toolbar = compare.FindControl<WrapPanel>("ComparisonToolbar")!;
        var preferences = compare.FindControl<Button>("ComparisonSettings")!;
        Wait(() => toolbar.Bounds.Width < 630 && preferences.TranslatePoint(new Point(preferences.Bounds.Width, preferences.Bounds.Height), toolbar) is { } corner &&
            corner.X <= toolbar.Bounds.Width + 1 && corner.Y <= toolbar.Bounds.Height + 1);
        Check(true, "comparison settings stay within the wrapped toolbar at a narrow width");
    }
    finally
    {
        compare.Stop();
        window.Close();
        app.ApplyTheme(originalTheme);
        owner.ComparisonOptions = originalOptions;
        owner.SaveComparisonAppearance();
    }
}

static void CheckComparisonScroll(MainWindow owner)
{
    var resources = Application.Current!.Resources;
    var originalWrap = resources["ToolWordWrap"];
    var originalOptions = owner.ComparisonOptions;
    resources["ToolWordWrap"] = true;
    var compare = new ExchangeComparison(owner);
    var window = new Window { Width = 980, Height = 460, Content = compare };
    const string longValue = "a long value that wraps in a narrow pane ";
    string Body(string version) => string.Join('\n', Enumerable.Range(0, 420).Select(i =>
        $"row {i:D3} " + (i is 10 or 50 or 160 ? version : "") +
        (i is >= 120 and < 325 ? string.Concat(Enumerable.Repeat(longValue, 32)) : "")));
    window.Show();
    try
    {
        compare.AddEntries(new[] { "before", "after" }.Select((version, index) => new Exchange
        {
            Id = index + 1,
            Request = new Packet { Url = "https://example.test/items" },
            Response = new Packet { Status = 200, Text = Body(version) }
        }));
        void SetMode(string name)
        {
            var mode = compare.FindControl<RadioButton>(name)!;
            mode.IsChecked = true;
            mode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        SetMode("FullText");
        var editor = compare.FindControl<DiffText>("RightEditor")!;
        var left = compare.FindControl<DiffText>("LeftEditor")!;
        var view = editor.TextArea.TextView;
        var bar = compare.FindControl<Avalonia.Controls.Primitives.ScrollBar>("ComparisonScrollBar")!;
        var overview = compare.FindControl<DiffOverview>("Overview")!;
        var position = compare.FindControl<TextBlock>("DifferencePosition")!;
        Wait(() => bar.IsEffectivelyVisible && view.VisualLinesValid &&
            bar.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Thumb>().Any(t => t.Bounds.Height > 0));
        var thumb = bar.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Thumb>().Single();
        double initialHeight = thumb.Bounds.Height;
        var start = thumb.TranslatePoint(new Rect(thumb.Bounds.Size).Center, window)!.Value;
        window.MouseMove(start);
        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        var destination = start + new Vector(0, bar.Bounds.Height * .42);
        window.MouseMove(destination, RawInputModifiers.LeftMouseButton);
        window.MouseUp(destination, MouseButton.Left, RawInputModifiers.None);
        Wait(() => view.VisualLinesValid && view.VisualLines.Any(line => line.TextLines.Count > 10));
        double expectedValue = (destination.Y - start.Y) / (bar.Bounds.Height - initialHeight);
        Check(Math.Abs(thumb.Bounds.Height - initialHeight) <= 1 && Math.Abs(bar.Value - expectedValue) < .04,
            "dragging into lazily formatted wrapped rows keeps the comparison thumb size and position stable");
        Wait(() => left.TextArea.TextView.VisualLinesValid);
        Check(left.TextArea.TextView.VisualLines[0].FirstDocumentLine.LineNumber ==
            view.VisualLines[0].FirstDocumentLine.LineNumber, "the comparison scrollbar scrolls both panes");
        bar.Value = 1;
        Wait(() => view.VisualLinesValid && view.VisualLines[^1].LastDocumentLine.LineNumber == editor.Document.LineCount);
        bar.Value = 0;
        Wait(() => view.VerticalOffset == 0);

        void SelectMarker(string row, int ordinal)
        {
            var change = editor.Document.Lines.Single(line => editor.Document.GetText(line).StartsWith(row, StringComparison.Ordinal));
            double y = (overview.Bounds.Height - 2) * (change.LineNumber - 1) / (editor.Document.LineCount - 1);
            var point = overview.TranslatePoint(new Point(overview.Bounds.Width / 2, y + 1), window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Check(position.Text == $"Изменение {ordinal} из 3", "the overview marker navigates to the matching displayed row");
        }

        SelectMarker("row 050", 2);
        SetMode("WithContext");
        Wait(() => editor.Document.LineCount < 60 && view.VisualLinesValid);
        SelectMarker("row 010", 1);
        SelectMarker("row 050", 2);
        SetMode("ChangesOnly");
        Wait(() => editor.Document.LineCount == 3 && view.VisualLinesValid);
        SelectMarker("row 010", 1);
        SelectMarker("row 050", 2);
    }
    finally
    {
        window.Close();
        compare.Stop();
        resources["ToolWordWrap"] = originalWrap;
        owner.ComparisonOptions = originalOptions;
    }
}

static void CheckComparisonMatch(MainWindow owner, string? screenshots = null)
{
    var app = (App)Application.Current!;
    string originalTheme = app.CurrentThemeKey;
    var originalOptions = owner.ComparisonOptions;
    owner.ComparisonOptions = new(IgnoreJsonOrder: true);
    var compare = new ExchangeComparison(owner);
    var window = new Window { Width = 1100, Height = 315, Content = compare };
    const string body = """{"Account":{"Name":"Demo","Currency":"RUB"},"Yield":2.85}""";
    const string reordered = """{"Yield":2.85,"Account":{"Name":"Demo","Currency":"RUB"}}""";
    static Exchange Entry(long id, string json, bool truncated = false) => new()
    {
        Id = id, Started = DateTimeOffset.Now, DurationMs = id == 50184 ? 48 : 89,
        Request = new Packet { Url = "https://example.test/positions" },
        Response = new Packet { Status = 200, Text = json },
        ResponseBytes = System.Text.Encoding.UTF8.GetByteCount(json) + (truncated ? 1 : 0)
    };
    window.Show();
    try
    {
        var badge = compare.FindControl<Border>("SummaryBadge")!;
        var summary = compare.FindControl<TextBlock>("Summary")!;
        var icon = compare.FindControl<IconGlyph>("MatchIcon")!;
        var navigation = compare.FindControl<Border>("DifferenceNavigation")!;
        compare.AddEntries([Entry(50184, body), Entry(50183, body)]);
        Wait(() => summary.Text == "Различий нет");
        foreach (string theme in new[] { "Studio", "Midnight", "Harbor" })
        {
            app.ApplyTheme(theme);
            compare.UpdatePalette();
            window.UpdateLayout();
            using var frame = window.CaptureRenderedFrame()!;
            if (screenshots != null)
            {
                Directory.CreateDirectory(screenshots);
                frame.Save(Path.Combine(screenshots, $"comparison-match-{theme}.png"));
            }
            Check(icon.IsEffectivelyVisible && icon.Kind == "Check" && !navigation.IsVisible &&
                badge.Background == app.Resources["SocketOutgoing"] && badge.Background is ISolidColorBrush fill &&
                summary.Foreground is ISolidColorBrush ink && icon.Foreground == summary.Foreground &&
                Contrast(fill.Color, ink.Color) >= 4.5 && summary.FontWeight == FontWeight.SemiBold,
                $"{theme} highlights matching responses with a contrasting check and explicit result");
        }
        window.Width = 620;
        compare.AddEntries([Entry(3, reordered)], selectRight: true);
        Wait(() => summary.Text == "Совпадает без учёта порядка");
        window.UpdateLayout();
        Check(icon.IsEffectivelyVisible && badge.Background == app.Resources["SocketIncoming"] &&
            badge.TranslatePoint(new Point(badge.Bounds.Width, 0), window)!.Value.X <= window.Bounds.Width,
            "unordered match stays qualified and inside the wrapped toolbar");
        compare.AddEntries([Entry(4, body, truncated: true)], selectRight: true);
        Wait(() => summary.Text?.Contains("тело усечено") == true);
        Check(!icon.IsEffectivelyVisible && badge.Background == null, "truncated captures keep the warning without a success badge");
        compare.AddEntries([Entry(5, "[]")], selectRight: true);
        Wait(() => navigation.IsVisible);
        Check(!badge.IsVisible, "difference navigation replaces the match badge");
    }
    finally
    {
        compare.Stop();
        window.Close();
        app.ApplyTheme(originalTheme);
        owner.ComparisonOptions = originalOptions;
    }
}

static void CheckComparison(MainWindow owner)
{
    var loads = new int[150];
    var entries = Enumerable.Range(0, loads.Length).Select(i => new Exchange
    {
        Id = i + 1, Request = new Packet { Url = i == 2 ? "https://example.test/other" : "https://example.test/items" },
        Response = new Packet { Status = 200, Text = $"first{i} https://example.test/{new string('x', 240)}\n" + string.Join('\n', Enumerable.Range(1, 200).Select(n => $"same {n}")) + $"\nlast{i}" },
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
        Wait(() => compare.FindControl<Border>("DifferenceNavigation")!.IsVisible);
        var editors = new[] { compare.FindControl<DiffText>("LeftEditor")!, compare.FindControl<DiffText>("RightEditor")! };
        var resources = Application.Current!.Resources;
        var originalWrap = resources["ToolWordWrap"];
        foreach (bool wrap in new[] { true, false })
        {
            resources["ToolWordWrap"] = wrap;
            Wait(() => editors.All(e => e.WordWrap == wrap && e.TextArea.TextView.VisualLinesValid
                && e.TextArea.TextView.VisualLines.Any(l => l.FirstDocumentLine.LineNumber == 1 && (l.TextLines.Count > 1) == wrap)));
        }
        resources["ToolWordWrap"] = originalWrap;
        Check(true, "long URLs reflow in both open comparison panes when wrap changes");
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

        var leftDetails = compare.FindControl<TextBlock>("LeftDetails")!;
        var rightDetails = compare.FindControl<TextBlock>("RightDetails")!;
        var candidates = compare.FindControl<DataGrid>("Candidates")!;
        bool UrlsAreOnlyInList() => compare.GetVisualDescendants().OfType<UrlPreview>()
            .All(url => url.GetVisualAncestors().Contains(candidates));
        IEnumerable<string?> VisibleCandidateUrls() => candidates.GetVisualDescendants().OfType<UrlPreview>()
            .Where(url => url.IsEffectivelyVisible).Select(url => url.Text);
        Check(leftDetails.Text!.StartsWith("#1 · ") && rightDetails.Text!.StartsWith("#2 · ") &&
            VisibleCandidateUrls().Contains(entries[0].Request.Url) && UrlsAreOnlyInList(),
            "an identical URL appears only in the candidate list");
        Check(candidates.GetVisualDescendants().OfType<SelectableTextBlock>().First().FontSize == (double)resources["GridFontSize"]!
            && candidates.RowHeight == (double)resources["JournalRowHeight"]!, "candidate URLs and rows use journal sizing");
        CheckBox Selector(long id, string name) => candidates.GetVisualDescendants().OfType<CheckBox>()
            .First(check => check.DataContext is ComparisonCandidate candidate && candidate.Exchange.Id == id &&
                AutomationProperties.GetName(check) == name);
        void Choose(CheckBox check)
        {
            window.UpdateLayout();
            var point = check.TranslatePoint(new Rect(check.Bounds.Size).Center, window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        }

        var checkedLeft = Selector(1, "Сравнить слева");
        Check(checkedLeft.IsChecked == true && checkedLeft.GetVisualDescendants().OfType<Border>()
            .Single(border => border.Name == "Box").Bounds.Size == new Size(15, 15), "comparison uses the standard checkbox");
        Choose(checkedLeft);
        Check(checkedLeft.IsChecked == true && compare.Left == entries[0], "clicking the checked request keeps its assignment");
        Choose(Selector(1, "Сравнить справа"));
        Check(compare.Left == entries[1] && compare.Right == entries[0] && checkedLeft.IsChecked == false,
            "choosing the same request on the other side swaps the pair");
        Choose(Selector(3, "Сравнить справа"));
        var visibleUrls = VisibleCandidateUrls().ToArray();
        Check(compare.Right == entries[2] && visibleUrls.Contains(entries[1].Request.Url) &&
            visibleUrls.Contains(entries[2].Request.Url) && UrlsAreOnlyInList(),
            "different URLs appear only in the candidate list");
        compare.AddEntries([entries[^1]], selectRight: true);
        Wait(() => compare.FindControl<TextBlock>("Summary")!.Text?.Contains("удалены из журнала") == true);
        Check(loads[^1] == 1, "expired candidate is reported when selected");
    }
    finally { compare.Stop(); window.Close(); }
}

static void CheckComparisonSettings(MainWindow owner)
{
    var originalOptions = owner.ComparisonOptions;
    Exchange Entry(int id) => new()
    {
        Id = id,
        Request = new Packet { Url = "https://example.test/compare" },
        Response = new Packet { Status = 200, Text = $"version {id} {new string('x', 500)}" }
    };
    foreach (var (inline, useSoft) in new[] { (true, true), (false, false) })
    {
        owner.ComparisonOptions = new(Inline: inline, SoftHighlight: useSoft);
        Call(owner, "ComparePair", Entry(1), Entry(2));
        var compare = Field<ExchangeComparison>(owner, "comparisonPage");
        try
        {
            var soft = compare.FindControl<MenuItem>("SoftHighlight")!;
            var underlined = compare.FindControl<MenuItem>("UnderlinedHighlight")!;
            Check(soft.IsChecked == useSoft && underlined.IsChecked == !useSoft,
                $"opening comparison marks only the saved fragment highlight (soft={useSoft})");

            DiffText[] editors = inline ? [compare.FindControl<DiffText>("InlineEditor")!] :
                [compare.FindControl<DiffText>("LeftEditor")!, compare.FindControl<DiffText>("RightEditor")!];
            Wait(() => editors.All(editor => editor.IsEffectivelyVisible && editor.Text.Length > 0));
            editors[0].TextArea.Focus();
            bool originalWrap = editors[0].WordWrap;
            foreach (bool wrap in new[] { !originalWrap, originalWrap })
            {
                owner.KeyPress(Key.Z, RawInputModifiers.Alt, PhysicalKey.Z, "z");
                owner.KeyRelease(Key.Z, RawInputModifiers.Alt, PhysicalKey.Z, "z");
                Wait(() => editors.All(editor => editor.WordWrap == wrap && editor.TextArea.TextView.VisualLinesValid &&
                    editor.TextArea.TextView.VisualLines.Any(line => line.FirstDocumentLine.LineNumber == 1 &&
                        (line.TextLines.Count > 1) == wrap)));
                Check(true, $"Alt+Z reflows the active comparison (Inline={inline}, wrap={wrap})");
            }
        }
        finally
        {
            Call(owner, "CloseWorkspace", compare);
            owner.ComparisonOptions = originalOptions;
        }
    }
}

static void CheckComparisonComments(MainWindow owner)
{
    const string host = "comparison-comments.test";
    var session = Field<TraceSession>(owner, "session");
    session.Import(Enumerable.Range(1, 2).Select(index => new JournalImport.Entry(
        new Packet { Method = "GET", Url = $"https://{host}/request/{index}?variant=example" },
        new Packet { Status = 200, Text = $"response {index}" }, DateTimeOffset.Now, 0)));
    var rows = session.Snapshot().Where(row => row.Host == host).OrderBy(row => row.Id).ToArray();
    var originalOptions = owner.ComparisonOptions;
    owner.ComparisonOptions = new();
    session.Annotate(rows[0], true, "Исходный ответ", "");
    Call(owner, "ComparePair", rows[0], rows[1]);
    var compare = Field<ExchangeComparison>(owner, "comparisonPage");
    try
    {
        var left = compare.FindControl<TextBlock>("LeftComment")!;
        var right = compare.FindControl<TextBlock>("RightComment")!;
        Check(left.Text == rows[0].Comment && !right.IsVisible, "side-by-side headers show the existing journal comment only on its side");
        compare.FindControl<Button>("ChooseRequests")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var table = compare.FindControl<DataGrid>("Candidates")!;
        Button CommentButton(long id) => table.GetVisualDescendants().OfType<Button>().Single(button =>
            button.Classes.Contains("comparisonComment") && button.DataContext is ComparisonCandidate candidate && candidate.Exchange.Id == id);
        Wait(() => table.IsEffectivelyVisible && table.GetVisualDescendants().OfType<Button>().Count(button => button.Classes.Contains("comparisonComment")) == 2);
        CommentButton(rows[1].Id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string title = $"Комментарий · #{rows[1].Id}";
        Wait(() => owner.OwnedWindows.Any(window => window.Title == title && window.IsVisible));
        var dialog = owner.OwnedWindows.Single(window => window.Title == title);
        dialog.GetVisualDescendants().OfType<TextBox>().Single().Text = "Ответ после правки\nВторая строка";
        dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Сохранить"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(() => right.IsVisible && right.Text == "Ответ после правки\nВторая строка");
        Check(session.Snapshot().Single(row => row.Id == rows[1].Id).Comment == right.Text &&
              ((TextBlock)CommentButton(rows[1].Id).Content!).Text == right.Text,
            "editing a comparison comment saves in the journal and refreshes the cell and header");

        var preview = table.GetVisualDescendants().OfType<UrlPreview>().Single(url => url.Text == rows[1].Request.Url);
        table.SelectedItem = preview.DataContext;
        var urlText = preview.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
        owner.UpdateLayout();
        var start = urlText.TranslatePoint(new Point(5, urlText.Bounds.Height / 2), owner)!.Value;
        var end = urlText.TranslatePoint(new Point(Math.Min(80, urlText.Bounds.Width - 4), urlText.Bounds.Height / 2), owner)!.Value;
        owner.MouseMove(start);
        owner.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        owner.MouseMove(end, RawInputModifiers.LeftMouseButton);
        owner.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
        Check(urlText.SelectedText is { Length: > 0 } selected && selected.Length < rows[1].Request.Url.Length,
            "mouse drag selects part of the URL in a selected candidate row");
        var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        owner.KeyPress(Key.C, modifier, PhysicalKey.C, "c");
        var copied = owner.Clipboard!.TryGetTextAsync();
        Wait(() => copied.IsCompleted);
        Check(copied.GetAwaiter().GetResult() == urlText.SelectedText, "copy uses the selected URL text");

        var moveLeft = table.GetVisualDescendants().OfType<CheckBox>().Single(check =>
            AutomationProperties.GetName(check) == "Сравнить слева" &&
            check.DataContext is ComparisonCandidate candidate && candidate.Exchange == rows[1]);
        moveLeft.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(left.Text == rows[1].Comment && right.Text == rows[0].Comment, "swapping requests swaps the comments above the panes");
    }
    finally
    {
        Call(owner, "CloseWorkspace", compare);
        owner.ComparisonOptions = originalOptions;
        foreach (var row in rows) session.Remove(row.Id);
    }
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
        var differences = compare.FindControl<Border>("DifferenceNavigation")!;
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

static void CheckInspectorTabs(MainWindow owner)
{
    const string host = "inspector-tabs.test";
    var session = Field<TraceSession>(owner, "session");
    using var pixel = new SkiaSharp.SKBitmap(1, 1);
    using var png = pixel.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
    var now = DateTimeOffset.Now;
    string longValue = new('x', 450);
    session.Import([
        new(new Packet { Url = $"https://{host}/json" }, new Packet { Status = 200,
            Text = $$$"""[{"AssetType":1,"MarketValue":280.12,"Currency":"RUR","Optional":null,"LongValue":"{{{longValue}}}","Nested":{"Value":"{{{longValue}}}"}}]""" }, now, 0),
        new(new Packet { Url = $"https://{host}/cached.png" }, new Packet { Status = 304 }, now, 0),
        new(new Packet { Url = $"https://{host}/image.png" },
            new Packet { Status = 200, Headers = [new("Content-Type", "image/png")], Body = png.ToArray() }, now, 0),
        new(new Packet { Url = $"wss://{host}/socket?channel=quotes" }, new Packet { Status = 101 }, now, 0, new SocketHistory()),
        new(new Packet { Url = $"wss://{host}/socket-no-frames" }, new Packet { Status = 101 }, now, 0)
    ]);
    Call(owner, "RefreshJournal");
    var journal = owner.FindControl<DataGrid>("Journal")!;
    var rows = journal.ItemsSource.Cast<Exchange>().Where(row => row.Host == host).ToArray();
    var request = owner.FindControl<PacketInspector>("RequestInspector")!;
    var response = owner.FindControl<PacketInspector>("ResponseInspector")!;
    var responseTabs = response.FindControl<TabControl>("Tabs")!;
    var requestHeaders = request.FindControl<TabItem>("HeadersTab")!;
    var body = response.FindControl<TabItem>("BodyTab")!;
    var tree = response.FindControl<TabItem>("TreeTab")!;
    var image = response.FindControl<TabItem>("ImageTab")!;
    var info = response.FindControl<TextBlock>("ImageInfo")!;
    var app = (App)Application.Current!;

    static Border TabHighlight(TabItem tab) =>
        tab.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PacketTabHighlight");
    bool Underlined(TabItem tab) => TabHighlight(tab) is { } mark &&
        mark.BorderThickness == new Thickness(0, 0, 0, 2) && Equals(mark.BorderBrush, app.Resources["Accent"]);

    void Select(string path) => journal.SelectedItem = rows.Single(row => row.Path == path);
    ContextMenu OpenTabMenu(TabItem source)
    {
        Wait(() => source.IsEffectivelyVisible && source.Bounds.Width > 0);
        owner.UpdateLayout();
        var menu = source.ContextMenu!;
        var point = source.TranslatePoint(new Rect(source.Bounds.Size).Center, owner)!.Value;
        owner.MouseMove(point);
        Wait(() => source.IsPointerOver);
        owner.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
        owner.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
        Wait(() => menu.IsOpen);
        return menu;
    }

    void Toggle(TabItem source, string caption, bool visible)
    {
        var menu = OpenTabMenu(source);
        var option = menu.ItemsView.OfType<MenuItem>().Single(item => Equals(item.Header, caption));
        Check(option.IsChecked == visible && option.IsEnabled, $"the tab menu shows the visibility of {caption}");
        option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
    }

    Select("/json");
    var requestRaw = request.FindControl<TabItem>("RawTab")!;
    var responseRaw = response.FindControl<TabItem>("RawTab")!;
    var requestTree = request.FindControl<TabItem>("TreeTab")!;
    request.FindControl<TabControl>("Tabs")!.SelectedItem = requestTree;
    Toggle(requestHeaders, "Raw", true);
    Check(!requestRaw.IsVisible && responseRaw.IsVisible, "request and response tabs have independent visibility");
    Check(Underlined(requestTree), "the selected tab stays underlined when the last tab is hidden");
    Toggle(requestHeaders, "Raw", false);
    Check(Underlined(requestTree) && !Underlined(requestRaw), "restoring a tab preserves the active underline");

    responseTabs.SelectedItem = body;
    Select("/cached.png");
    Wait(() => responseTabs.SelectedItem == image && info.Text?.Contains("304") == true);
    Check(!body.IsVisible && !tree.IsVisible && responseRaw.IsVisible,
        "a cached image defaults to the image preview and keeps Raw available");
    Toggle(image, "Тело", false);
    Check(body.IsVisible && !tree.IsVisible, "the image tab menu can show the response body");
    using (var config = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Field<string>(owner, "directory"), "journal-ui.json"))))
        Check(config.RootElement.GetProperty("ResponseInspectorTabs").GetProperty("Image:BodyTab").GetBoolean(),
            "image tab visibility is saved separately");
    Toggle(image, "Тело", true);
    Toggle(image, "Изображение", true);
    Check(!image.IsVisible && responseTabs.SelectedItem is TabItem { IsVisible: true },
        "hiding the current tab selects a visible fallback");
    Toggle((TabItem)responseTabs.SelectedItem!, "Изображение", false);
    responseTabs.SelectedItem = image;
    Select("/image.png");
    Wait(() => response.FindControl<Image>("PreviewImage")!.Source != null);
    Check(!body.IsVisible && !tree.IsVisible, "an image payload renders with the default image tabs");

    var responseHeaders = response.FindControl<TabItem>("HeadersTab")!;
    var timing = response.FindControl<TabItem>("TimingTab")!;
    foreach (string theme in new[] { "Meadow", "Signal" })
    {
        app.ApplyTheme(theme);
        Check(Underlined(image) && !Underlined(responseHeaders) && !Underlined(timing),
            $"only the selected inspector tab uses the accent underline in {theme}");
    }
    Select("/json");
    Check(body.IsVisible && tree.IsVisible && !image.IsVisible, "JSON responses keep body and tree tabs");
    responseTabs.SelectedItem = tree;
    CheckPacketTreeContrast(owner, response);
    CheckPacketTreeWrap(owner, response);
    app.ApplyTheme("Paper");

    var requestTabs = request.FindControl<TabControl>("Tabs")!;
    var parameters = request.FindControl<TabItem>("ParametersTab")!;
    var requestBody = request.FindControl<TabItem>("BodyTab")!;
    var socket = response.FindControl<TabItem>("SocketTab")!;
    requestTabs.SelectedItem = parameters;
    Select("/socket");
    Check(!parameters.IsVisible && !requestBody.IsVisible && !requestTree.IsVisible &&
        !body.IsVisible && !tree.IsVisible && socket.IsVisible && responseTabs.SelectedItem == socket &&
        requestTabs.SelectedItem is TabItem { IsVisible: true } && requestRaw.IsVisible && responseRaw.IsVisible,
        "WebSocket requests and responses hide payload tabs and keep Raw and the frame inspector");
    var requestMenu = OpenTabMenu(requestHeaders);
    var requestOptions = requestMenu.ItemsView.OfType<MenuItem>().Select(item => item.Header).ToArray();
    Check(requestOptions.Contains("Raw") && !requestOptions.Any(header => header is "Параметры" or "Тело" or "Дерево"),
        "the WebSocket tab menu omits unavailable payload tabs");
    requestMenu.Close();

    Select("/socket-no-frames");
    Check(!parameters.IsVisible && !requestBody.IsVisible && !tree.IsVisible && !socket.IsVisible &&
        responseTabs.SelectedItem is TabItem { IsVisible: true },
        "a WebSocket record without captured frames still hides the payload tabs");
    Select("/json");
    Check(parameters.IsVisible && requestBody.IsVisible && requestTree.IsVisible &&
        body.IsVisible && tree.IsVisible && !socket.IsVisible,
        "switching back to HTTP restores its request and response tabs");

    session.Remove(rows.Select(row => row.Id).ToArray());
    Call(owner, "RefreshJournal");
}

static void CheckPacketTreeContrast(MainWindow owner, PacketInspector inspector)
{
    var tree = inspector.FindControl<TreeView>("BodyTree")!;
    Wait(() => tree.Items.Count == 1);
    var root = (TreeViewItem)tree.Items[0]!;
    var item = (TreeViewItem)root.Items[0]!;
    item.IsExpanded = true;
    var fields = item.Items.OfType<TreeViewItem>().ToArray();
    var selected = fields[0];
    var hovered = fields[1];
    var captions = fields.Prepend(item).Prepend(root).SelectMany(node => ((TextBlock)node.Header!).Inlines!.OfType<Run>()).ToArray();
    var app = (App)Application.Current!;

    static Border Row(TreeViewItem node) => node.GetVisualDescendants().OfType<Border>()
        .Single(border => border.Name == "PART_LayoutRoot");
    Point BackgroundPoint(TreeViewItem node)
    {
        var row = Row(node);
        return row.TranslatePoint(new Point(row.Bounds.Width - 16, row.Bounds.Height / 2), owner)!.Value;
    }

    Wait(() => selected.Bounds.Width > 0);
    owner.UpdateLayout();
    var selectedPoint = BackgroundPoint(selected);
    owner.MouseMove(selectedPoint);
    owner.MouseDown(selectedPoint, MouseButton.Left, RawInputModifiers.None);
    owner.MouseUp(selectedPoint, MouseButton.Left, RawInputModifiers.None);
    Wait(() => selected.IsSelected && Row(selected).IsPointerOver);
    Check(Equals(Row(selected).Background, app.Resources["PacketTreeSelection"]) &&
        Equals(Row(selected).BorderBrush, app.Resources["Accent"]), "the selected JSON row keeps its selection style under the pointer");
    owner.MouseMove(BackgroundPoint(hovered));
    Wait(() => hovered.IsPointerOver);

    foreach (var (theme, _, _) in App.Themes)
    {
        app.ApplyTheme(theme);
        owner.UpdateLayout();
        owner.MouseMove(BackgroundPoint(hovered));
        using var frame = owner.CaptureRenderedFrame()!;
        using var encoded = new MemoryStream();
        frame.Save(encoded);
        encoded.Position = 0;
        using var bitmap = SkiaSharp.SKBitmap.Decode(encoded);
        Color PaintedBackground(TreeViewItem node)
        {
            var point = BackgroundPoint(node);
            var pixel = bitmap.GetPixel((int)point.X, (int)point.Y);
            return Color.FromRgb(pixel.Red, pixel.Green, pixel.Blue);
        }

        var backgrounds = new[] { PaintedBackground(selected), PaintedBackground(hovered), PaintedBackground(fields[2]) };
        double minimumContrast = backgrounds.Min(background => captions.Min(caption =>
            Contrast(background, ((ISolidColorBrush)caption.Foreground!).Color)));
        Check(backgrounds.Distinct().Count() == backgrounds.Length && minimumContrast >= 4.5,
            $"JSON tree text remains readable on normal, hovered and selected rows in {theme} ({minimumContrast:F2}:1)");
    }
}

static void CheckPacketTreeWrap(MainWindow owner, PacketInspector inspector)
{
    var toggle = inspector.FindControl<ToggleButton>("TreeWrap")!;
    var transform = inspector.FindControl<Button>("TransformButton")!;
    var menu = owner.FindControl<MenuItem>("WrapMenu")!;
    var requestToggle = owner.FindControl<PacketInspector>("RequestInspector")!.FindControl<ToggleButton>("TreeWrap")!;
    var tree = inspector.FindControl<TreeView>("BodyTree")!;
    var root = (TreeViewItem)tree.Items[0]!;
    var item = (TreeViewItem)root.Items[0]!;
    var value = (TreeViewItem)item.Items[4]!;
    var nested = (TreeViewItem)item.Items[5]!;
    var row = (TextBlock)value.Header!;
    Wait(() => row.Bounds.Width > 0 && toggle.Bounds.Width > 0 && transform.Bounds.Width > 0);
    var wrapPosition = toggle.TranslatePoint(default, inspector)!.Value;
    var transformPosition = transform.TranslatePoint(default, inspector)!.Value;
    Check(toggle.Content is IconGlyph { Kind: "Wrap" } && AutomationProperties.GetName(toggle) == "Перенос строк" &&
        Equals(ToolTip.GetTip(toggle), "Перенос строк") && toggle.Bounds.Size == transform.Bounds.Size &&
        wrapPosition.X + toggle.Bounds.Width <= transformPosition.X && wrapPosition.Y == transformPosition.Y &&
        wrapPosition.Y < tree.TranslatePoint(default, inspector)!.Value.Y,
        "the wrap icon sits beside JSON transform in the tab strip");
    Check(toggle.IsChecked == false && row.TextLayout.TextLines is [{ HasCollapsed: true }],
        "JSON tree starts with long values shortened to one line");

    Check(toggle.Focus(), "the JSON tree wrap option can receive keyboard focus");
    owner.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    owner.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    Wait(() => toggle.IsChecked == true && row.TextLayout.TextLines.Count > 1);
    var presenter = toggle.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
        .Single(control => control.Name == "PART_ContentPresenter");
    Check(Equals(presenter.Background, Application.Current!.Resources["Selection"]),
        "the wrap icon shows the checked state in the tab strip");
    Check(row.Bounds.Height + 1 >= row.TextLayout.Height && row.TextLayout.TextLines.All(line => !line.HasCollapsed)
        && root.IsExpanded && item.IsExpanded && ((TreeViewItem)item.Items[0]!).IsSelected,
        "wrapping shows the entire JSON value and keeps the expanded and selected nodes");
    Check(Equals(menu.Header, "Выключить перенос строк") && requestToggle.IsChecked == true,
        "the response tree turns on the shared wrap option for both inspectors");

    nested.IsExpanded = true;
    var nestedRow = (TextBlock)((TreeViewItem)nested.Items[0]!).Header!;
    Wait(() => nestedRow.Bounds.Width > 0 && nestedRow.TextLayout.TextLines.Count > 1);
    Check(nestedRow.TextLayout.TextLines.All(line => !line.HasCollapsed),
        "nodes expanded after enabling wrapping show their full values");

    var point = toggle.TranslatePoint(new Rect(toggle.Bounds.Size).Center, owner)!.Value;
    owner.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
    owner.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
    Wait(() => toggle.IsChecked == false && nestedRow.TextLayout.TextLines is [{ HasCollapsed: true }]);
    Check(Equals(menu.Header, "Включить перенос строк") && requestToggle.IsChecked == false && nested.IsExpanded
        && row.TextLayout.TextLines is [{ HasCollapsed: true }],
        "disabling wrapping restores single lines without collapsing the tree");

    menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    Wait(() => toggle.IsChecked == true && row.TextLayout.TextLines.Count > 1);
    Check(nestedRow.TextLayout.TextLines.Count > 1 && nestedRow.TextLayout.TextLines.All(line => !line.HasCollapsed),
        "enabling wrapping from settings shows the entire JSON value in the tree");
    menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
}

static void CheckJournalWebSocketIndicator(MainWindow owner)
{
    const string socketUrl = "wss://socket-indicator.test/live";
    const string harUrl = "wss://socket-indicator.test/imported";
    const string httpUrl = "https://socket-indicator.test/page";
    var session = Field<TraceSession>(owner, "session");
    var record = session.RecordSocket(new Packet { Url = socketUrl }, new Packet { Status = 101 }, 46);
    session.Import([
        new(new Packet { Url = harUrl }, new Packet { Status = 101 }, DateTimeOffset.Now, 1, new SocketHistory()),
        new(new Packet { Url = httpUrl }, new Packet { Status = 200 }, DateTimeOffset.Now, 1)
    ]);
    var samples = session.Snapshot().Where(item => item.Host == "socket-indicator.test").ToArray();
    var live = samples.Single(item => item.Request.Url == socketUrl);
    var grid = owner.FindControl<DataGrid>("Journal")!;
    var column = grid.Columns.Single(c => Equals(c.Header, "Статус"));
    var previousWidth = column.Width;
    var resources = Application.Current!.Resources;
    var previousFont = resources["SecondaryFontSize"];

    Border? FindStatus(Exchange row) => grid.GetVisualDescendants().OfType<DataGridRow>()
        .SingleOrDefault(item => ReferenceEquals(item.DataContext, row))?.GetVisualDescendants()
        .OfType<Border>().SingleOrDefault(badge => badge.Classes.Contains("journalStatus"));
    IconGlyph Indicator(Border status) => status.GetVisualDescendants().OfType<IconGlyph>()
        .Single(glyph => glyph.Classes.Contains("journalSocketState"));

    try
    {
        Call(owner, "RefreshJournal");
        Wait(() => grid.ItemsSource.Cast<Exchange>().Contains(live));
        grid.SelectedItem = live;
        grid.ScrollIntoView(live, column);
        column.Width = new DataGridLength(column.MinWidth);
        resources["SecondaryFontSize"] = 19d;
        // A pending filter reset can replace the row during layout.
        owner.UpdateLayout();
        Wait(() => FindStatus(live) is { IsArrangeValid: true } badge
            && Indicator(badge) is { IsEffectivelyVisible: true, IsArrangeValid: true }
            && badge.GetVisualDescendants().OfType<TextBlock>().Any(text => text.FontSize == 19));
        var status = FindStatus(live)!;
        var indicator = Indicator(status);
        Check(indicator.Kind == "Connect" && Equals(ToolTip.GetTip(status), "WebSocket открыт"),
            "an open WebSocket shows a plug beside the HTTP status");

        var cell = status.FindAncestorOfType<DataGridCell>()!;
        Check(indicator.Bounds.Width == 14 && indicator.TranslatePoint(new Point(14, 0), cell)!.Value.X <= cell.Bounds.Width,
            "the plug fits the original minimum status column width at the largest font size");

        Task.Run(async () => await record(new(DateTimeOffset.Now, "—", "disconnect", 0, [], "Соединение закрыто")))
            .GetAwaiter().GetResult();
        Wait(() => indicator.Kind == "Unplug");
        Check(Equals(ToolTip.GetTip(status), "WebSocket закрыт") && ReferenceEquals(grid.SelectedItem, live),
            "closing on the capture thread updates the same selected row");

        foreach (var row in samples.Where(item => item != live))
        {
            grid.ScrollIntoView(row, column);
            Wait(() => FindStatus(row) != null);
            Check(!Indicator(FindStatus(row)!).IsVisible, "HTTP and imported sockets without a known state have no indicator");
        }
    }
    finally
    {
        resources["SecondaryFontSize"] = previousFont;
        column.Width = previousWidth;
        session.Remove(samples.Select(row => row.Id));
        Call(owner, "RefreshJournal");
    }
}

static void CheckInspectorProportions(MainWindow owner, string? screenshots = null)
{
    var session = Field<TraceSession>(owner, "session");
    const string url = "https://layout.test/inspect?dateFrom=2026-12-01&dateTo=2026-12-14&currencyName=RUR&mode=2";
    string otherUrl = url.Replace("mode=2", "mode=3");
    session.Import([new(new Packet { Url = url }, new Packet { Status = 200,
        Text = """[{"AssetType":7,"MarketValue":334.81,"Currency":"RUR","Instrument":{"Name":"RUR","Ticker":"RUR"}}]""" }, DateTimeOffset.Now, 0),
        new(new Packet { Url = otherUrl }, new Packet { Status = 200, Text = """{"mode":3}""" }, DateTimeOffset.Now, 0)]);
    Call(owner, "RefreshJournal");
    var journal = owner.FindControl<DataGrid>("Journal")!;
    var row = journal.ItemsSource.Cast<Exchange>().Single(entry => entry.Request.Url == url);
    var otherRow = journal.ItemsSource.Cast<Exchange>().Single(entry => entry.Request.Url == otherUrl);
    var inspector = owner.FindControl<Grid>("Inspector")!;
    var request = owner.FindControl<PacketInspector>("RequestInspector")!;
    var outer = owner.FindControl<GridSplitter>("InspectorSplitter")!;
    var inner = owner.FindControl<GridSplitter>("PacketSplitter")!;
    var layout = owner.FindControl<MenuItem>("LayoutMenu")!;
    void ToggleLayout() => layout.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    void Resize(GridSplitter splitter, Key key, PhysicalKey physical)
    {
        splitter.Focus();
        owner.KeyPress(key, RawInputModifiers.None, physical, null);
        owner.KeyRelease(key, RawInputModifiers.None, physical, null);
        owner.UpdateLayout();
    }

    bool startedOnRight = outer.ResizeDirection == GridResizeDirection.Columns;
    if (!startedOnRight) ToggleLayout();
    journal.SelectedItem = row;
    owner.UpdateLayout();
    var initialDetails = inspector.Bounds.Size;
    var initialRequest = request.Bounds.Size;
    Resize(outer, Key.Left, PhysicalKey.ArrowLeft);
    Resize(inner, Key.Up, PhysicalKey.ArrowUp);
    var rightDetails = inspector.Bounds.Size;
    var rightRequest = request.Bounds.Size;
    Check(rightDetails.Width > initialDetails.Width && rightRequest.Height < initialRequest.Height,
        "keyboard resizes both inspection splitters");

    var response = owner.FindControl<PacketInspector>("ResponseInspector")!;
    var rightResponse = response.Bounds.Size;
    var parameters = request.FindControl<TabItem>("ParametersTab")!;
    var body = response.FindControl<TabItem>("BodyTab")!;
    request.FindControl<TabControl>("Tabs")!.SelectedItem = parameters;
    response.FindControl<TabControl>("Tabs")!.SelectedItem = body;
    owner.UpdateLayout();
    void ClickCaption(PacketInspector panel, string target) => ClickControl(panel.FindControl<Control>(target)!);
    void ClickControl(Control control)
    {
        var point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, owner)!.Value;
        owner.MouseMove(point);
        owner.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        owner.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        owner.UpdateLayout();
    }
    void ReopenExpanded(Exchange entry)
    {
        var sizes = (request.Bounds.Size, response.Bounds.Size);
        ClickControl(inspector.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == "Закрыть детали"));
        Check(!inspector.IsVisible && journal.SelectedItem == null, "close button hides the inspector");
        var target = journal.GetVisualDescendants().OfType<DataGridRow>()
            .Single(item => item.IsEffectivelyVisible && item.DataContext == entry);
        ClickControl(target.GetVisualDescendants().OfType<DataGridCell>().First(cell => cell.IsEffectivelyVisible));
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Frame($"reopen-{inner.ResizeDirection}");
        Check(journal.SelectedItem == entry && inspector.IsVisible, "clicking a journal row reopens the inspector");
        Check(!inner.IsEnabled && parameters.IsSelected && body.IsSelected,
            "reopening the inspector retains the expanded panel and selected tabs");
        Check((request.Bounds.Size, response.Bounds.Size) == sizes,
            $"reopening retains panel sizes {sizes}, got {(request.Bounds.Size, response.Bounds.Size)}");
    }
    void Frame(string name)
    {
        if (screenshots == null) return;
        Directory.CreateDirectory(screenshots);
        using var frame = owner.CaptureRenderedFrame()!;
        frame.Save(Path.Combine(screenshots, name + ".png"));
    }
    bool Restored() => request.Bounds.Size == rightRequest && response.Bounds.Size == rightResponse &&
        inner.IsEnabled && parameters.IsSelected && body.IsSelected;
    ClickCaption(request, "Caption");
    Check(request.Bounds.Height > rightRequest.Height && response.Bounds.Height < rightResponse.Height &&
        response.PacketCaption.IsEffectivelyVisible && body.IsEffectivelyVisible &&
        !((Control)body.Content!).IsEffectivelyVisible && !inner.IsEnabled,
        "request expands while the response keeps just its caption and tabs");
    Frame("request");
    ClickCaption(request, "PacketDirection");
    Check(Restored(), "clicking the same caption restores the custom split and both tabs");
    ClickCaption(request, "Caption");
    ClickCaption(response, "PacketDirection");
    ReopenExpanded(row);
    Check(response.Bounds.Height > rightResponse.Height && request.Bounds.Height < rightRequest.Height &&
        request.PacketCaption.IsEffectivelyVisible && parameters.IsEffectivelyVisible &&
        !((Control)parameters.Content!).IsEffectivelyVisible && ((Control)body.Content!).IsEffectivelyVisible,
        "switching to response leaves the request tab strip visible");
    Frame("response");
    response.PacketCaption.Focus(NavigationMethod.Tab);
    owner.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    owner.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    owner.UpdateLayout();
    Check(Restored(), "keyboard activation after switching sides restores the original split");
    Frame("restored");

    var journalRegion = owner.FindControl<Grid>("JournalRegion")!;
    var workspace = owner.FindControl<Grid>("Workspace")!;
    Call(owner, "ClearJournalSelection", null, new RoutedEventArgs());
    owner.UpdateLayout();
    Check(!inspector.IsVisible && journalRegion.Bounds.Size == workspace.Bounds.Size,
        "the journal fills the workspace while details are closed");
    journal.SelectedItem = row;
    owner.UpdateLayout();
    Check(inspector.Bounds.Size == rightDetails && request.Bounds.Size == rightRequest,
        "reopening details restores the journal and request/response proportions");

    ClickCaption(response, "PacketDirection");
    ToggleLayout();
    request.Tabs.SelectedItem = parameters;
    response.Tabs.SelectedItem = body;
    owner.UpdateLayout();
    Check(inner.IsEnabled && request.PacketCaption.IsEnabled && response.PacketCaption.IsEnabled &&
        ((Control)parameters.Content!).IsEffectivelyVisible && ((Control)body.Content!).IsEffectivelyVisible,
        "switching to bottom details restores both panels");
    Resize(outer, Key.Up, PhysicalKey.ArrowUp);
    Resize(inner, Key.Left, PhysicalKey.ArrowLeft);
    var bottomDetails = inspector.Bounds.Size;
    var bottomRequest = request.Bounds.Size;
    var bottomResponse = response.Bounds.Size;
    bool ArrowOnly(PacketInspector panel) => panel.Bounds.Width == 36 &&
        panel.FindControl<IconGlyph>("PacketDirection")!.IsEffectivelyVisible &&
        !panel.FindControl<TextBlock>("Caption")!.IsEffectivelyVisible &&
        !panel.FindControl<TabControl>("Tabs")!.IsEffectivelyVisible &&
        !panel.FindControl<Button>("TransformButton")!.IsEffectivelyVisible;
    bool BottomRestored() => request.Bounds.Size == bottomRequest && response.Bounds.Size == bottomResponse &&
        inner.IsEnabled && parameters.IsSelected && body.IsSelected &&
        ((Control)parameters.Content!).IsEffectivelyVisible && ((Control)body.Content!).IsEffectivelyVisible;
    ClickCaption(response, "Caption");
    Check(ArrowOnly(request) && !inner.IsEnabled && response.Bounds.Width > bottomResponse.Width &&
        response.Bounds.Right == bottomDetails.Width && ((Control)body.Content!).IsEffectivelyVisible,
        "bottom response fills the width beside the request arrow");
    Frame("bottom-response");
    ClickCaption(response, "Caption");
    Check(BottomRestored(), "repeating the response click restores the custom column widths and tabs");
    Frame("bottom-restored");
    ClickCaption(response, "PacketDirection");
    ClickCaption(request, "PacketDirection");
    ReopenExpanded(otherRow);
    Check(request.FindControl<TextBox>("Parameters")!.Text!.Contains("mode = 3"),
        "the retained full-width request shows the newly selected row");
    Check(ArrowOnly(response) && request.Bounds.Width > bottomRequest.Width &&
        request.Bounds.X == 0 && ((Control)parameters.Content!).IsEffectivelyVisible,
        "the collapsed request arrow switches to full-width request");
    Frame("bottom-request");
    ClickCaption(request, "Caption");
    Check(BottomRestored(), "restoring after switching sides keeps the original bottom split");
    var requestRaw = request.FindControl<TabItem>("RawTab")!;
    var timing = response.FindControl<TabItem>("TimingTab")!;
    request.Tabs.SelectedItem = requestRaw;
    response.Tabs.SelectedItem = timing;
    ClickCaption(request, "Caption");
    ToggleLayout();
    owner.UpdateLayout();
    Check(inspector.Bounds.Size == rightDetails && !inner.IsEnabled && response.Bounds.Height > rightResponse.Height &&
        parameters.IsSelected && body.IsSelected && !((Control)parameters.Content!).IsEffectivelyVisible &&
        ((Control)body.Content!).IsEffectivelyVisible, "right layout remembers expanded response and its own tabs");
    Frame("layout-right");
    ClickCaption(response, "Caption");
    Check(Restored(), "right layout restores its custom split independently");
    Call(owner, "ClearJournalSelection", null, new RoutedEventArgs());
    ToggleLayout();
    journal.SelectedItem = otherRow;
    owner.UpdateLayout();
    Check(inspector.Bounds.Size == bottomDetails && !inner.IsEnabled && ArrowOnly(response) &&
        requestRaw.IsSelected && timing.IsSelected && ((Control)requestRaw.Content!).IsEffectivelyVisible,
        "switching while closed restores the bottom layout's expanded request and tabs");
    Frame("layout-bottom");
    ClickCaption(request, "Caption");
    Check(inner.IsEnabled && request.Bounds.Size == bottomRequest && response.Bounds.Size == bottomResponse,
        "bottom layout restores its custom split independently");
    Resize(outer, Key.Down, PhysicalKey.ArrowDown);
    Resize(inner, Key.Right, PhysicalKey.ArrowRight);
    ToggleLayout();
    owner.UpdateLayout();
    Check(Restored(), "right layout remembers returning to split view");
    Resize(outer, Key.Right, PhysicalKey.ArrowRight);
    Resize(inner, Key.Down, PhysicalKey.ArrowDown);
    if (!startedOnRight) ToggleLayout();
    session.Remove([row.Id, otherRow.Id]);
    Call(owner, "RefreshJournal");
}

static void CheckTransformControls(MainWindow owner)
{
    CheckJsonTable(owner);
    var source = $$$"""
        {"data":[{"value":"{{{new string('x', 350)}}}","class":{"code":"CNYM","name":"Currency"}}]}
        """;
    _ = JsonToolTransform.Show(owner, source, allowApply: false);
    var dialog = owner.OwnedWindows.Single(w => w.Title == "Преобразование JSON · TraceDesk");
    Check(!dialog.IsDialog && (dialog.Content is WindowChrome) == OperatingSystem.IsWindows(),
        "read-only JSON transformation uses the shared Windows caption and remains modeless");
    var wrap = dialog.GetVisualDescendants().OfType<ToggleButton>()
        .Single(button => AutomationProperties.GetName(button) == "Перенос строк");
    var result = dialog.GetVisualDescendants().OfType<ToolTextEditor>().Single();
    var expression = dialog.GetVisualDescendants().OfType<TextBox>()
        .Single(box => AutomationProperties.GetName(box) == "Выражение JMESPath");
    Check(wrap.Content is IconGlyph { Kind: "Wrap" } && wrap.IsChecked == true && result.WordWrap,
        "the transform dialog opens with its wrap icon active");
    expression.Focus();
    dialog.KeyPress(Key.Z, RawInputModifiers.Alt, PhysicalKey.Z, "z");
    dialog.KeyRelease(Key.Z, RawInputModifiers.Alt, PhysicalKey.Z, "z");
    Check(wrap.IsChecked == false && !result.WordWrap, "Alt+Z disables result wrapping even with focus in the expression");
    wrap.Focus();
    dialog.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    dialog.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    Check(wrap.IsChecked == true && result.WordWrap, "activating the wrap icon enables result wrapping again");
    var buttons = dialog.GetVisualDescendants().OfType<Button>().ToArray();
    var fold = buttons.Single(b => AutomationProperties.GetName(b) == "Свернуть всё");
    var unfold = buttons.Single(b => AutomationProperties.GetName(b) == "Развернуть всё");
    dialog.UpdateLayout();
    Check(fold.Content is IconGlyph { Kind: "FoldAll", Bounds.Width: 20, Bounds.Height: 20 } &&
        unfold.Content is IconGlyph { Kind: "UnfoldAll", Bounds.Width: 20, Bounds.Height: 20 } &&
        fold.Bounds.Size == new Size(32, 32) && unfold.Bounds.Size == fold.Bounds.Size,
        "the collapse and expand icons fill matching 32-pixel buttons with 20-pixel glyphs");
    var folding = Field<AvaloniaEdit.Folding.FoldingManager>(result, "folding");
    Wait(() => folding.AllFoldings.Any());
    fold.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(folding.AllFoldings.All(section => section.IsFolded), "the collapse button folds the result");
    unfold.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(folding.AllFoldings.All(section => !section.IsFolded), "the expand button unfolds the result");
    var tree = dialog.GetVisualDescendants().OfType<TreeView>().Single();
    var all = dialog.GetVisualDescendants().OfType<CheckBox>().Single(box => Equals(box.Content, "Все поля"));
    var branch = tree.Items.OfType<TreeViewItem>().Single(node => ((CheckBox)node.Header!).Tag is "class");
    var parent = (CheckBox)branch.Header!;
    var children = branch.Items.OfType<TreeViewItem>().Select(node => (CheckBox)node.Header!).ToArray();
    var code = children.Single(box => box.Tag is "class.code");
    void ToggleField(CheckBox box)
    {
        dialog.UpdateLayout();
        box.Focus();
        dialog.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        dialog.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    }
    branch.IsExpanded = true;
    ToggleField(code);
    Check(code.IsChecked == false && parent.IsChecked == null && all.IsChecked == null,
        "clearing class.code marks class and all fields as partially selected");
    Wait(() => result.Text.Contains("\"class.name\""));
    Check(!result.Text.Contains("\"code\"") && !result.Text.Contains("\"class\""),
        "a partial object projects only selected paths without the whole object");
    branch.IsExpanded = false;
    var app = (App)Application.Current!;
    string themeBefore = app.CurrentThemeKey;
    SkiaSharp.SKColor WrapFill()
    {
        dialog.UpdateLayout();
        using var rendered = dialog.CaptureRenderedFrame()!;
        using var stream = new MemoryStream();
        rendered.Save(stream);
        stream.Position = 0;
        using var pixels = SkiaSharp.SKBitmap.Decode(stream);
        var point = wrap.TranslatePoint(new Point(4, wrap.Bounds.Height / 2), dialog)!.Value;
        return pixels.GetPixel((int)point.X, (int)point.Y);
    }
    expression.Focus();
    foreach (string theme in new[] { "Paper", "Midnight" })
    {
        app.ApplyTheme(theme);
        wrap.IsChecked = true;
        var selectedFill = WrapFill();
        wrap.IsChecked = false;
        Check(WrapFill() != selectedFill, $"the rendered wrap button indicates its checked state in {theme}");
        Check(parent.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Mixed").IsEffectivelyVisible &&
            !parent.GetVisualDescendants().OfType<IconGlyph>().Single(g => g.Name == "Tick").IsEffectivelyVisible,
            $"collapsed class shows a dash without a checkmark in {theme}");
    }
    app.ApplyTheme(themeBefore);
    ToggleField(parent);
    Check(code.IsChecked == true && parent.IsChecked == true && all.IsChecked == true,
        "activating a partial branch selects every child");
    ToggleField(parent);
    Check(children.All(box => box.IsChecked == false) &&
        parent.IsChecked == false && all.IsChecked == null, "clearing a collapsed branch clears its children");
    ToggleField(all);
    Check(all.IsChecked == true && parent.IsChecked == true && code.IsChecked == true,
        "activating partial all fields restores the entire tree");
    ToggleField(all);
    branch.IsExpanded = true;
    ToggleField(children.Single(box => box.Tag is "class.name"));
    Check(parent.IsChecked == null && all.IsChecked == null && code.IsChecked == false,
        "selecting only class.name after clearing all fields marks its ancestors as partial");
    ToggleField(parent);
    Wait(() => result.Text.Contains("\"class\""));
    Check(result.Text.Contains("\"code\"") && !result.Text.Contains("\"class.name\"") && !result.Text.Contains("\"value\""),
        "a fully selected object appears once without duplicate child paths");
    dialog.Close();
}

static void CheckJsonTable(MainWindow owner, string? screenshots = null)
{
    var mixed = JsonResultTable.Parse("""
        {"a.b":1,"a":{"b":2},"list":[1,2]}
        {"other":null}
        true
        """, default);
    Check(mixed.Rows.Count == 3 && mixed.Fields.Select(f => f.Header)
        .SequenceEqual(["a.b", "a.b (2)", "list", "other", "Значение"]) &&
        mixed.Fields[0].Read(mixed.Rows[0].Value).GetInt32() == 1 &&
        mixed.Fields[1].Read(mixed.Rows[0].Value).GetInt32() == 2 &&
        mixed.Fields[4].Read(mixed.Rows[2].Value).GetBoolean(), "jq streams retain distinct projected and nested keys");
    Check(JsonResultTable.Parse("[]", default).Rows.Count == 0 &&
        JsonResultTable.Parse("null", default).Rows.Count == 1 &&
        JsonResultTable.Parse("Нет совпадений", default).Rows.Count == 0, "empty and scalar JSON results are distinct");

    const string source = """
        {"items":[
          {"Instrument":{"Name":"ОФЗ 26238","Ticker":"SU26238"},"Amount":12,"MarketValue":952.65,"TotalPL":35.6,"Currency":"RUB"},
          {"Instrument":{"Name":"ОФЗ 26253","Ticker":"SU26253"},"Amount":1,"MarketValue":831.88,"TotalPL":-9.16,"Currency":"RUB"},
          {"Instrument":{"Name":"ОФЗ 26240","Ticker":"SU26240"},"Amount":6,"MarketValue":904.2,"TotalPL":null,"Currency":"RUB"},
          {"Instrument":{"Name":"ОФЗ 26241","Ticker":"SU26241"},"Amount":14,"MarketValue":978.13,"Currency":"RUB"},
          {"Instrument":{"Name":"ОФЗ 26242","Ticker":"SU26242"},"Amount":7,"MarketValue":911.32,"TotalPL":18.02,"Currency":"RUB"},
          {"Instrument":{"Name":"ОФЗ 26243","Ticker":"SU26243"},"Amount":3,"MarketValue":975.18,"TotalPL":7.8,"Currency":"RUB"},
          {"Instrument":{"Name":"ОФЗ 26244","Ticker":"SU26244"},"Amount":20,"MarketValue":984.75,"TotalPL":0,"Currency":"RUB"},
          {"Instrument":{"Name":"ОФЗ 26245","Ticker":"SU26245"},"Amount":5,"MarketValue":930.12,"TotalPL":-1.6,"Currency":"RUB"}
        ]}
        """;
    _ = JsonToolTransform.Show(owner, source, allowApply: false, caption: "Ответ  #128  ·  GET",
        url: "https://api.example.com/portfolio/positions?currency=RUB");
    Window Dialog() => owner.OwnedWindows.Single(w => w.Title == "Преобразование JSON · TraceDesk");
    var dialog = Dialog();
    var app = (App)Application.Current!;
    string original = app.CurrentThemeKey;
    T Find<T>() where T : Control => dialog.GetVisualDescendants().OfType<T>().Single();
    void Mode(string label)
    {
        var radio = dialog.GetVisualDescendants().OfType<RadioButton>().Single(b => Equals(b.Content, label));
        radio.Focus();
        dialog.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        dialog.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        dialog.UpdateLayout();
    }
    var editor = Find<ToolTextEditor>();
    var table = Find<JsonResultTable>();
    Wait(() => editor.Text.Contains("SU26238"));
    string before = editor.Text;
    Mode("Таблица");
    Wait(() => table.Current?.Rows.Count == 8);
    dialog.UpdateLayout();
    Check(!editor.IsVisible && table.IsVisible && table.IsReadOnly && table.FrozenColumnCount == 1 &&
        table.Columns.Select(c => c.Header).SequenceEqual(["№", "Instrument.Name", "Instrument.Ticker",
            "Amount", "MarketValue", "TotalPL", "Currency"]), "table shows one row per item and nested field headers");
    table.SelectedIndex = 2;
    foreach (string theme in new[] { "Paper", "Midnight", "Harbor" })
    {
        app.ApplyTheme(theme);
        dialog.UpdateLayout();
        using var frame = dialog.CaptureRenderedFrame()!;
        if (screenshots != null)
        {
            Directory.CreateDirectory(screenshots);
            frame.Save(Path.Combine(screenshots, $"json-table-{theme}.png"));
        }
        var cells = table.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToHashSet();
        Check(cells.Contains("ОФЗ 26238") && cells.Contains("952.65") && cells.Contains("null") && cells.Contains("—"),
            $"rendered table distinguishes null and missing fields in {theme}");
    }
    app.ApplyTheme(original);
    table.Columns[1].Width = new DataGridLength(153);
    Mode("JSON");
    Check(editor.IsVisible && !table.IsVisible && editor.Text == before, "switching back preserves JSON");
    dialog.Width = dialog.MinWidth;
    dialog.UpdateLayout();
    Mode("Таблица");
    Wait(() => table.ItemsSource != null);
    Check(table.SelectedIndex == 2 && table.Columns[1].Width.Value == 153, "table preserves row and column size across view changes");
    app.ApplyAppearance(new AppearanceSettings(FontSize: 20));
    dialog.UpdateLayout();
    using (var frame = dialog.CaptureRenderedFrame()!)
    {
        if (screenshots != null) frame.Save(Path.Combine(screenshots, "json-table-narrow.png"));
        Check(table.GetVisualDescendants().OfType<ScrollBar>().Any(b => b.Orientation == Avalonia.Layout.Orientation.Horizontal &&
            b.IsEffectivelyVisible && b.Maximum > 0), "wide tables scroll horizontally with enlarged text");
    }
    app.ApplyAppearance(new());
    var amount = Find<TreeView>().Items.OfType<TreeViewItem>().Select(i => (CheckBox)i.Header!).Single(b => b.Tag is "Amount");
    amount.Focus();
    dialog.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    dialog.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    Wait(() => table.ItemsSource != null && table.Columns.Count == 6);
    Check(table.Columns.All(c => !Equals(c.Header, "Amount")) && !editor.Text.Contains("Amount"),
        "changing projection refreshes the table at minimum window width");
    var manual = dialog.GetVisualDescendants().OfType<CheckBox>().Single(b => Equals(b.Content, "Ручной ввод"));
    var expression = dialog.GetVisualDescendants().OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == "Выражение JMESPath");
    manual.Focus();
    dialog.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    dialog.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
    expression.Text = "items[?Amount > `100`]";
    Wait(() => table.Current?.Rows.Count == 0);
    Check(table.Columns.Count == 0 && dialog.GetVisualDescendants().OfType<TextBlock>()
        .Any(t => t.Text == "Массив пуст" && t.IsEffectivelyVisible), "empty result removes old columns and explains the empty table");
    expression.Text = "items[";
    Wait(() => editor.Text == "");
    Check(table.Current == null && table.ItemsSource == null, "invalid expression clears the previous table");
    expression.Text = "items[0].Amount";
    Wait(() => table.Current?.Rows.Count == 1);
    Check(table.Columns.Last().Header is "Значение", "a corrected manual query renders a scalar without switching views");
    dialog.Close();

    string large = "[{\"text\":\"" + new string('x', 121000) + "\"},{\"last\":5}]";
    var applied = JsonToolTransform.Show(owner, large);
    dialog = Dialog();
    editor = Find<ToolTextEditor>();
    Wait(() => editor.Document.TextLength > 0);
    string fullJson = editor.Text;
    Check(fullJson == JsonTransform.Evaluate(large, "@"), "the editor displays the complete large JSON result");
    editor.Find();
    Wait(() => editor.SearchPanel is { IsClosed: false });
    editor.SearchPanel.SearchPattern = "last";
    editor.SearchPanel.FindNext();
    Wait(() => editor.SelectedText == "last");
    Check(editor.SelectionStart > 120_000, "search selects a match beyond the former preview limit");
    table = Find<JsonResultTable>();
    Mode("Таблица");
    Wait(() => table.ItemsSource != null);
    Check(table.Columns.Last().Header is "last", "table includes the last field of the large result");
    var actions = dialog.GetVisualDescendants().OfType<Button>().ToArray();
    actions.Single(b => AutomationProperties.GetName(b) == "Копировать результат").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    var copied = dialog.Clipboard!.TryGetTextAsync();
    Wait(() => copied.IsCompleted);
    actions.Single(b => Equals(b.Content, "Применить к телу")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => applied.IsCompleted);
    Check(applied.Result == fullJson && copied.Result == fullJson, "copy and apply keep the complete JSON in table mode");
}

static void CheckPauseQueueWindow(MainWindow owner)
{
    Call(owner, "OpenPauseQueue", null, new RoutedEventArgs());
    var window = owner.OwnedWindows.Single(w => w.Title == "Очередь пауз");
    Check(!window.IsDialog && (window.Content is WindowChrome) == OperatingSystem.IsWindows() &&
        !owner.GetVisualDescendants().OfType<ModalScrim>().Any(),
        "the pause queue uses the shared Windows caption and remains modeless");
    if (window.Content is WindowChrome chrome)
    {
        CheckWindowCorners(window);
        Check(chrome.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("captionAction"))
            .Select(AutomationProperties.GetName).SequenceEqual(["Свернуть окно", "Развернуть окно", "Закрыть окно"]),
            "the modeless window keeps all three caption actions");
        // Headless windows do not enable the extended caption. Highlight the stroke to isolate it from the fill.
        chrome.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "WindowCaption")
            .SetCurrentValue(Visual.IsVisibleProperty, true);
        chrome.BorderBrush = Brushes.Lime;
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame()!;
        using var encoded = new MemoryStream();
        frame.Save(encoded);
        using var bitmap = SkiaSharp.SKBitmap.Decode(encoded.ToArray());
        bool HasStroke(int x)
        {
            var pixel = bitmap.GetPixel(x, 2);
            return pixel.Green > Math.Max(pixel.Red, pixel.Blue) + 60;
        }
        Check(HasStroke(3) && HasStroke(bitmap.Width - 4), "the caption leaves both rounded upper edges visible");
    }
    window.Close();
}

static void CheckWindowCorners(Window window)
{
    var chrome = (WindowChrome)window.Content!;
    var radius = chrome.CornerRadius;
    Check(chrome.ClipToBounds && radius.TopLeft > 0 && radius == new CornerRadius(radius.TopLeft) &&
        window.TransparencyLevelHint.Contains(WindowTransparencyLevel.Transparent),
        $"the normal {window.Title} window has four rounded corners");
    window.WindowState = WindowState.Maximized;
    Check(chrome.CornerRadius == default, $"maximized {window.Title} fills the screen corners");
    window.WindowState = WindowState.Normal;
    Check(chrome.CornerRadius == radius, $"restoring {window.Title} restores the rounded outline");
}

static void CheckJournalInspector(MainWindow owner)
{
    var session = Field<TraceSession>(owner, "session");
    string longValue = "a=" + new string('x', 160);
    string url = "https://a.test/inspect?value=" + new string('a', 450);
    session.Import([new(new Packet { Url = url, Headers = [new("Host", "a.test")] },
        new Packet { Status = 200, Text = "{}", Headers = [new("Set-Cookie", longValue), new("Set-Cookie", "b=2")] }, DateTimeOffset.Now, 42)]);
    Call(owner, "RefreshJournal");
    var grid = owner.FindControl<DataGrid>("Journal")!;
    grid.SelectedItem = grid.ItemsSource.Cast<Exchange>().Single(x => x.Request.Url == url);
    var tls = grid.Columns.OfType<DataGridTextColumn>().Single(column => Equals(column.Header, "TLS"));
    Check(tls.Binding is BindingBase { Mode: BindingMode.OneWay }, "TLS cells only read the recorded encryption state");
    var inspector = owner.FindControl<PacketInspector>("ResponseInspector")!;
    var tabs = inspector.FindControl<TabControl>("Tabs")!;
    Check(!tabs.Items.OfType<TabItem>().Any(item => Equals(item.Header, "Поиск")), "journal response omits query tab");
    var requestInspector = owner.FindControl<PacketInspector>("RequestInspector")!;
    CheckInspectorFind(owner, requestInspector, "Host");
    CheckInspectorFind(owner, inspector, "Set-Cookie");
    requestInspector.FindControl<TabControl>("Tabs")!.SelectedItem = requestInspector.FindControl<TabItem>("HeadersTab");
    tabs.SelectedItem = inspector.FindControl<TabItem>("HeadersTab");
    CheckHeaderSelection(owner, requestInspector, inspector, longValue);
    Check(owner.FindControl<UrlPreview>("ExchangeUrl")!.Text == url, "inspector keeps complete selectable URL");
    tabs.SelectedItem = inspector.FindControl<TabItem>("BodyTab");
    var transform = inspector.FindControl<Button>("TransformButton")!;
    var map = owner.FindControl<Button>("SelectedMapButton")!;
    Wait(() => transform.IsEffectivelyVisible && transform.Bounds.Width > 0 && map.Bounds.Width > 0);
    Check(map.Bounds.Size == new Size(22, 22) && transform.Bounds.Size == map.Bounds.Size
        && transform.Content is IconGlyph { Kind: "JsonBraces" }, "inspector actions are compact and JSON uses braces");
    var row = grid.GetVisualDescendants().OfType<DataGridRow>().Single(r => Equals(r.DataContext, grid.SelectedItem));
    var highlight = row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Rectangle>().Single(r => r.Name == "BackgroundRectangle");
    var app = (App)Application.Current!;
    var originalTheme = app.CurrentThemeKey;
    foreach (var theme in new[] { "Paper", "Studio", originalTheme })
    {
        app.ApplyTheme(theme);
        owner.UpdateLayout();
        row = grid.GetVisualDescendants().OfType<DataGridRow>().Single(r => Equals(r.DataContext, grid.SelectedItem));
        highlight = row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Rectangle>().Single(r => r.Name == "BackgroundRectangle");
        Check(grid.RowHeight == 31 && highlight.RadiusX == 0 && highlight.StrokeThickness == 0,
            $"journal row spacing and selection geometry stay unchanged in {theme}");
    }
    grid.CurrentColumn = grid.Columns[1];
    grid.Focus();
    var activeCell = row.GetVisualDescendants().OfType<DataGridCell>().Single(cell => cell.Classes.Contains(":current"));
    Check(activeCell.BorderThickness == new Thickness(0, 0, 0, 1)
        && !activeCell.GetVisualDescendants().OfType<Control>().Any(c => c.Name is "CurrencyVisual" or "FocusVisual"),
        "current journal cell uses an underline without a white focus frame");
    var history = new SocketHistory();
    var incoming = new SocketMessage(DateTimeOffset.Now, "От сервера", "text", 2, "{}"u8.ToArray());
    var ping = new SocketMessage(DateTimeOffset.Now, "От сервера", "ping", 8, [], "Доступны метаданные");
    var outgoing = new SocketMessage(DateTimeOffset.Now, "К серверу", "text", 2, "{}"u8.ToArray());
    var disconnect = new SocketMessage(DateTimeOffset.Now, "—", "disconnect", 0, [], "Соединение закрыто");
    history.Append(incoming);
    history.Append(ping);
    history.Append(disconnect);
    inspector.Show(new Exchange { Request = new Packet { Url = "wss://a.test/feed" }, Response = new Packet { Status = 101 }, Socket = history });
    var socket = inspector.FindControl<DataGrid>("SocketTable")!;
    Wait(() => socket.SelectedItem is SocketMessage && socket.GetVisualDescendants().OfType<DataGridRow>().Any(r => r.IsSelected));
    var socketRow = socket.GetVisualDescendants().OfType<DataGridRow>().Single(r => r.IsSelected);
    var socketHighlight = socketRow.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Rectangle>().Single(r => r.Name == "BackgroundRectangle");
    Check(socket.HeadersVisibility == DataGridHeadersVisibility.None && socket.Columns[0] is DataGridTemplateColumn
        && socketRow.GetVisualDescendants().OfType<IconGlyph>().Any(icon => icon is { Kind: "ArrowDown", Width: 12, Height: 12 }),
        "WebSocket events show a compact direction icon in the first column and no column headers");
    Check(socket.RowHeight == grid.RowHeight
        && Equals(socketRow.Foreground, row.Foreground) && Equals(socketRow.Background, row.Background)
        && Equals(socketHighlight.Fill, highlight.Fill) && Equals(socketHighlight.Stroke, highlight.Stroke)
        && socketHighlight.StrokeThickness == highlight.StrokeThickness && socketHighlight.RadiusX == highlight.RadiusX,
        "WebSocket events share journal row sizing, colors and selection outline");
    var direction = inspector.FindControl<ComboBox>("SocketDirectionFilter")!;
    var firstTab = inspector.FindControl<TabItem>("HeadersTab")!;
    var socketTab = inspector.FindControl<TabItem>("SocketTab")!;
    Point Position(Control control) => control.TranslatePoint(default, inspector)!.Value;
    double CenterY(Control control) => Position(control).Y + control.Bounds.Height / 2;
    bool FilterFitsHeader() => direction.IsEffectivelyVisible && direction.Bounds.Width > 0
        && Math.Abs(CenterY(direction) - CenterY(firstTab)) <= 2
        && Position(direction).Y + direction.Bounds.Height <= Position(socket).Y
        && Math.Abs(inspector.Bounds.Width - Position(direction).X - direction.Bounds.Width - 7) <= 1
        && tabs.Items.OfType<TabItem>().Where(tab => tab.IsEffectivelyVisible)
            .All(tab => Position(tab).X + tab.Bounds.Width <= Position(direction).X);
    Wait(FilterFitsHeader);
    inspector.MaxWidth = 420;
    Wait(() => inspector.Bounds.Width <= 420 && FilterFitsHeader());
    inspector.ClearValue(Control.MaxWidthProperty);
    tabs.SelectedItem = firstTab;
    Check(!direction.IsEffectivelyVisible, "WebSocket direction filter hides on other inspector tabs");
    tabs.SelectedItem = socketTab;
    Wait(FilterFitsHeader);
    Console.WriteLine("PASS WebSocket direction filter aligns with the tabs at the right edge, including in a narrow inspector");
    var socketEditor = (ToolTextEditor)inspector.FindControl<ContentControl>("SocketBodyHost")!.Content!;
    socket.SelectedItem = ping;
    direction.SelectedIndex = 1;
    Check(socket.ItemsSource.Cast<SocketMessage>().SequenceEqual([incoming, ping]) && ReferenceEquals(socket.SelectedItem, ping),
        "incoming WebSocket filter preserves a matching selection");
    Check(ping.Sample.Contains("ping · 8 Б") && socketEditor.Text.Contains("служебных кадров"),
        "metadata-only WebSocket events show the saved type, size and reason");
    direction.SelectedIndex = 2;
    Check(!socket.ItemsSource.Cast<SocketMessage>().Any() && socket.SelectedItem is null && socketEditor.Text.Length == 0,
        "empty WebSocket filter clears the previous selection and preview");
    history.Append(outgoing);
    inspector.RefreshSocket();
    Wait(() => socket.ItemsSource.Cast<SocketMessage>().SequenceEqual([outgoing]));
    Check(socket.ItemsSource.Cast<SocketMessage>().SequenceEqual([outgoing]) && Equals(socket.SelectedItem, outgoing),
        "live WebSocket events respect the active filter");
    direction.SelectedIndex = 0;
    Check(socket.ItemsSource.Cast<SocketMessage>().SequenceEqual([incoming, ping, disconnect, outgoing]),
        "resetting the WebSocket filter restores all events in order");
    var capturedPong = new SocketMessage(DateTimeOffset.Now, "От сервера", "pong", 3, [0x00, 0xFF, 0x41]);
    history.Append(capturedPong);
    inspector.RefreshSocket();
    Wait(() => socket.ItemsSource.Cast<SocketMessage>().Contains(capturedPong));
    socket.SelectedItem = capturedPong;
    Check(capturedPong.Sample.Contains("pong · 3 Б") && socketEditor.Text == "00FF41",
        "WebSocket inspector opens saved control frame bytes as hex");
    var socketSearch = inspector.FindControl<TextBox>("SocketSearch")!;
    var socketCount = inspector.FindControl<TextBlock>("SocketCount")!;
    var closeSocketSearch = inspector.FindControl<Button>("CloseSocketSearchButton")!;
    var socketSearchPanel = inspector.FindControl<Border>("SocketSearchPanel")!;
    var findModifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
    void PressFind()
    {
        owner.KeyPress(Key.F, findModifier, PhysicalKey.F, "f");
        owner.KeyRelease(Key.F, findModifier, PhysicalKey.F, "f");
    }
    void OpenFrameSearch()
    {
        Check(socket.Focus(), "WebSocket frame list accepts focus");
        PressFind();
        Wait(() => socketSearchPanel.IsEffectivelyVisible && socketSearch.IsFocused && closeSocketSearch.Bounds.Height > 0);
    }
    var searchBytes = System.Text.Encoding.UTF8.GetBytes(new string('x', 170) + "Сигнал");
    var receivedMatch = new SocketMessage(DateTimeOffset.Now, "От сервера", "text", (ulong)searchBytes.Length, searchBytes);
    history.Append(receivedMatch);
    inspector.RefreshSocket();
    Check(!socketSearchPanel.IsEffectivelyVisible, "WebSocket content search starts hidden");
    owner.UpdateLayout();
    inspector.MaxWidth = 300;
    OpenFrameSearch();
    owner.UpdateLayout();
    CheckInspectorSearchSize(socketSearchPanel, socketSearch, "WebSocket list search");
    double searchCenterShift = CenterY(socketSearch) - CenterY(closeSocketSearch);
    Check(Position(socketSearchPanel).Y + socketSearchPanel.Bounds.Height <= Position(socket).Y && Math.Abs(searchCenterShift) <= 1,
        "WebSocket search and its close button sit above the results in a narrow inspector");
    owner.KeyTextInput("сигнал");
    Wait(() => socket.ItemsSource.Cast<SocketMessage>().SequenceEqual([receivedMatch]));
    Check(!receivedMatch.Sample.Contains("Сигнал") && socketCount.Text == "Найдено: 1" &&
        Equals(socket.SelectedItem, receivedMatch) && socketEditor.Text.EndsWith("Сигнал"),
        "WebSocket search matches full frame content case-insensitively and opens the result");
    direction.SelectedIndex = 2;
    Check(!socket.ItemsSource.Cast<SocketMessage>().Any() && socketCount.Text == "Найдено: 0" &&
        socketEditor.Text.Length == 0, "WebSocket search combines with the direction filter");
    var sentMatch = receivedMatch with { Direction = "К серверу" };
    history.Append(sentMatch);
    history.Append(outgoing);
    inspector.RefreshSocket();
    Wait(() => socket.ItemsSource.Cast<SocketMessage>().SequenceEqual([sentMatch]));
    Check(socketCount.Text == "Найдено: 1", "new WebSocket frames are searched with the active filters");
    owner.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    owner.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    Wait(() => socket.ItemsSource.Cast<SocketMessage>().SequenceEqual([outgoing, sentMatch, outgoing]));
    Check(!socketSearchPanel.IsEffectivelyVisible && socket.IsKeyboardFocusWithin && socketCount.Text == "Показано: 3",
        "closing WebSocket search restores table focus and preserves the direction filter");
    direction.SelectedIndex = 0;
    OpenFrameSearch();
    socketSearch.Text = "ff41";
    Wait(() => socket.ItemsSource.Cast<SocketMessage>().SequenceEqual([capturedPong]));
    Check(socketEditor.Text == "00FF41", "WebSocket search includes hex payloads");
    socketSearch.Text = "служебных кадров";
    Wait(() => !socket.ItemsSource.Cast<SocketMessage>().Any());
    Check(socketCount.Text == "Найдено: 0", "WebSocket content search excludes metadata-only reasons");
    socketSearch.Text = "0fF";
    Wait(() => socket.ItemsSource.Cast<SocketMessage>().SequenceEqual([capturedPong]));
    Check(socketCount.Text == "Найдено: 1", "hex search accepts mixed case and a match starting on the second nibble");
    socketSearch.Text = "служебных кадров";
    socketSearch.Text = "сигнал";
    Wait(() => socket.ItemsSource.Cast<SocketMessage>().SequenceEqual([receivedMatch, sentMatch]));
    Check(socketCount.Text == "Найдено: 2", "changing queries quickly publishes only the latest WebSocket matches");
    socket.SelectedItem = receivedMatch;
    Check(socketEditor.TextArea.Focus(), "WebSocket frame content accepts focus");
    PressFind();
    var frameSearch = socketEditor.SearchPanel;
    Wait(() => !frameSearch.IsClosed && frameSearch.GetVisualDescendants().OfType<TextBox>()
        .Any(box => box.Name == "PART_searchTextBox" && box.IsFocused));
    owner.KeyTextInput("Сигнал");
    Wait(() => socketEditor.SelectedText == "Сигнал");
    Check(socketSearchPanel.IsEffectivelyVisible && socketSearch.Text == "сигнал"
        && socket.ItemsSource.Cast<SocketMessage>().SequenceEqual([receivedMatch, sentMatch]),
        "Ctrl+F in the selected WebSocket frame works while the list search is active");
    owner.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    owner.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    Wait(() => frameSearch.IsClosed);
    Check(socketSearchPanel.IsEffectivelyVisible && socketSearch.Text == "сигнал",
        "Escape in the frame closes only the focused search");
    OpenFrameSearch();
    closeSocketSearch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => !socketSearchPanel.IsEffectivelyVisible && socket.ItemsSource.Cast<SocketMessage>().Contains(receivedMatch));
    var binaryPreview = new byte[32 * 1024];
    binaryPreview[^1] = 0xff;
    var binaryFrame = new SocketMessage(DateTimeOffset.Now, "От сервера", "binary", (ulong)binaryPreview.Length, binaryPreview);
    history.Append(binaryFrame);
    inspector.RefreshSocket();
    Wait(() => socket.ItemsSource.Cast<SocketMessage>().Contains(binaryFrame));
    socket.SelectedItem = binaryFrame;
    Check(!socketEditor.WordWrap && socketEditor.Text == Convert.ToHexString(binaryPreview),
        "large WebSocket frames preserve contiguous, searchable hex without wrapping");

    void ShowSocket(SocketHistory frames) => inspector.Show(new Exchange
    {
        Request = new Packet { Url = "wss://a.test/frames" }, Response = new Packet { Status = 101 }, Socket = frames
    });

    using var reading = new ManualResetEventSlim();
    using var releaseRead = new ManualResetEventSlim();
    int readThread = 0;
    var pending = new SocketHistory(1, _ =>
    {
        readThread = Environment.CurrentManagedThreadId;
        reading.Set();
        if (!releaseRead.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Test WebSocket read was not released");
        return (1, 0, [binaryFrame]);
    }, SocketConnectionState.Closed);
    var nextMatch = receivedMatch with { Time = receivedMatch.Time.AddTicks(1) };
    var lastMatch = sentMatch with { Time = sentMatch.Time.AddTicks(2) };
    var stored = new SocketHistory(3, previous => previous < 0
        ? (3, 0, [receivedMatch, outgoing, sentMatch])
        : (6, 2, [nextMatch, incoming, lastMatch]), SocketConnectionState.Closed);
    try
    {
        ShowSocket(pending);
        Wait(() => reading.IsSet);
        Check(readThread != Environment.CurrentManagedThreadId, "stored WebSocket history is read off the UI thread");
        ShowSocket(stored);
    }
    finally { releaseRead.Set(); }
    Wait(() => socket.ItemsSource.Cast<SocketMessage>().SequenceEqual([receivedMatch, outgoing, sentMatch]));
    Check(!socket.ItemsSource.Cast<SocketMessage>().Contains(binaryFrame), "switching connections discards an older in-flight read");

    OpenFrameSearch();
    socketSearch.Text = "сигнал";
    Wait(() => socket.ItemsSource.Cast<SocketMessage>().SequenceEqual([receivedMatch, sentMatch]));
    socket.SelectedItem = sentMatch;
    var framesView = (System.Collections.Specialized.INotifyCollectionChanged)socket.ItemsSource;
    int notifications = 0;
    framesView.CollectionChanged += (_, _) => notifications++;
    stored.SetDiskTotal(6);
    inspector.RefreshSocket();
    Wait(() => socket.ItemsSource.Cast<SocketMessage>().SequenceEqual([sentMatch, nextMatch, lastMatch]));
    Check(ReferenceEquals(socket.SelectedItem, sentMatch) && socketCount.Text?.StartsWith("Найдено: 3") == true
        && socketCount.Text.EndsWith(": 2") && notifications <= 2,
        "batched WebSocket eviction and live search keep frame order, selection and dropped count");
    inspector.ClearValue(Control.MaxWidthProperty);
    var composer = new PacketInspector();
    composer.Configure(true);
    Check(composer.FindControl<TabItem>("QueryTab")!.IsVisible, "composer retains its query tab");
    grid.SelectedItem = null;
}

static void CheckHeaderSelection(MainWindow owner, PacketInspector request, PacketInspector response, string longValue)
{
    var requestRows = request.FindControl<HeaderTable>("HeaderRows")!;
    var rows = response.FindControl<HeaderTable>("HeaderRows")!;
    Wait(() => Cells(requestRows, "HeaderValue").Length == 1 && Cells(rows, "HeaderValue").Length == 2);
    var values = Cells(rows, "HeaderValue");
    var names = Cells(rows, "HeaderName");
    response.MaxWidth = 250;
    Wait(() => response.Bounds.Width <= 250 && values[0].TextLayout.TextLines.Count > 1);
    Check(values[0].TextLayout.TextLines.All(line => !line.HasCollapsed) &&
        values[0].TextLayout.TextLines.Sum(line => line.Length) == longValue.Length &&
        values[0].FindAncestorOfType<Border>()!.Bounds.Height > values[1].FindAncestorOfType<Border>()!.Bounds.Height,
        "long header values wrap by default in a narrow inspector and the short row stays compact");

    string firstRow = $"Set-Cookie: {longValue}";
    string allRows = firstRow + Environment.NewLine + "Set-Cookie: b=2";
    Drag(Position(values[0], 2), Position(values[0], 65));
    Check(Copy() == longValue[2..65], "dragging across wrapped lines copies the selected part of a header value");
    Drag(Position(names[0], 0), Position(values[0], longValue.Length));
    Check(Copy() == firstRow, "dragging from the name to the end of the value copies the entire header row");
    Drag(Position(values[1], 1), Position(values[0], longValue.Length - 2));
    Check(Copy() == longValue[^2..] + Environment.NewLine + "Set-Cookie: b", "reverse drag selects text across header rows");
    Command("Выделить значение");
    Check(Copy() == "b=2", "the context menu selects only the clicked header value");
    Command("Выделить строку");
    Check(Copy() == "Set-Cookie: b=2", "the context menu selects the clicked name and value");
    Shortcut(Key.A, PhysicalKey.A);
    Check(Copy() == allRows && names.All(cell => cell.SelectedText == "Set-Cookie") && values[0].SelectedText == longValue,
        "select all highlights and copies repeated headers in wire order");
    var app = (App)Application.Current!;
    string originalTheme = app.CurrentThemeKey;
    foreach (string theme in new[] { "Paper", "Midnight" })
    {
        app.ApplyTheme(theme);
        owner.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        using var rendered = owner.CaptureRenderedFrame()!;
        using var stream = new MemoryStream();
        rendered.Save(stream);
        stream.Position = 0;
        using var bitmap = SkiaSharp.SKBitmap.Decode(stream);
        var point = values[0].TranslatePoint(new Point(2, 2), owner)!.Value;
        var color = ((ISolidColorBrush)values[0].SelectionBrush!).Color;
        Check(bitmap.GetPixel((int)point.X, (int)point.Y) == new SkiaSharp.SKColor(color.R, color.G, color.B),
            $"header text selection is visible in {theme}");
    }
    app.ApplyTheme(originalTheme);
    Check(requestRows.Focus(), "the request headers table takes keyboard focus");
    Shortcut(Key.A, PhysicalKey.A);
    Check(Copy() == "Host: a.test", "select all and copy also work in the request inspector");
    response.ClearValue(Control.MaxWidthProperty);

    static SelectableTextBlock[] Cells(HeaderTable table, string name) => table.GetVisualDescendants()
        .OfType<SelectableTextBlock>().Where(cell => cell.Name == name).ToArray();

    Point Position(SelectableTextBlock cell, int index)
    {
        var rect = cell.TextLayout.HitTestTextPosition(index);
        return cell.TranslatePoint(new Point(rect.X + 0.1, rect.Center.Y), owner)!.Value;
    }

    void Drag(Point start, Point end)
    {
        owner.MouseMove(start);
        owner.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        owner.MouseMove(end, RawInputModifiers.LeftMouseButton);
        owner.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
    }

    void Command(string title)
    {
        var point = Position(values[1], 1);
        owner.MouseMove(point);
        owner.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
        owner.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
        var menu = rows.ContextMenu!;
        Wait(() => menu.IsOpen);
        menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, title)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
    }

    void Shortcut(Key key, PhysicalKey physicalKey)
    {
        var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        owner.KeyPress(key, modifier, physicalKey, null);
        owner.KeyRelease(key, modifier, physicalKey, null);
    }

    string? Copy()
    {
        Shortcut(Key.C, PhysicalKey.C);
        var copied = owner.Clipboard!.TryGetTextAsync();
        Wait(() => copied.IsCompleted);
        return copied.GetAwaiter().GetResult();
    }
}

static void CheckInspectorFind(MainWindow owner, PacketInspector inspector, string needle)
{
    var tabs = inspector.FindControl<TabControl>("Tabs")!;
    var modifier = OperatingSystem.IsMacOS() ? Avalonia.Input.RawInputModifiers.Meta : Avalonia.Input.RawInputModifiers.Control;
    foreach (string name in new[] { "HeadersTab", "RawTab" })
    {
        var tab = inspector.FindControl<TabItem>(name)!;
        tabs.SelectedItem = tab;
        Wait(() => tab.IsLoaded && tab.Bounds.Width > 0);
        Check(tab.Focus(), $"{needle}: focus {name}");
        owner.KeyPress(Avalonia.Input.Key.F, modifier, Avalonia.Input.PhysicalKey.F, "f");
        owner.KeyRelease(Avalonia.Input.Key.F, modifier, Avalonia.Input.PhysicalKey.F, "f");
        var host = inspector.FindControl<ContentControl>(name == "RawTab" ? "RawHost" : "HeaderSearchHost")!;
        var editor = (ToolTextEditor)host.Content!;
        Wait(() => editor.GetVisualDescendants().OfType<TextBox>().Any(b => b.Name == "PART_searchTextBox" && b.IsFocused));
        owner.KeyTextInput(needle);
        Wait(() => editor.SelectedText == needle);
        Check(editor.IsReadOnly && editor.SelectionLength == needle.Length, $"{needle}: keyboard search selects a match in {name}");
        owner.KeyPress(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null);
        owner.KeyRelease(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null);
        Wait(() => editor.SearchPanel.IsClosed);
        if (name == "HeadersTab")
            inspector.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "К таблице заголовков"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}

static void CheckRawInspectors(MainWindow owner)
{
    var journal = owner.FindControl<DataGrid>("Journal")!;
    journal.SelectedItem = journal.ItemsSource.Cast<Exchange>().First();
    CheckRawBackground(owner, owner.FindControl<PacketInspector>("ResponseInspector")!, "Signal", checkMatchContrast: true);
    CheckRawBackground(owner, owner.FindControl<PacketInspector>("RequestInspector")!, "Midnight");
    CheckRawBackground(owner, owner.FindControl<PacketInspector>("RequestInspector")!, "Harbor");
    CheckRawBackground(owner, owner.FindControl<PacketInspector>("ResponseInspector")!, "Paper");
    journal.SelectedItem = null;
}

static void CheckInspectorSearchSize(Border frame, TextBox field, string caption)
{
    var inset = field.TranslatePoint(default, frame)!.Value;
    double bottomInset = frame.Bounds.Height - inset.Y - field.Bounds.Height;
    Check(frame.Bounds.Height == 30 && field.Bounds.Height == 22 && inset.X == 5 && inset.Y == 4 && bottomInset == 4,
        $"{caption} has a 30-pixel frame, 22-pixel field and the existing insets");
}

static void CheckRawBackground(MainWindow owner, PacketInspector inspector, string theme, bool checkMatchContrast = false)
{
    var app = (App)Application.Current!;
    app.ApplyTheme(theme);
    inspector.FindControl<TabControl>("Tabs")!.SelectedItem = inspector.FindControl<TabItem>("RawTab");
    var rawFrame = inspector.FindControl<Border>("RawFrame")!;
    var rawEditor = (ToolTextEditor)inspector.FindControl<ContentControl>("RawHost")!.Content!;
    Wait(() => rawEditor.IsLoaded && rawEditor.Bounds.Width > 0);
    owner.MouseMove(rawEditor.TranslatePoint(new Rect(rawEditor.Bounds.Size).Center, owner)!.Value);
    Wait(() => rawEditor.IsPointerOver);
    rawEditor.TextArea.Focus();
    Check(rawFrame.IsKeyboardFocusWithin && Equals(rawEditor.Background, app.Resources["Surface"])
        && Equals(rawFrame.BorderBrush, app.Resources["Focus"]), $"Raw keeps theme surface and focus border ({theme})");
    CheckFieldSurface(owner.FindControl<TextBox>("UrlSearch")!);
    inspector.FindControl<TabControl>("Tabs")!.SelectedItem = inspector.FindControl<TabItem>("BodyTab");
    var editor = (ToolTextEditor)inspector.FindControl<TabItem>("BodyTab")!.Content!;
    Wait(() => editor.IsEffectivelyVisible && editor.TextArea.TextView.Bounds.Width > 0 && editor.TextArea.IsLoaded);
    editor.LoadInspectorText($"{{\"theme\":\"{theme} {theme}\"}}", json: true);
    editor.Focus();
    editor.Find();
    Wait(() => owner.GetVisualDescendants().OfType<TextBox>().Any(b => b.Name == "PART_searchTextBox" && b.IsEffectivelyVisible));
    var searchBox = owner.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "PART_searchTextBox" && b.IsEffectivelyVisible);
    var searchPanel = editor.SearchPanel;
    var searchFrame = searchPanel.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_Border");
    double CenterY(Control control) => control.TranslatePoint(new Rect(control.Bounds.Size).Center, searchPanel)!.Value.Y;
    searchBox.Clear();
    owner.UpdateLayout();
    CheckInspectorSearchSize(searchFrame, searchBox, $"Search panel ({theme})");
    var watermark = searchBox.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Text == "Найти" && b.IsEffectivelyVisible);
    Check(Math.Abs(CenterY(searchBox) - CenterY(searchFrame)) <= 1
        && Math.Abs(CenterY(watermark) - CenterY(searchFrame)) <= 1,
        $"empty search field and hint are centered within the panel ({theme}, frame {CenterY(searchFrame)}, field {CenterY(searchBox)}, hint {CenterY(watermark)})");
    searchBox.Text = theme;
    CheckFieldSurface(searchBox);
    var presenter = searchBox.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().Single();
    var center = presenter.TranslatePoint(new Rect(presenter.Bounds.Size).Center, searchBox)!.Value.Y;
    Check(Math.Abs(center - searchBox.Bounds.Height / 2) <= 1, $"typed inspector search text is vertically centered ({theme})");
    var searchActions = searchPanel.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("inspectorSearchAction")).ToArray();
    var searchIcons = searchActions.Select(b => b.Content).OfType<IconGlyph>().ToArray();
    var status = searchPanel.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Name == "SearchStatus");
    Wait(() => status.IsEffectivelyVisible && status.Bounds.Width > 0);
    Check(searchActions.Length == 6 && searchActions.All(action => Math.Abs(CenterY(action) - CenterY(searchFrame)) <= 1
        && action.VerticalContentAlignment == global::Avalonia.Layout.VerticalAlignment.Center)
        && searchIcons.Length == 3 && searchIcons.All(icon => icon.Foreground is not null && Math.Abs(CenterY(icon) - CenterY(searchFrame)) <= 1)
        && Math.Abs(CenterY(status) - CenterY(searchFrame)) <= 1,
        $"inspector search controls, icons and status share the center of the panel ({theme})");
    if (!checkMatchContrast)
    {
        searchPanel.Close();
        return;
    }

    // The current result has a selection background. Other matches must use the theme's search brush.
    editor.LoadInspectorText("""
        {
          "OperationTypeId": 0,
          "TotalPLInstr": 1.6934,
          "MarketValueInstr": 22.82,
          "MarketValueByRiskInstr": 22.82
        }
        """, json: true);
    searchBox.Text = "Instr";
    Wait(() => editor.SelectedText == "Instr");
    foreach (var palette in App.Themes)
    {
        app.ApplyTheme(palette.Key);
        owner.UpdateLayout();
        using var snapshot = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(360, 135));
        snapshot.Render(editor);
        using var encoded = new MemoryStream();
        snapshot.Save(encoded);
        encoded.Position = 0;
        using var bitmap = SkiaSharp.SKBitmap.Decode(encoded);
        var marker = ((Avalonia.Media.ISolidColorBrush)editor.SearchResultsBrush).Color;
        Check(bitmap.Pixels.Contains(new SkiaSharp.SKColor(marker.R, marker.G, marker.B)),
            $"JSON search paints the match background in {palette.Key}");
        var foregrounds = new[] { "Ink", "SelectionInk", "JsonKey", "JsonString", "JsonNumber", "JsonLiteral", "JsonNull", "JsonPunctuation" };
        Check(Equals(editor.SearchResultsBrush, app.Resources["InspectorSearchMatch"]) &&
            foregrounds.All(key => Contrast(marker, ((Avalonia.Media.ISolidColorBrush)app.Resources[key]!).Color) >= 4.5),
            $"inspector search match stays readable in {palette.Key}");
    }
    app.ApplyTheme(theme);
    searchPanel.Close();

    void CheckFieldSurface(TextBox field)
    {
        Wait(() => field.Bounds.Width > 0 && field.IsEffectivelyVisible);
        var border = field.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_BorderElement");
        var surface = ((Avalonia.Media.ISolidColorBrush)app.Resources[field.Name == "UrlSearch" ? "SearchField" : "Surface"]!).Color;
        bool MatchesSurface() => border.Background is Avalonia.Media.ISolidColorBrush brush && brush.Color == surface;

        owner.MouseMove(field.TranslatePoint(new Rect(field.Bounds.Size).Center, owner)!.Value);
        Wait(() => field.IsPointerOver);
        Check(MatchesSurface(), $"{field.Name} hover uses theme surface ({theme})");
        owner.Activate();
        Check(field.Focus(), $"{field.Name} receives keyboard focus ({theme})");
        var journal = owner.FindControl<DataGrid>("Journal")!;
        owner.MouseMove(journal.TranslatePoint(new Point(10, 10), owner)!.Value);
        Wait(() => !field.IsPointerOver);
        Check(field.IsFocused, $"{field.Name} retains keyboard focus ({theme})");
        Check(MatchesSurface() && border.BorderThickness.Top > 0 && border.BorderBrush != null,
            $"{field.Name} focus keeps theme surface and focus border ({theme})");
    }
}

static void CheckSearchIndex()
{
    var rows = new[] { new ComparedLine(1, "no hits", 1, ""), new ComparedLine(2, new string('a', 8192), 2, "aa") };
    var hits = DiffSearchResults.Find(rows, false, false, "aa", default);
    Check(hits.Count == 4096 && Enumerable.Range(0, hits.Count).All(i => hits[i] == (1, 2 * i, 2, false)), "all offsets across sparse search anchors");
    Check(DiffSearchResults.Find(rows, true, false, "aa", default).Count == 1, "search stays on its side");
    try { DiffSearchResults.Find(rows, false, false, "a", new CancellationToken(true)); }
    catch (OperationCanceledException) { Console.WriteLine("PASS canceled search"); return; }
    throw new Exception("Search ignored cancellation");
}

static void CheckDurationEditor(MainWindow owner)
{
    (Window Dialog, DurationPaletteEditor Editor) Open()
    {
        Call(owner, "EditDurationSettings", null, new RoutedEventArgs());
        var dialog = owner.OwnedWindows.Single(w => w.Title == "Цвета в столбце «Длительность»");
        return (dialog, dialog.GetVisualDescendants().OfType<DurationPaletteEditor>().Single());
    }
    static void Press(Window window, string label) =>
        window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, label))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    var (dialog, editor) = Open();
    var picker = editor.GetVisualDescendants().OfType<Button>().First(b => b.Flyout is Flyout);
    var palette = (Flyout)picker.Flyout!;
    palette.ShowAt(picker);
    var blue = ((Panel)palette.Content!).Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Синий");
    blue.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    var draft = editor.Read()!;
    var sample = editor.GetVisualDescendants().OfType<ContentControl>().Single(c => c.Classes.Contains("durationBadge"));
    Check(draft.Intervals[0].Color == "#5488D4" && sample.Background is Avalonia.Media.ISolidColorBrush brush
        && brush.Color == Avalonia.Media.Color.Parse("#5488D4"), "palette selection updates interval and journal preview");
    var limit = editor.GetVisualDescendants().OfType<TextBox>().First(b => AutomationProperties.GetName(b) == "Верхняя граница, мс");
    limit.Text = "0";
    Press(dialog, "Сохранить");
    Check(dialog.IsVisible && editor.Read() == null, "invalid duration threshold keeps the editor open");
    limit.Text = "75";
    Press(dialog, "Сохранить");
    Wait(() => !dialog.IsVisible);
    (dialog, editor) = Open();
    Check(editor.Read()!.Intervals[0] == new JournalDurationPalette.Interval(75, "#5488D4"), "saved duration settings reopen");
    Press(dialog, "+ Интервал");
    Check(editor.Read()!.Intervals.Length == draft.Intervals.Length + 1, "new interval follows the last threshold");
    Press(dialog, "По умолчанию");
    Check(editor.Read()!.Intervals.SequenceEqual(JournalDurationPalette.Defaults.Intervals), "restore duration defaults in draft");
    Press(dialog, "Отмена");
    (dialog, editor) = Open();
    Check(editor.Read()!.Intervals[0].BelowMs == 75, "cancel preserves saved duration settings");
    Press(dialog, "Отмена");
}

static void CaptureDelayRules(MainWindow owner, RuleEngine engine, Control delays, string screenshots)
{
    Directory.CreateDirectory(screenshots);
    var app = (App)Application.Current!;
    var theme = app.CurrentThemeKey;
    var size = owner.ClientSize;
    var set = engine.Read();
    void Capture(string name)
    {
        Dispatcher.UIThread.RunJobs();
        owner.UpdateLayout();
        using var frame = owner.CaptureRenderedFrame()!;
        frame.Save(Path.Combine(screenshots, $"delay-{name}.png"));
    }

    try
    {
        app.ApplyTheme("Studio");
        owner.MouseMove(new Point(640, 395));
        owner.Width = 1067;
        owner.Height = 500;
        Capture("empty");
        set.Delays.Add(new() { Name = "Котировки инструментов", Method = "GET",
            Pattern = "https://api.example.com/market/instruments/quotes", DelayMs = 3000 });
        engine.Save(set);
        Capture("off");
        set.DelaysEnabled = true;
        set.Delays.Add(new() { Name = "Отправка заявки", Method = "POST",
            Pattern = "https://api.example.com/trading/orders", DelayMs = 1500, Enabled = false });
        set.Delays.Add(new() { Name = "Данные рынка", Method = "GET",
            Pattern = "https://api.example.com/market/*", MatchKind = "Mask", DelayMs = 500 });
        engine.Save(set);
        Capture("on");
        Check(delays.GetVisualDescendants().OfType<TextBlock>().Any(label =>
            label.IsEffectivelyVisible && label.Text == "Отмечено 2 из 3"), "delay count follows external rule changes");
        owner.Width = owner.MinWidth;
        set.Delays[0].Name = "GET /market/instruments/quotes/available-instruments";
        set.Delays[0].Pattern += "?sort=ascending&include=marketPrice,change,previousClose";
        engine.Save(set);
        foreach (var key in new[] { "Studio", "Midnight", "Harbor" })
        {
            app.ApplyTheme(key);
            Capture($"narrow-{key}");
            var scroll = delays.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "TableScroll");
            Check(scroll.Extent.Width <= scroll.Viewport.Width + 1, $"long URL leaves the delay visible in {key}");
        }
        app.ApplyAppearance(new AppearanceSettings(FontSize: 20));
        Capture("large-font");
    }
    finally
    {
        app.ApplyAppearance(new());
        app.ApplyTheme(theme);
        owner.Width = size.Width;
        owner.Height = size.Height;
    }
}

static void CheckRuleEditors(MainWindow owner, string? screenshots)
{
    const string url = "https://example.test/items";
    var engine = Field<TraceSession>(owner, "session").Rules;
    var initial = engine.Read();
    var map = new MapRule { Name = "Items", Pattern = url, Enabled = false, Headers = [new("X-Example", "original")] };
    engine.SaveMap(map, "original"u8.ToArray());
    var script = new ScriptRule
    {
        Name = "Доступность товаров", Pattern = "https://api.example.test/catalog/inventory/products?region=77&currency=RUB",
        Method = "GET", Enabled = false, Format = ScriptRule.HooksFormat, ProxymanCode = """
            function onResponse(context, url, request, response) {
                const items = response.body.items;
                for (const item of items) {
                    if (item.stock > 0) {
                        item.available = true;
                    }
                }
                console.log("Проверено товаров", items.length);
                return response;
            }
            """
    };
    var breakpoint = new BreakpointRule { Name = "Items", Pattern = url, Enabled = false };
    var legacyBreakpoint = new BreakpointRule { Name = "Legacy", Host = "example.test", Path = "/legacy", Enabled = false };
    var set = engine.Read();
    set.Scripts.Add(script);
    set.Breakpoints.Add(breakpoint);
    set.Breakpoints.Add(legacyBreakpoint);
    foreach (var tool in Enum.GetValues<RuleTool>()) ToolRuleList.SetToolEnabled(set, tool, false);
    engine.Save(set);

    static Button FindButton(Control control, string label) => control.GetVisualDescendants().OfType<Button>()
        .Single(button => Equals(button.Content, label) || AutomationProperties.GetName(button) == label);
    static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static CheckBox EnabledRule(Control control) => control.GetVisualDescendants().OfType<CheckBox>()
        .Single(check => Equals(check.Content, "Правило включено"));

    static ComboBox Mode(Control view) => view.GetVisualDescendants().OfType<ComboBox>()
        .Single(combo => AutomationProperties.GetName(combo) == "Режим URL");
    void CaptureEditor(Window window, string name)
    {
        if (screenshots == null) return;
        Directory.CreateDirectory(screenshots);
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame()!;
        frame.Save(Path.Combine(screenshots, $"editor-{name}.png"));
    }

    var app = (App)Application.Current!;
    string previousTheme = app.CurrentThemeKey;
    app.ApplyTheme("Studio");
    var source = new Exchange { Id = 42, Request = new() { Method = "GET", Url = "https://api.example.com/orders/42?details=true" },
        Response = new() { Status = 200, Text = """{"status":"created"}""" } };
    foreach (var entry in new Exchange?[] { null, source })
    {
        foreach (var action in new[] { "OpenMapEditor", "OpenScriptEditor", "EditDelay", "EditBreakpoint" })
        {
            Call(owner, action, null, entry);
            var popup = owner.OwnedWindows.SingleOrDefault(w => w.IsVisible);
            Control view = popup ?? Field<Control>(owner, "activeWorkspace");
            owner.UpdateLayout();
            if (action == "OpenScriptEditor") Press(FindButton(view, "Настроить правило"));
            Wait(() => { (popup ?? owner).UpdateLayout(); return view.GetVisualDescendants().OfType<ComboBox>()
                .Any(combo => AutomationProperties.GetName(combo) == "Режим URL" && combo.IsEffectivelyVisible); });
            Check(Equals(Mode(view).SelectedItem, "Маска") && (entry == null ||
                view.GetVisualDescendants().OfType<TextBox>().Any(box => box.Text == entry.Request.Url)),
                $"{action} defaults to a mask and preserves the source URL (journal={entry != null})");
            if (entry != null) CaptureEditor(popup ?? owner, action);
            if (popup != null && action == "EditBreakpoint" && entry != null)
            {
                Press(FindButton(popup, "Сохранить"));
                Wait(() => !popup.IsVisible);
                Check(engine.Read().Breakpoints.Any(rule => rule.Pattern == entry.Request.Url && rule.MatchKind == "Mask"),
                    "a new breakpoint saves the URL as a mask");
            }
            else if (popup != null) { popup.Close(false); Wait(() => !popup.IsVisible); }
            else Call(owner, "CloseWorkspace", view);
        }
    }
    app.ApplyTheme(previousTheme);

    Call(owner, "OpenMapEditor", map, null);
    var mapEditor = Field<Control>(owner, "activeWorkspace");
    owner.UpdateLayout();
    Check(Equals(Mode(mapEditor).SelectedItem, "Точный URL"), "existing map retains exact matching");
    var mapSave = FindButton(mapEditor, "Сохранить");
    Wait(() => mapEditor.GetVisualDescendants().OfType<ToolTextEditor>().Any());
    var body = mapEditor.GetVisualDescendants().OfType<ToolTextEditor>().Single();
    Check(!mapSave.IsEnabled, "unchanged map cannot be saved");
    body.Text = "changed";
    Check(mapSave.IsEnabled, "changing a map body enables save");
    body.Text = "original";
    Check(!mapSave.IsEnabled, "restoring a map body disables save again");
    mapEditor.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 1;
    Wait(() => mapEditor.GetVisualDescendants().OfType<DataGrid>().Any());
    var headers = mapEditor.GetVisualDescendants().OfType<DataGrid>().Single();
    Wait(() => headers.GetVisualDescendants().OfType<DataGridRow>().Any(row => row.IsEffectivelyVisible));
    headers.SelectedIndex = 0;
    headers.CurrentColumn = headers.Columns[1];
    headers.Focus();
    Check(headers.BeginEdit(), "map header cell enters edit mode");
    Wait(() => headers.GetVisualDescendants().OfType<TextBox>().Any());
    var value = headers.GetVisualDescendants().OfType<TextBox>().Single();
    value.Text = "changed";
    Check(mapSave.IsEnabled, "typing in a map header enables save before leaving its cell");
    headers.CancelEdit();
    Check(!mapSave.IsEnabled, "cancelling the header edit disables save");
    EnabledRule(mapEditor).IsChecked = true;
    var mapWarning = FindButton(mapEditor, "Включить инструмент");
    Check(mapWarning.IsEffectivelyVisible && !engine.Read().MapsEnabled, "enabling a map rule warns about the disabled tool");
    Press(mapWarning);
    Check(!mapWarning.IsEffectivelyVisible && engine.Read().MapsEnabled && !engine.Read().Maps.Single().Enabled,
        "warning action enables the map tool without saving the draft");
    Press(mapSave);
    Check(!mapSave.IsEnabled && engine.Read().Maps.Single().Enabled, "saving a map resets the draft");
    Call(owner, "CloseWorkspace", mapEditor);

    var toolsMenu = owner.FindControl<Menu>("CaptionMenu")!.Items.OfType<MenuItem>()
        .Single(item => Equals(item.Header, "_Инструменты"));
    toolsMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Задержка"))
        .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    var delays = Field<Control>(owner, "activeWorkspace");
    bool Shows(string text) => delays.GetVisualDescendants().OfType<TextBlock>()
        .Any(label => label.IsEffectivelyVisible && label.Text?.Contains(text) == true);
    Wait(() => Shows("Правил пока нет"));
    Check(Shows("Правила задержки") && Shows("Задержка ответа") &&
        !FindButton(delays, "Изменить").IsEnabled && !FindButton(delays, "Удалить").IsEnabled,
        "empty delay list identifies the rules and disables selection actions");
    Press(FindButton(delays, "Создать правило"));
    var delayEditor = owner.OwnedWindows.Single(w => w.Title == "Задержка");
    TextBox Input(Window window, string name) => window.GetVisualDescendants().OfType<TextBox>()
        .Single(box => AutomationProperties.GetName(box) == name);
    Input(delayEditor, "Название правила").Text = "Каталог";
    Input(delayEditor, "URL").Text = url;
    var duration = Input(delayEditor, "Задержка ответа, мс");
    duration.Text = "-1";
    var saveDelay = FindButton(delayEditor, "Сохранить");
    Press(saveDelay);
    Check(delayEditor.IsVisible && engine.Read().Delays.Count == 0, "invalid delay keeps the draft open");
    duration.Text = "450";
    Press(FindButton(delayEditor, "Включить инструмент"));
    Press(saveDelay);
    Wait(() => !delayEditor.IsVisible);
    var saved = engine.Read();
    Check(saved.DelaysEnabled && saved.Delays.Single() is { Pattern: url, MatchKind: "Mask", Name: "Каталог", DelayMs: 450, Enabled: true }
        && saved.Maps.Single().Enabled, "saving a delay preserves its URL, duration and independent map rule");
    Press(FindButton(delays, "Изменить"));
    delayEditor = owner.OwnedWindows.Single(w => w.Title == "Задержка");
    duration = Input(delayEditor, "Задержка ответа, мс");
    Check(duration.Text == "450", "the delay reopens with its saved duration");
    duration.Text = "0";
    Press(FindButton(delayEditor, "Сохранить"));
    Wait(() => !delayEditor.IsVisible);
    Check(engine.Read().Delays.Single().DelayMs == 0, "a zero delay is saved");
    Wait(() => Shows("Отмечено 1 из 1") && Shows("0 мс"));
    void ToggleWithSpace(Control control)
    {
        Check(control.Focus(), "rule control accepts keyboard focus");
        owner.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        owner.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
    }
    ToggleWithSpace(delays.GetVisualDescendants().OfType<ToggleButton>().Single(button => button.Name == "Power"));
    Wait(() => Shows("Задержка ответов выключена"));
    Check(!engine.Read().DelaysEnabled && engine.Read().Delays.Single().Enabled && Shows("Отмечено 1 из 1"),
        "switching off delay preserves the checked rule");
    ToggleWithSpace(delays.GetVisualDescendants().OfType<ListBoxItem>().Single(row => row.IsEffectivelyVisible));
    Wait(() => Shows("Отмечено 0 из 1"));
    Check(!engine.Read().Delays.Single().Enabled && engine.Read().Maps.Single().Enabled, "delays toggle independently of maps");
    Wait(() => delays.GetVisualDescendants().OfType<CheckBox>().Any(box => box.IsEffectivelyVisible && box.Bounds.Width > 0));
    var check = delays.GetVisualDescendants().OfType<CheckBox>().Single(box => box.IsEffectivelyVisible);
    var mark = check.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Box");
    var heading = delays.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == "Применять");
    var point = mark.TranslatePoint(new Rect(mark.Bounds.Size).Center, owner)!.Value;
    Check(Math.Abs(point.X - heading.TranslatePoint(new Rect(heading.Bounds.Size).Center, owner)!.Value.X) <= 2,
        "rule checkbox is centered under its heading");
    owner.MouseMove(point);
    owner.MouseDown(point, MouseButton.Left);
    owner.MouseUp(point, MouseButton.Left);
    Wait(() => Shows("Отмечено 1 из 1"));
    Check(engine.Read().Delays.Single().Enabled && !engine.Read().DelaysEnabled,
        "the checkbox enables the rule without enabling the tool");
    Press(FindButton(delays, "Удалить"));
    var confirm = owner.OwnedWindows.Single(w => w.Title == "Удалить правило?");
    Press(FindButton(confirm, "Отмена"));
    Wait(() => !confirm.IsVisible);
    Check(engine.Read().Delays.Count == 1, "cancelling deletion keeps the selected delay");
    Press(FindButton(delays, "Удалить"));
    Press(FindButton(owner.OwnedWindows.Single(w => w.Title == "Удалить правило?"), "Удалить"));
    Wait(() => Shows("Правил пока нет"));
    Check(engine.Read().Delays.Count == 0 && engine.Read().Maps.Count == 1, "deleting a delay keeps the map");
    if (screenshots != null) CaptureDelayRules(owner, engine, delays, screenshots);
    Call(owner, "CloseWorkspace", delays);

    Call(owner, "OpenScriptEditor", script, null);
    var scriptEditor = Field<Control>(owner, "activeWorkspace");
    owner.UpdateLayout();
    Check(Equals(Mode(scriptEditor).SelectedItem, "Точный URL"), "existing script retains exact matching");
    var scriptFormat = scriptEditor.GetVisualDescendants().OfType<ComboBox>()
        .Single(combo => AutomationProperties.GetName(combo) == "Формат скрипта");
    Check(Equals(scriptFormat.SelectedItem, "JavaScript Hooks") && !scriptFormat.Items.Contains("Proxyman") &&
        scriptEditor.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible &&
            label.Text == "Поддерживает скрипты Proxyman с функциями onRequest и onResponse."),
        "hooks rules show the new name and the Proxyman compatibility hint");
    var hooksCode = scriptEditor.GetVisualDescendants().OfType<ToolTextEditor>()
        .Single(control => AutomationProperties.GetName(control) == "Код скрипта JavaScript Hooks");
    Check(!Mode(scriptEditor).IsEffectivelyVisible && hooksCode.IsEffectivelyVisible, "hooks starts with compact rule controls");
    double editorWidth = hooksCode.Bounds.Width;
    CaptureEditor(owner, "JavaScriptHooks");
    ToggleWithSpace(FindButton(scriptEditor, "Скрыть консоль"));
    Wait(() => { owner.UpdateLayout(); return hooksCode.Bounds.Width > editorWidth + 100; });
    Press(FindButton(scriptEditor, "Показать консоль"));
    Press(FindButton(scriptEditor, "Настроить правило"));
    scriptFormat.SelectedItem = ScriptRule.NativeFormat;
    owner.UpdateLayout();
    Check(Mode(scriptEditor).IsEffectivelyVisible && !hooksCode.IsEffectivelyVisible,
        "switching to TraceDesk preserves expanded settings");
    Press(FindButton(scriptEditor, "Свернуть"));
    if (screenshots != null)
    {
        double width = owner.Width;
        app.ApplyTheme("Studio");
        owner.Width = 1060;
        CaptureEditor(owner, "TraceDesk");
        scriptFormat.SelectedItem = "Конструктор";
        CaptureEditor(owner, "BuilderCompact");
        scriptFormat.SelectedItem = "JavaScript Hooks";
        CaptureEditor(owner, "HooksStudio");
        owner.Width = 830;
        app.ApplyTheme("Harbor");
        CaptureEditor(owner, "HooksNarrow");
        app.ApplyAppearance(new AppearanceSettings(FontSize: 20));
        CaptureEditor(owner, "HooksLarge");
        var hideConsole = FindButton(scriptEditor, "Скрыть консоль");
        Check(hideConsole.TranslatePoint(new Point(hideConsole.Bounds.Width, 0), scriptEditor)!.Value.X <= scriptEditor.Bounds.Width + 1,
            "console toggle fits the narrow editor with large fonts");
        app.ApplyAppearance(new());
        owner.Width = width;
        app.ApplyTheme(previousTheme);
    }
    scriptFormat.SelectedItem = "JavaScript Hooks";
    owner.UpdateLayout();
    Check(!Mode(scriptEditor).IsEffectivelyVisible && hooksCode.IsEffectivelyVisible && hooksCode.Text == script.ProxymanCode,
        "returning to hooks preserves the code and compact header");
    var scriptSave = FindButton(scriptEditor, "Сохранить");
    var runOnRequest = scriptEditor.GetVisualDescendants().OfType<CheckBox>().Single(check => Equals(check.Content, "Запрос"));
    Check(!scriptSave.IsEnabled, "unchanged script cannot be saved");
    runOnRequest.IsChecked = false;
    Check(scriptSave.IsEnabled, "changing a script handler toggle enables save");
    runOnRequest.IsChecked = true;
    Check(!scriptSave.IsEnabled, "restoring a script handler toggle disables save");
    Call(owner, "CloseWorkspace", scriptEditor);

    Call(owner, "EditBreakpoint", breakpoint, null);
    var dialog = owner.OwnedWindows.Single(window => window.Title == "Брейкпоинт");
    var breakpointSave = FindButton(dialog, "Сохранить");
    Check(!breakpointSave.IsEnabled, "unchanged breakpoint cannot be saved");
    EnabledRule(dialog).IsChecked = true;
    Check(breakpointSave.IsEnabled && FindButton(dialog, "Включить инструмент").IsEffectivelyVisible,
        "enabling a breakpoint rule shows the warning and enables save");
    Press(breakpointSave);
    Wait(() => !dialog.IsVisible);
    Check(engine.Read().Breakpoints.Single(rule => rule.Id == breakpoint.Id) is { Pattern: url, MatchKind: "Exact" },
        "editing a breakpoint preserves its exact URL");
    Call(owner, "EditBreakpoint", legacyBreakpoint, null);
    var legacyDialog = owner.OwnedWindows.Single(window => window.Title == "Брейкпоинт");
    EnabledRule(legacyDialog).IsChecked = true;
    Press(FindButton(legacyDialog, "Сохранить"));
    Wait(() => !legacyDialog.IsVisible);
    Check(engine.Read().Breakpoints.Single(rule => rule.Id == legacyBreakpoint.Id) is
        { Pattern: null, Host: "example.test", Path: "/legacy", Enabled: true },
        "editing a legacy breakpoint preserves its host and path");

    CheckRuleLists(owner, engine, screenshots);
    engine.Save(initial);
}

static void CheckRuleLists(MainWindow owner, RuleEngine engine, string? screenshots)
{
    var app = (App)Application.Current!;
    var previous = (app.CurrentThemeKey, owner.Width, owner.Height);
    const string url = "https://api.example.com/orders/*";
    var data = new RuleSet
    {
        Maps = [
            new() { Name = "Список заявок", Pattern = url, MatchKind = "Mask", Method = "GET", Status = 200 },
            new() { Name = "Ошибка при создании", Pattern = url, MatchKind = "Mask", Method = "POST", Status = 503, Enabled = false }
        ],
        Breakpoints = [
            new() { Name = "Проверка заявки", Pattern = url, MatchKind = "Mask", Method = "POST", Stage = "Request" },
            new() { Name = "Проверка статуса", Host = "api.example.com", Path = "/orders", Stage = "Response", Method = "GET", Enabled = false }
        ],
        Scripts = [
            new() { Name = "Проверка ответа", Method = "GET", Pattern = url, MatchKind = "Mask" },
            new() { Name = "Журнал изменений", Method = "POST", Pattern = "https://api.example.com/orders", Enabled = false }
        ]
    };
    void Capture(string name)
    {
        if (screenshots == null) return;
        Dispatcher.UIThread.RunJobs();
        owner.UpdateLayout();
        using var frame = owner.CaptureRenderedFrame()!;
        frame.Save(Path.Combine(screenshots, $"rules-{name}.png"));
        var scroll = Field<ToolRuleList>(owner, "activeWorkspace").GetVisualDescendants()
            .OfType<ScrollViewer>().Single(control => control.Name == "TableScroll");
        var origin = scroll.TranslatePoint(default, owner)!.Value;
        int left = (int)origin.X, top = (int)origin.Y;
        int right = left + (int)scroll.Bounds.Width - 1, bottom = top + (int)scroll.Bounds.Height - 1;
        using var encoded = new MemoryStream();
        frame.Save(encoded);
        encoded.Position = 0;
        using var pixels = SkiaSharp.SKBitmap.Decode(encoded);
        var line = pixels.GetPixel(left - 1, top + 12);
        bool OnCurve(int x, int y)
        {
            var sample = pixels.GetPixel(x, y);
            return Math.Abs(sample.Red - line.Red) + Math.Abs(sample.Green - line.Green) +
                Math.Abs(sample.Blue - line.Blue) < 30;
        }
        Check(OnCurve(left + 1, top) && OnCurve(right - 1, top) &&
            OnCurve(left + 1, bottom) && OnCurve(right - 1, bottom) &&
            pixels.GetPixel(left + 15, bottom) != line && pixels.GetPixel(left + 15, bottom + 1) == line,
            $"{name} keeps all four rounded corners and a single bottom border");
    }

    foreach (var (kind, detail) in new[] { (RuleTool.Maps, "200"), (RuleTool.Breakpoints, "Запрос"), (RuleTool.Scripts, "Маска") })
    {
        owner.Width = 1067;
        owner.Height = 500;
        app.ApplyTheme("Studio");
        engine.Save(new RuleSet());
        Call(owner, "OpenRuleList", kind);
        var view = Field<ToolRuleList>(owner, "activeWorkspace");
        Button Action(string caption) => view.GetVisualDescendants().OfType<Button>().Single(button =>
            AutomationProperties.GetName(button) == caption);
        bool Shows(string text) => view.GetVisualDescendants().OfType<TextBlock>().Any(label =>
            label.IsEffectivelyVisible && label.Text == text);
        Wait(() => Shows("Правил пока нет"));
        Check(Action("Создать правило").IsEnabled && !Action("Изменить").IsEnabled && !Action("Удалить").IsEnabled,
            $"{kind} empty list only allows creating a rule");
        Capture($"{kind}-empty");
        ToolRuleList.SetToolEnabled(data, kind, false);
        engine.Save(data);
        Wait(() => Shows("Отмечено 1 из 2") && Shows(detail));
        var rows = view.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "Rows");
        var power = view.GetVisualDescendants().OfType<ToggleButton>().Single(button => button.Name == "Power");
        Capture($"{kind}-off");
        void KeyStroke(Control control, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            control.Focus();
            owner.KeyPress(key, modifiers, physical, null);
            owner.KeyRelease(key, modifiers, physical, null);
        }
        KeyStroke(rows.ContainerFromIndex(0)!, Key.Space, PhysicalKey.Space);
        Wait(() => Shows("Отмечено 0 из 2"));
        Check(!ToolRuleList.ToolEnabled(engine.Read(), kind) && !ToolRuleList.Rules(engine.Read(), kind).First().Enabled,
            $"{kind} toggling a rule does not enable its tool");
        data = engine.Read();
        foreach (var item in ToolRuleList.Rules(data, kind)) item.Enabled = true;
        engine.Save(data);
        Wait(() => Shows("Отмечено 2 из 2"));
        KeyStroke(power, Key.Space, PhysicalKey.Space);
        Wait(() => ToolRuleList.ToolEnabled(engine.Read(), kind));
        Check(ToolRuleList.Rules(engine.Read(), kind).All(rule => rule.Enabled), $"{kind} power preserves the checked rules");
        Capture($"{kind}-on");
        if (kind == RuleTool.Scripts)
        {
            Action("Дублировать").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => Shows("Отмечено 3 из 3") && rows.ContainerFromIndex(2) != null);
            var copy = engine.Read().Scripts.Last();
            Check(copy.Name.EndsWith(" (копия)") && ((ScriptRule)rows.SelectedItem!).Id == copy.Id,
                "script duplicate is selected");
            KeyStroke(rows.ContainerFromIndex(2)!, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            Wait(() => rows.SelectedIndex == 1 && rows.ContainerFromIndex(1) != null);
            Check(engine.Read().Scripts[1].Id == copy.Id && ((ScriptRule)rows.SelectedItem!).Id == copy.Id,
                "script priority and selection follow the moved copy");
        }
        owner.Width = owner.MinWidth;
        app.ApplyTheme("Harbor");
        Capture($"{kind}-narrow");
        Action("Удалить").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var confirm = owner.OwnedWindows.Single(w => w.Title == "Удалить правило?");
        confirm.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Удалить"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        int remaining = kind == RuleTool.Scripts ? 2 : 1;
        Wait(() => !confirm.IsVisible && rows.ItemCount == remaining);
        Check(ToolRuleList.Rules(engine.Read(), kind).Count() == remaining, $"{kind} deletion requires confirmation");
        Call(owner, "CloseWorkspace", view);
    }
    app.ApplyTheme(previous.CurrentThemeKey);
    owner.Width = previous.Width;
    owner.Height = previous.Height;
}

static T Field<T>(object target, string name) =>
    (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

static void Call(object target, string name, params object?[] args) =>
    target.GetType().GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
        .Single(x => x.Name == name && x.GetParameters().Length == args.Length).Invoke(target, args);

static void CheckTlsJournalRows(MainWindow owner)
{
    owner.Width = 830;
    owner.Height = 480;
    var session = Field<TraceSession>(owner, "session");
    foreach (var stage in new[] { ClientTlsStage.Handshake, ClientTlsStage.FirstRequest })
        Call(session, "RecordClientTlsFailure", new Uri("https://phone.example.test:8443"), new ClientOrigin(null, "192.168.1.15"),
            DateTimeOffset.UtcNow, 12L, stage, "Соединение закрыто");
    Call(owner, "RefreshJournal");
    var grid = owner.FindControl<DataGrid>("Journal")!;
    var status = grid.Columns.Single(column => Equals(column.Header, "Статус"));
    status.Width = new DataGridLength(status.MinWidth);
    foreach (var row in session.Snapshot().Where(row => row.IsTlsFailure))
    {
        Wait(() => grid.ItemsSource.Cast<Exchange>().Any(item => item.Id == row.Id));
        grid.SelectedItem = row;
        grid.ScrollIntoView(row, status);
        owner.UpdateLayout();
        var label = grid.GetVisualDescendants().OfType<TextBlock>().Single(item =>
            ReferenceEquals(item.DataContext, row) && item.Text == row.ShortJournalStatus);
        var cell = label.GetVisualAncestors().OfType<DataGridCell>().First();
        var right = label.TranslatePoint(new Point(label.TextLayout.Width, 0), cell)!.Value.X;
        Check(right <= cell.Bounds.Width + 1 && AutomationProperties.GetName(label) == row.JournalStatus,
            "compact TLS status fits minimum column with full accessible label: " + row.JournalStatus);
        Check(owner.FindControl<SelectableTextBlock>("ConnectionAddress")!.Text == "phone.example.test:8443" &&
            !owner.FindControl<UrlPreview>("ExchangeUrl")!.IsVisible && row.Request.Method == "" && row.Path == "",
            "TLS selection displays the real endpoint and no HTTP URL or path");
    }
}

static void CheckBugReport(MainWindow owner, string directory)
{
    Call(owner, "PrepareBugReport", null, new RoutedEventArgs());
    var report = owner.OwnedWindows.OfType<BugReportWindow>().Single();
    var description = report.FindControl<TextBox>("Description")!;
    var preview = report.FindControl<TextBox>("Preview")!;
    var runtime = report.FindControl<CheckBox>("RuntimeInfo")!;
    var capture = report.FindControl<CheckBox>("CaptureInfo")!;
    var app = (App)Application.Current!;
    var theme = app.CurrentThemeKey;
    try
    {
        report.Width = 430;
        report.Height = 390;
        foreach (string key in new[] { "Paper", "GrayDark", "Harbor" })
        {
            app.ApplyTheme(key);
            Wait(() => preview.Bounds.Height > 0 && runtime.IsEffectivelyVisible && capture.IsEffectivelyVisible);
        }
        description.Text = "Проблема при переключении вкладок\nШаг 2";
        Wait(() => preview.Text?.Contains("Шаг 2") == true);
        Check(preview.IsReadOnly && preview.Text!.Contains("Версия TraceDesk") && !preview.Text.Contains("Среда —") &&
            !preview.Text.Contains("Захват —") && !preview.Text.Contains(directory), "report begins with safe default fields");
        runtime.IsChecked = true;
        capture.IsChecked = true;
        Wait(() => preview.Text!.Contains("Среда —") && preview.Text.Contains("Захват —"));
        capture.IsChecked = false;
        string path = Path.Combine(directory, "report.md");
        var failed = report.SavePreview(Path.Combine(directory, "missing-directory", "report.md"));
        Wait(() => failed.IsCompleted);
        Check(failed.GetAwaiter().GetResult() == null && !owner.FindControl<Grid>("SavedReportNotice")!.IsVisible && report.FindControl<TextBlock>("ErrorText")!.IsVisible &&
            description.Text!.Contains("Шаг 2"), "report remains editable after a write failure");
        var saved = report.SavePreview(path);
        Wait(() => saved.IsCompleted);
        Check(saved.GetAwaiter().GetResult() == path && File.ReadAllText(path) == preview.Text && !preview.Text!.Contains("Захват —"),
            "retry saves exactly the visible Markdown with selected diagnostics");
        report.Close(saved.GetAwaiter().GetResult());
        var notice = owner.FindControl<Grid>("SavedReportNotice")!;
        Wait(() => notice.IsVisible);
        Check(owner.FindControl<TextBlock>("SavedReportName")!.Text!.Contains(Path.GetFileName(path)) &&
            !File.ReadAllText(path).Contains(path), "saved report identifies the chosen file without adding its path to Markdown");
        var copyPath = owner.FindControl<Button>("CopyReportPath")!;
        Wait(() => copyPath.IsFocused);
        copyPath.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var readPath = owner.Clipboard!.TryGetTextAsync();
        Wait(() => readPath.IsCompleted);
        Check(readPath.GetAwaiter().GetResult() == path, "copy report path uses the chosen local file");
        Call(owner, "PrepareBugReport", null, new RoutedEventArgs());
        var cancelled = owner.OwnedWindows.OfType<BugReportWindow>().Single();
        cancelled.Close();
        Wait(() => !owner.OwnedWindows.Contains(cancelled));
        Check(!notice.IsVisible, "cancelled report offers no previous file action");
    }
    finally { if (report.IsVisible) report.Close(); app.ApplyTheme(theme); }

    var request = owner.FindControl<PacketInspector>("RequestInspector")!;
    var response = owner.FindControl<PacketInspector>("ResponseInspector")!;
    var failure = new Exchange { Request = new Packet { Url = "https://phone.example.test/", Method = "", HttpVersion = "" },
        TlsError = "Соединение прервано клиентом.", TlsStage = ClientTlsStage.FirstRequest, Started = DateTimeOffset.Now };
    request.Show(failure);
    response.Show(failure);
    Check(!response.FindControl<TabControl>("Tabs")!.IsVisible && request.FindControl<SelectableTextBlock>("TlsFailureText")!.Text!.Contains("phone.example.test:443") &&
        response.FindControl<SelectableTextBlock>("TlsFailureText")!.Text!.Contains("Ожидание первого HTTP-запроса") &&
        response.FindControl<SelectableTextBlock>("TlsFailureText")!.Text!.Contains(failure.TlsError), "TLS panels display authority, observed stage and cause");
    var detail = response.FindControl<SelectableTextBlock>("TlsFailureText")!;
    var cert = response.FindControl<Button>("TlsCertificateSettings")!;
    Check(failure.ShortJournalStatus == "Закрыт" && failure.Path == "" && failure.JournalAddress == "phone.example.test:443" &&
        detail.Text!.Contains("TLS установлен") && !detail.Text.Contains("сертификат") && !cert.IsVisible,
        "closed TLS before HTTP has a compact status, endpoint and no handshake advice");
    var handshake = new Exchange { Request = new Packet { Url = "https://[::1]:8443/", Method = "" },
        TlsError = "Ошибка согласования.", TlsStage = ClientTlsStage.Handshake };
    foreach (var key in new[] { "Paper", "Harbor" })
    {
        app.ApplyTheme(key);
        response.Show(handshake);
        Check(handshake.ShortJournalStatus == "Сбой" && handshake.JournalAddress == "[::1]:8443" && cert.IsVisible &&
            detail.Text!.Contains(handshake.TlsError) && detail.Text.Contains("сертификат"), "handshake failure preserves diagnostic details in " + key);
    }
    cert.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => owner.OwnedWindows.Any(window => window.Title == "Сертификат HTTPS"));
    owner.OwnedWindows.Single(window => window.Title == "Сертификат HTTPS").Close();
    app.ApplyTheme(theme);
    request.Show(null);
    response.Show(null);
    Check(response.FindControl<TabControl>("Tabs")!.IsVisible && !response.FindControl<ScrollViewer>("TlsFailurePanel")!.IsVisible,
        "ordinary HTTP tabs return after leaving TLS row");
    Console.WriteLine("PASS  Bug report preview, categories, retry, themes and TLS inspector");
}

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

static double Contrast(Color first, Color second)
{
    static double Linear(byte channel)
    {
        double value = channel / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
    static double Luminance(Color color) => 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    double a = Luminance(first);
    double b = Luminance(second);
    return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
}

sealed class CaptureTestSettings : IUserProxySettings
{
    public int Writes { get; private set; }
    public bool RejectWrites { get; set; }
    private ProxyProfile current = new(1, "", "original");
    public ProxyProfile Read() => current;
    public void Write(ProxyProfile state)
    {
        Writes++;
        current = RejectWrites ? throw new IOException("Test profile write failure") : state;
    }
}
