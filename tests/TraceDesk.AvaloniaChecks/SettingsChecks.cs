using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static class SettingsChecks
{
    internal static Window Open(MainWindow owner, string? section = null)
    {
        owner.FindControl<MenuItem>("SettingsMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var dialog = owner.OwnedWindows.Single(w => w.Title == "Настройки");
        if (section != null)
            dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == section)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return dialog;
    }

    internal static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException(detail);
    }

    internal static T Get<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(x => x.Name == name);
    internal static Button ButtonByLabel(Window window, string label) =>
        window.GetVisualDescendants().OfType<Button>().Single(x => Equals(x.Content, label));
    internal static void Click(Button button)
    {
        Check(button.IsEffectivelyEnabled, $"Disabled button {button.Name} {button.Content}");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    internal static void Press(Window window, string label) => Click(ButtonByLabel(window, label));

    internal static void Run(MainWindow owner, string profile, TraceSession session, Action<Func<bool>> wait, string? shots)
    {
        static ModalScrim? Scrim(Window window) => window.GetVisualDescendants().OfType<ModalScrim>().SingleOrDefault();

        void CheckFocusedCaption(Window window, Control field, string suffix = "")
        {
            using var frame = window.CaptureRenderedFrame()!;
            if (shots != null) frame.Save(Path.Combine(shots, $"connection-focus-{field.Name}{suffix}.png"));
            using var encoded = new MemoryStream();
            frame.Save(encoded);
            encoded.Position = 0;
            using var pixels = SkiaSharp.SKBitmap.Decode(encoded);
            // Sample the empty padding just before the caption, away from the text itself.
            var origin = field.TranslatePoint(new Point(11, 0), window)!.Value;
            int x = (int)origin.X, y = (int)origin.Y;
            var surface = pixels.GetPixel(x, y - 3);
            var fill = pixels.GetPixel(x, y + 4);
            Check(Enumerable.Range(y, 2).All(row => pixels.GetPixel(x, row) == surface || pixels.GetPixel(x, row) == fill),
                $"The focus border must not cross the caption of {field.Name}");
        }

        var app = (App)Application.Current!;
        // Headless startup skips OpenJournal, which normally loads the palette.
        app.ApplyTheme(app.CurrentThemeKey);
        owner.Activate();
        owner.UpdateLayout();
        var settings = owner.FindControl<MenuItem>("SettingsMenu")!;
        if (shots != null)
        {
            Directory.CreateDirectory(shots);
            owner.MouseMove(new Point(700, 300));
            owner.FindControl<DataGrid>("Journal")!.Focus(NavigationMethod.Pointer);
            string entryTheme = app.CurrentThemeKey;
            foreach (var theme in new[] { "Studio", "Paper", "Midnight", "Harbor" })
            {
                app.ApplyTheme(theme);
                using var frame = owner.CaptureRenderedFrame()!;
                frame.Save(Path.Combine(shots, $"settings-entry-{theme}.png"));
            }
            app.ApplyTheme(entryTheme);
        }
        var center = settings.TranslatePoint(new Rect(settings.Bounds.Size).Center, owner)!.Value;
        owner.MouseMove(center);
        Check(owner.OwnedWindows.Count == 0 && !settings.IsSubMenuOpen, "Hover does not open Settings");
        owner.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        owner.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
        wait(() => owner.OwnedWindows.Any(w => w.Title == "Настройки"));
        var dialog = owner.OwnedWindows.Single();
        Check(!settings.IsSubMenuOpen && Get<NumericUpDown>(dialog, "ProxyPort") != null &&
            !Get<Button>(dialog, "SettingsMcp").IsEnabled, "One click opens Connection and MCP is unavailable without its service");
        var network = Get<ComboBox>(dialog, "NetworkProxyAddress");
        var timing = Get<ComboBox>(dialog, "CaptureTimingMode");
        var proxyPort = Get<NumericUpDown>(dialog, "ProxyPort");
        var copyAddress = dialog.GetVisualDescendants().OfType<Button>().Single(button =>
            AutomationProperties.GetName(button) == "Скопировать текущий адрес прокси");
        Check(!copyAddress.IsEffectivelyVisible, "A stopped proxy has no address to copy");
        session.Start(0);
        try
        {
            timing.SelectedIndex = (int)TimingMode.Diagnostic;
            proxyPort.Value = session.Port;
            dialog.UpdateLayout();
            Check(network.Bounds.Width > 0 && network.Bounds.Size == timing.Bounds.Size &&
                network.Bounds.Height == proxyPort.Bounds.Height && network.Bounds.Height == 36 &&
                network.TranslatePoint(default, dialog)!.Value.X == timing.TranslatePoint(default, dialog)!.Value.X,
                "Connection selectors align with each other and match the port height");
            Check(network.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "127.0.0.1") &&
                timing.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "DNS, TCP, TLS"),
                "The closed selectors show the selected IP and diagnostic protocols separately");
            if (shots != null)
            {
                string entryTheme = app.CurrentThemeKey;
                dialog.MouseMove(timing.TranslatePoint(new Rect(timing.Bounds.Size).Center, dialog)!.Value);
                foreach (var theme in new[] { "Studio", "Paper", "Midnight", "Harbor" })
                {
                    app.ApplyTheme(theme);
                    using var frame = dialog.CaptureRenderedFrame()!;
                    frame.Save(Path.Combine(shots, $"connection-{theme}.png"));
                }
                app.ApplyTheme(entryTheme);
            }
            proxyPort.Value = session.Port == 18124 ? 18125 : 18124;
            Check(copyAddress.IsEffectivelyVisible, "Running proxy shows the copy action");
            Click(copyAddress);
            var address = dialog.Clipboard!.TryGetTextAsync();
            wait(() => address.IsCompleted);
            Check(address.GetAwaiter().GetResult() == $"127.0.0.1:{session.Port}", "Copy uses the live address even with a pending port");
        }
        finally
        {
            var stopping = session.StopAsync();
            wait(() => stopping.IsCompleted);
            stopping.GetAwaiter().GetResult();
        }
        timing.Focus(NavigationMethod.Tab);
        dialog.KeyPress(Key.F4, RawInputModifiers.None, PhysicalKey.F4, null);
        wait(() => timing.IsDropDownOpen);
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        wait(() => !timing.IsDropDownOpen);
        Check(dialog.IsVisible && timing.SelectedIndex == (int)TimingMode.Diagnostic,
            "Escape closes the timing list without discarding the draft or closing Settings");
        Click(Get<Button>(dialog, "SettingsHttps"));
        Press(dialog, "Отмена");
        wait(() => !dialog.IsVisible);
        owner.Activate();
        var modifiers = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        owner.KeyPress(Key.OemComma, modifiers, PhysicalKey.Comma, ",");
        owner.KeyRelease(Key.OemComma, modifiers, PhysicalKey.Comma, ",");
        dialog = owner.OwnedWindows.Single(w => w.Title == "Настройки");
        Check(Get<TextBox>(dialog, "SettingsHttpsHosts") != null, "The shortcut reopens the last section in the same session");
        Click(Get<Button>(dialog, "SettingsConnection"));
        Press(dialog, "Отмена");
        wait(() => !dialog.IsVisible);

        // The headless lifetime only applies the zoom transform when the window opens.
        app.ApplyAppearance(new AppearanceSettings(FontSize: 20, Scale: 150));
        dialog = Open(owner);
        wait(() => Get<ScrollViewer>(dialog, "SettingsScroll").Bounds.Width > 0);
        var scrim = Scrim(owner)!;
        wait(() => scrim.Bounds.Size == owner.ClientSize);
        Check(!scrim.IsHitTestVisible && !scrim.Focusable && Scrim(dialog) == null,
            "The scrim covers only the owner without intercepting input or focus");
        Check(dialog.Content is WindowChrome { ClipToBounds: true, CornerRadius.TopLeft: > 0 } chrome &&
            chrome.CornerRadius == new CornerRadius(chrome.CornerRadius.TopLeft) &&
            dialog.TransparencyLevelHint.Contains(WindowTransparencyLevel.Transparent) && dialog.CanResize,
            "The resizable modal clips the caption and body to the same rounded outline");
        dialog.Width = 560;
        dialog.Height = 420;
        var scroll = Get<ScrollViewer>(dialog, "SettingsScroll");
        wait(() => dialog.ClientSize == new Size(560, 420) && Get<ComboBox>(dialog, "SettingsPagePicker").IsVisible &&
            scroll.Extent.Height > scroll.Viewport.Height);
        network = Get<ComboBox>(dialog, "NetworkProxyAddress");
        timing = Get<ComboBox>(dialog, "CaptureTimingMode");
        proxyPort = Get<NumericUpDown>(dialog, "ProxyPort");
        Check(network.Bounds.Width == proxyPort.Bounds.Width && timing.Bounds.Width == network.Bounds.Width,
            "Both selectors use the full row when the port stacks below the network address");
        var save = ButtonByLabel(dialog, "Сохранить");
        Check(save.TranslatePoint(new Point(0, save.Bounds.Height), dialog)!.Value.Y <= dialog.ClientSize.Height,
            "The footer stays in the viewport at large scale");
        timing.SelectedIndex = (int)TimingMode.Diagnostic;
        dialog.UpdateLayout();
        var diagnostic = timing.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Диагностика соединений");
        var detail = timing.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "DNS, TCP, TLS");
        Check(detail.Bounds.Top >= diagnostic.Bounds.Bottom && diagnostic.Bounds.Height > 0,
            $"The protocol list moves below the label when the scaled value is too wide ({detail.Bounds}, {diagnostic.Bounds})");
        if (shots != null)
        {
            // Leave room above the input for the caption on its border.
            scroll.Offset = new Vector(0, timing.TranslatePoint(default, scroll)!.Value.Y - 24);
            using var frame = dialog.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(shots, "connection-narrow.png"));
        }
        timing.SelectedIndex = (int)session.Timings;
        var picker = Get<ComboBox>(dialog, "SettingsPagePicker");
        picker.SelectedItem = picker.Items.OfType<ComboBoxItem>().Single(x => Equals(x.Content, "Хранение"));
        var bodyLimit = Get<NumericUpDown>(dialog, "JournalLimitBodyMebibytes");
        wait(() => bodyLimit.Bounds.Width > 0 && bodyLimit.Bounds.Width <= scroll.Viewport.Width);
        Check(bodyLimit.Value == 1 && bodyLimit.Minimum == 1 && bodyLimit.Maximum == 64,
            "The per-body limit defaults to 1 MiB and fits the compact storage page");
        bodyLimit.Value = 64;
        Check(save.IsEnabled, "Changing just the body limit enables Save");
        dialog.Width = 440;
        dialog.Height = 500;
        picker.SelectedItem = picker.Items.OfType<ComboBoxItem>().Single(x => Equals(x.Content, "Журнал"));
        var narrowBody = Get<CheckBox>(dialog, "RepeatIgnoreBody");
        var narrowQuery = Get<CheckBox>(dialog, "RepeatIgnoreQuery");
        wait(() => dialog.ClientSize == new Size(440, 500) && narrowQuery.Bounds.Width > 0 &&
            narrowQuery.Bounds.Top >= narrowBody.Bounds.Bottom);
        narrowQuery.BringIntoView();
        dialog.UpdateLayout();
        Check(narrowQuery.Bounds.Width <= scroll.Viewport.Width && narrowBody.Bounds.Width <= scroll.Viewport.Width,
            "The repeat options stack and fit at large scale");
        if (shots != null)
        {
            using var frame = dialog.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(shots, "journal-repeats-narrow.png"));
        }
        picker.SelectedIndex = 0;
        Press(dialog, "Отмена");
        wait(() => !dialog.IsVisible && Scrim(owner) == null);
        app.ApplyAppearance(new());

        dialog = Open(owner);
        var port = Get<NumericUpDown>(dialog, "ProxyPort");
        var originalPort = port.Value;
        save = ButtonByLabel(dialog, "Сохранить");
        Check(!save.IsEnabled, "An untouched settings window cannot be saved");
        var editorPort = port.GetVisualDescendants().OfType<TextBox>().Single();
        dialog.Activate();
        wait(() => Get<ComboBox>(dialog, "NetworkProxyAddress").IsKeyboardFocusWithin);
        foreach (var name in new[] { "CaptureTimingMode", "NetworkProxyAddress" })
        {
            var selector = Get<ComboBox>(dialog, name);
            Check(selector.Focus(NavigationMethod.Tab), $"{name} receives keyboard focus");
            CheckFocusedCaption(dialog, selector);
        }
        Check(editorPort.Focus(), "Port editor receives focus");
        CheckFocusedCaption(dialog, port);
        if (shots != null)
        {
            string entryTheme = app.CurrentThemeKey;
            app.ApplyTheme("Studio");
            CheckFocusedCaption(dialog, port, "-Studio");
            app.ApplyTheme(entryTheme);
        }
        editorPort.SelectAll();
        dialog.KeyTextInput("80000");
        Check(port.Text == "80000" && save.IsEnabled, $"Invalid input updates the draft ({editorPort.Text}, {port.Text}, {port.Value}, {save.IsEnabled})");
        Click(save);
        Check(dialog.IsVisible && dialog.GetVisualDescendants().OfType<TextBlock>().Any(x =>
            x.IsEffectivelyVisible && x.Text?.Contains("укажите целое число") == true),
            "An out-of-range port cannot save the previous numeric value");
        port.Value = 18124;
        wait(() => save.IsEnabled && Get<TextBlock>(dialog, "SettingsNextAddress").Text == "127.0.0.1:18124");
        Click(Get<Button>(dialog, "SettingsJournal"));
        var depth = Get<NumericUpDown>(dialog, "RepeatDepthMinutes");
        Get<NumericUpDown>(dialog, "RepeatWindowMinutes").Value = 120;
        depth.Value = 25;
        var ignoreBody = Get<CheckBox>(dialog, "RepeatIgnoreBody");
        var ignoreQuery = Get<CheckBox>(dialog, "RepeatIgnoreQuery");
        Check(ignoreBody.IsChecked == false && ignoreQuery.IsChecked == false, "Repeat matching is strict by default");
        wait(() => ignoreBody.Bounds.Width > 0 && dialog.GetVisualDescendants().OfType<CheckBox>()
            .Any(box => Equals(box.Content, "Включать в журнал") && box.IsFocused));
        Check(ignoreBody.Focus(NavigationMethod.Tab), "The repeat body option receives focus");
        dialog.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        dialog.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Check(ignoreBody.IsChecked == true && ignoreQuery.IsChecked == false, "Space toggles only the focused repeat option");
        dialog.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        dialog.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Check(ignoreQuery.IsFocused, "Tab reaches the URL query option");
        if (shots != null)
        {
            string entryTheme = app.CurrentThemeKey;
            foreach (var theme in new[] { "Paper", "Midnight", "Harbor" })
            {
                app.ApplyTheme(theme);
                using var frame = dialog.CaptureRenderedFrame()!;
                frame.Save(Path.Combine(shots, $"journal-repeats-{theme}.png"));
            }
            app.ApplyTheme(entryTheme);
        }
        Click(Get<Button>(dialog, "SettingsConnection"));
        Check(Get<NumericUpDown>(dialog, "ProxyPort").Value == 18124, "Navigation preserves the connection draft");
        string originalTheme = app.CurrentThemeKey;
        foreach (var theme in new[] { "Paper", "Midnight", "Harbor" })
        {
            app.ApplyTheme(theme);
            using var frame = dialog.CaptureRenderedFrame();
            Check(frame != null && save.IsEffectivelyVisible && Equals(Scrim(owner)?.Background, app.Resources["ModalScrimBrush"]),
                $"Settings and their backdrop follow {theme}");
        }
        app.ApplyTheme(originalTheme);
        dialog.Activate();
        Get<ComboBox>(dialog, "NetworkProxyAddress").Focus();
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        wait(() => !dialog.IsVisible && Scrim(owner) == null);

        dialog = Open(owner, "SettingsHttps");
        var editor = Get<TextBox>(dialog, "SettingsHttpsHosts");
        editor.Text = "example.org/path";
        Click(Get<Button>(dialog, "SettingsConnection"));
        Check(Get<NumericUpDown>(dialog, "ProxyPort").Value == originalPort, "Cancel discarded the port change");
        Click(Get<Button>(dialog, "SettingsJournal"));
        depth = Get<NumericUpDown>(dialog, "RepeatDepthMinutes");
        Check(depth.Value == 60 && Get<NumericUpDown>(dialog, "RepeatWindowMinutes").Value == 60 &&
            Get<CheckBox>(dialog, "RepeatIgnoreBody").IsChecked == false,
            "Cancel discarded changes across sections");
        depth.Value = 12;
        Get<NumericUpDown>(dialog, "RepeatWindowMinutes").Value = 90;
        var include = dialog.GetVisualDescendants().OfType<TextBox>()
            .Single(x => AutomationProperties.GetName(x) == "Список включённых хостов");
        include.Text = "api.example.org";
        var enabled = dialog.GetVisualDescendants().OfType<CheckBox>().Single(x => Equals(x.Content, "Включать в журнал"));
        enabled.IsChecked = false;
        Check(!include.IsEnabled, "Recording list can be disabled without losing its contents");
        Press(dialog, "Сохранить");
        wait(() => dialog.IsVisible && editor.IsEffectivelyVisible);
        Check(session.InspectHosts.Count == 0 && !File.Exists(Path.Combine(profile, "https-hosts.json")),
            "Invalid HTTPS hosts do not modify the profile");
        editor.Text = "api.example.org";
        Press(dialog, "Сохранить");
        wait(() => !dialog.IsVisible);
        Check(session.InspectHosts.SetEquals(["api.example.org"]) && session.IncludeInJournal == null,
            "Saving applies HTTPS and preserves the disabled recording list independently");
        dialog = Open(owner, "SettingsJournal");
        Check(Get<NumericUpDown>(dialog, "RepeatDepthMinutes").Value == 12 &&
            Get<NumericUpDown>(dialog, "RepeatWindowMinutes").Value == 90 &&
            dialog.GetVisualDescendants().OfType<TextBox>().Any(x => !x.IsEnabled && x.Text == "api.example.org"),
            "Journal draft saved together with HTTPS");
        Press(dialog, "Отмена");
        wait(() => !dialog.IsVisible);
        dialog = Open(owner, "SettingsHttps");
        var journalScrim = Scrim(owner);
        Click(Get<Button>(dialog, "ManageHttpsCertificate"));
        var certificates = dialog.OwnedWindows.Single(w => w.Title == "Сертификат HTTPS");
        wait(() => Scrim(dialog)?.Bounds.Size == dialog.ClientSize);
        Check(journalScrim != null && Scrim(owner) == journalScrim && Scrim(certificates) == null,
            "A nested modal dims the settings without dimming the journal twice");
        certificates.Close();
        wait(() => !certificates.IsVisible && Scrim(dialog) == null);
        Check(Scrim(owner) == journalScrim, "The journal stays dimmed until settings close");
        Press(dialog, "Отмена");
        wait(() => !dialog.IsVisible && Scrim(owner) == null);

        dialog = Open(owner, "SettingsStorage");
        bodyLimit = Get<NumericUpDown>(dialog, "JournalLimitBodyMebibytes");
        wait(() => bodyLimit.GetVisualDescendants().OfType<TextBox>().Any(x => x.Bounds.Width > 0));
        Check(bodyLimit.Value == 1 && !ButtonByLabel(dialog, "Сохранить").IsEnabled, "Cancel discarded the body limit");
        dialog.Activate();
        var folder = dialog.GetVisualDescendants().OfType<SelectableTextBlock>().Single(x => x.Text == profile);
        wait(() => folder.Bounds.Width > 0);
        // Start above the glyphs, where the scroll viewer used to receive the press.
        var start = folder.TranslatePoint(new Point(2, 1), dialog)!.Value;
        var end = folder.TranslatePoint(new Point(84, 8), dialog)!.Value;
        dialog.MouseMove(start);
        dialog.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        dialog.MouseMove(end, RawInputModifiers.LeftMouseButton);
        dialog.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
        Check(folder.SelectedText is { Length: > 0 } part && part.Length < profile.Length && profile.Contains(part),
            "Dragging selects part of the settings folder path");
        dialog.KeyPress(Key.C, modifiers, PhysicalKey.C, "c");
        dialog.KeyRelease(Key.C, modifiers, PhysicalKey.C, "c");
        var copied = dialog.Clipboard!.TryGetTextAsync();
        wait(() => copied.IsCompleted);
        Check(copied.GetAwaiter().GetResult() == folder.SelectedText, "Copy uses just the selected part of the path");
        dialog.KeyPress(Key.A, modifiers, PhysicalKey.A, "a");
        dialog.KeyRelease(Key.A, modifiers, PhysicalKey.A, "a");
        Check(folder.SelectedText == profile && !ButtonByLabel(dialog, "Сохранить").IsEnabled,
            "Select all covers the full settings folder path without editing the draft");
        if (shots != null)
        {
            foreach (var theme in new[] { "Paper", "Midnight", "Harbor" })
            {
                app.ApplyTheme(theme);
                using var frame = dialog.CaptureRenderedFrame()!;
                frame.Save(Path.Combine(shots, $"storage-{theme}.png"));
            }
            app.ApplyTheme(originalTheme);
        }
        var bodyEditor = bodyLimit.GetVisualDescendants().OfType<TextBox>().Single();
        dialog.Activate();
        Check(bodyEditor.Focus(), "Body limit editor receives focus");
        bodyEditor.SelectAll();
        dialog.KeyTextInput("65");
        Press(dialog, "Сохранить");
        Check(dialog.IsVisible && session.JournalLimits.BodyMebibytes == 1 && dialog.GetVisualDescendants().OfType<TextBlock>()
            .Any(x => x.IsEffectivelyVisible && x.Text?.Contains("от 1 до 64.") == true), "Invalid body limit cannot be saved");
        bodyLimit.Value = 3;
        Press(dialog, "Сохранить");
        wait(() => !dialog.IsVisible);
        var limitsFile = Path.Combine(profile, "journal-limits.json");
        Check(session.JournalLimits.BodyMebibytes == 3 &&
            System.Text.Json.JsonSerializer.Deserialize<JournalLimits>(File.ReadAllText(limitsFile)) == session.JournalLimits,
            "Saving just the body limit updates the journal and the settings file");
        session.Import(Enumerable.Range(0, 3).Select(i => new JournalImport.Entry(
            new Packet { Url = $"http://example.org/{i}" },
            new Packet { Status = 200, Body = i == 0 ? new byte[JournalLimits.MiB + 1] : [] }, DateTimeOffset.UtcNow, 1)));
        var sample = ToolScriptPreview.Capture(session.Snapshot()[0]);
        Check(sample.Response.Body.Length == JournalLimits.MiB + 1 && !sample.Description.Contains("частично"),
            "Script preview uses the full saved body above 1 MiB");
        var previous = session.JournalLimits;
        var lower = previous with { Requests = 1 };
        Check(!session.TryConfigureJournal(lower, allowTrim: false) && session.JournalLimits == previous &&
            session.Recent(0).Count == 3, "The writer refuses an unconfirmed trim even if traffic arrives during save");
        dialog = Open(owner, "SettingsStorage");
        Check(Get<NumericUpDown>(dialog, "JournalLimitBodyMebibytes").Value == 3, "The storage page reopens with the saved limit");
        Get<NumericUpDown>(dialog, "JournalLimitRequests").Value = 1;
        wait(() => Get<TextBlock>(dialog, "JournalLimitWarning").Text?.Contains("не менее 2") == true);
        Window Confirm()
        {
            Press(dialog, "Сохранить");
            wait(() => dialog.OwnedWindows.Any(w => w.Title == "Сократить журнал?"));
            return dialog.OwnedWindows.Single(w => w.Title == "Сократить журнал?");
        }
        Press(Confirm(), "Вернуться");
        wait(() => dialog.IsEnabled && ButtonByLabel(dialog, "Сохранить").IsEnabled && dialog.OwnedWindows.Count == 0);
        Check(session.JournalLimits == previous && session.Recent(0).Count == 3 &&
            Get<NumericUpDown>(dialog, "JournalLimitRequests").Value == 1, "Back keeps all entries and the unsaved limit");
        Press(Confirm(), "Сократить журнал");
        wait(() => !dialog.IsVisible);
        Check(session.JournalLimits == lower && session.Recent(0).Count == 1 &&
            File.Exists(Path.Combine(profile, "journal-limits.json")), "Confirmed limit is applied and saved");

        // Exercise the session-only permissions without starting an MCP server.
        var service = new McpService(session, CancellationToken.None);
        typeof(MainWindow).GetField("mcpService", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(owner, service);
        dialog = Open(owner, "SettingsMcp");
        dialog.GetVisualDescendants().OfType<CheckBox>().First().IsChecked = true;
        Press(dialog, "Отмена");
        wait(() => !dialog.IsVisible);
        Check(!service.AllowSensitive && !service.AllowLoopbackActions, "Cancel leaves MCP permissions alone");
        dialog = Open(owner);
        dialog.GetVisualDescendants().OfType<CheckBox>().Last().IsChecked = true;
        Press(dialog, "Сохранить");
        wait(() => !dialog.IsVisible);
        Check(!service.AllowSensitive && service.AllowLoopbackActions && !new McpService(session, CancellationToken.None).AllowLoopbackActions,
            "MCP permissions are independent and only apply to the current session");
        typeof(MainWindow).GetField("mcpService", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(owner, null);
        dialog = Open(owner);
        Check(Get<NumericUpDown>(dialog, "ProxyPort") != null, "Unavailable last section falls back to Connection");
        Press(dialog, "Отмена");
        wait(() => !dialog.IsVisible);

        // A pre-existing profile may bind the new default to a different action.
        var oldProfile = Directory.CreateDirectory(Path.Combine(profile, "previous-shortcuts"));
        File.WriteAllText(Path.Combine(oldProfile.FullName, "journal-ui.json"),
            System.Text.Json.JsonSerializer.Serialize(new { Shortcuts = new { wrap = settings.InputGesture!.ToString() } }));
        var previousWindow = new MainWindow(oldProfile.FullName, null);
        previousWindow.Show();
        try
        {
            var action = previousWindow.FindControl<MenuItem>("SettingsMenu")!;
            var native = previousWindow.CreateNativeSettingsItem();
            Check(previousWindow.WrapShortcut.Equals(settings.InputGesture) && action.InputGesture == null &&
                native.Gesture == null, "Settings does not steal an existing shortcut");
            var shortcuts = Open(previousWindow, "SettingsShortcuts");
            var recorder = shortcuts.GetVisualDescendants().OfType<ShortcutRecorder>()
                .Single(x => AutomationProperties.GetName(x) == "Открыть настройки");
            Check(Equals(recorder.Content, "Не назначено") && !ButtonByLabel(shortcuts, "Сохранить").IsEnabled,
                "A conflict leaves the settings shortcut unassigned without changing the draft");
            recorder.SetGesture("Ctrl+Shift+P");
            Press(shortcuts, "Сохранить");
            wait(() => !shortcuts.IsVisible);
            Check(KeyGesture.Parse("Ctrl+Shift+P").Equals(action.InputGesture) && Equals(action.InputGesture, native.Gesture),
                "A replacement shortcut updates both the window and native menu");
        }
        finally
        {
            previousWindow.Close();
            wait(() => !previousWindow.IsVisible);
        }
        Console.WriteLine("PASS settings");
    }
}
