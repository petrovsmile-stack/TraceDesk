using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static class JournalPresentationChecks
{
    internal static void Run(MainWindow window, TraceSession session, Action<Func<bool>> wait, string profile, string? screenshots)
    {
        var app = (App)Application.Current!;
        app.ApplyTheme("Sapphire");
        window.Width = 1180;
        window.Height = 756;
        var grid = window.FindControl<DataGrid>("Journal")!;
        var columns = grid.Columns.Where(c => c.IsVisible).ToArray();
        var origin = new DateTimeOffset(2026, 12, 12, 14, 32, 8, TimeSpan.FromHours(4));
        var items = new (string Host, string Path, string Method, int Status, int Offset, int Ms)[]
        {
            ("auth", "/session", "GET", 200, 0, 84),
            ("api", "/v2/cart", "GET", 200, 84, 312),
            ("api", "/v2/profile?lang=ru", "GET", 200, 179, 126),
            ("api", "/v2/cart/validate", "POST", 200, 335, 266),
            ("api", "/v2/delivery/points?city=Samara&limit=20", "GET", 200, 463, 187),
            ("api", "/v2/orders", "POST", 409, 706, 684),
            ("cdn", "/catalog/cover.webp", "GET", 200, 749, 188),
            ("api", "/v2/offers?region=63", "GET", 503, 877, 390),
            ("log", "/events/screen", "POST", 204, 934, 81),
            ("auth", "/session", "GET", 200, 1158, 128),
            ("api", "/v2/cart?refresh=true", "GET", 200, 1406, 214),
            ("api", "/v2/orders", "POST", 201, 1660, 276),
            ("log", "/events/batch", "POST", 202, 1954, 46)
        };
        session.Import(items.Select((it, i) => new JournalImport.Entry(
            new Packet
            {
                Method = it.Method, Url = $"https://{it.Host}.nova.test{it.Path}",
                Text = it.Status == 409 ? """{"cartId":"crt-842","delivery":"pickup","total":2490,"currency":"RUB"}""" : "",
                ClientApplication = i % 3 == 0 ? "Chrome" : i % 3 == 1 ? "Edge" : "Nova · Android",
                DeviceId = i % 3 == 2 ? "192.0.2.7" : ClientOrigin.Local,
                Headers = [new("Content-Type","application/json")]
            },
            new Packet
            {
                Status = it.Status, Headers = [new("Content-Type","application/json")],
                Text = it.Status == 409 ? """{"error":"PRICE_CHANGED","message":"Цена изменилась","expected":2490,"actual":2590,"currency":"RUB"}""" : "{}"
            }, origin.AddMilliseconds(it.Offset), it.Ms)));
        wait(() => grid.ItemsSource.OfType<Exchange>().Count() == items.Length);
        var rows = grid.ItemsSource.OfType<Exchange>().ToArray();
        var selected = rows.Single(x => x.Response.Status == 409);
        grid.SelectedItem = selected;
        var data = TimelineRange.From(rows);
        var position = data.Position(selected);
        Check(data.WidthMs == 2000 && position.Offset == .353 && position.Length == .342, "Timeline spans use start and duration");
        Check(TimelineRange.From([new Exchange { DurationMs = -1 }]).WidthMs == 1, "Missing duration never creates a negative span");
        var request = window.FindControl<PacketInspector>("RequestInspector")!;
        var response = window.FindControl<PacketInspector>("ResponseInspector")!;
        foreach (var panel in new[] { request, response })
            panel.FindControl<TabControl>("Tabs")!.SelectedItem = panel.FindControl<TabItem>("BodyTab")!;
        Check(request.FindControl<IconGlyph>("PacketDirection")!.Kind == "Request" &&
            response.FindControl<IconGlyph>("PacketDirection")!.Kind == "Response", "Packet directions are distinct");
        var counts = window.FindControl<Button>("HostCountsButton")!;
        var eye = window.FindControl<IconGlyph>("HostCountsIcon")!;
        counts.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!window.FindControl<TextBlock>("AllHostsCount")!.IsVisible && eye.Kind == "Eye" &&
            AutomationProperties.GetName(counts)!.StartsWith("Показать"), "Counter action follows the shared setting");
        counts.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(eye.Kind == "EyeOff", "Counter action returns to hide");
        var density = window.FindControl<MenuItem>("CompactModeMenu")!;
        var title = window.FindControl<StackPanel>("CaptionBrand")!.Children.OfType<TextBlock>().Single();
        var toolbar = window.FindControl<Grid>("JournalToolbar")!;
        var editors = new[] { request, response }.Select(panel =>
            (ToolTextEditor)panel.FindControl<TabItem>("BodyTab")!.Content!).ToArray();
        var choices = window.FindControl<MenuItem>("ThemeMenu")!.Items.OfType<MenuItem>().ToArray();
        var source = grid.ItemsSource;
        void ToggleDensity()
        {
            density.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            window.UpdateLayout();
            using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(profile, "journal-ui.json")));
            var saved = config.RootElement.GetProperty("Appearance").Deserialize<AppearanceSettings>()!;
            Check(saved.Compact == (grid.RowHeight == 24) && saved.FontSize == 13,
                "saved appearance restores density independently of font size");
        }
        void CheckPalettes(bool compact)
        {
            var tab = request.FindControl<TabItem>("BodyTab")!;
            var search = window.FindControl<TextBox>("HostSearch")!;
            var icon = window.FindControl<IconGlyph>("HostToggleIcon")!;
            var layout = (toolbar.Bounds, grid.Bounds, request.Bounds, response.Bounds, tab.Bounds, search.CornerRadius, icon.Bounds);
            foreach (var (theme, choice) in App.Themes.Zip(choices))
            {
                choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                window.UpdateLayout();
                var mark = tab.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PacketTabHighlight");
                Check(layout == (toolbar.Bounds, grid.Bounds, request.Bounds, response.Bounds, tab.Bounds, search.CornerRadius, icon.Bounds)
                    && toolbar.Bounds.Height == (compact ? 44 : 54) && title.FontSize == (compact ? 14 : 18)
                    && grid.RowHeight == (compact ? 24 : 31) && grid.ColumnHeaderHeight == grid.RowHeight + 2
                    && app.CurrentThemeKey == theme.Key && ReferenceEquals(grid.ItemsSource, source)
                    && grid.FontSize == 13 && grid.SelectedItem == selected && editors.All(e => e.ShowLineNumbers)
                    && mark.BorderThickness == new Thickness(0, 0, 0, 2) && Equals(mark.BorderBrush, app.Resources["Accent"]),
                    $"{theme.Key} keeps geometry, selection, JSON lines and tab underline (compact={compact})");
                if (theme.Key is "Studio" or "Violet") Frame(theme.Key + (compact ? "-compact" : "-default"));
            }
        }
        window.UpdateLayout();
        CheckPalettes(false);
        ToggleDensity();
        Check(density.ToggleType == MenuItemToggleType.None && (string)density.Header! == "Выключить компактный режим" &&
            density.Icon is IconGlyph { Kind: "RoomyRows" }, "compact mode exposes the reverse action");
        CheckPalettes(true);
        grid.SelectedItem = rows.Single(x => x.Response.Status == 503);
        Check(!editors[0].ShowLineNumbers && editors[1].ShowLineNumbers,
            "an empty request has no line numbers beside the numbered JSON response");
        grid.SelectedItem = selected;
        Mode("Feed");
        Check(grid.RowHeight == 51, "compact feed keeps both lines");
        Mode("Timeline");
        Check(grid.RowHeight == 24, "timeline follows compact row sizing");
        ToggleDensity();
        Check((string)density.Header! == "Включить компактный режим" && density.Icon is IconGlyph { Kind: "CompactRows" }
            && grid.RowHeight == 31, "default spacing is restored without changing the presentation");
        app.ApplyTheme("Sapphire");
        Mode("Feed");
        Check(grid.SelectedItem == selected && grid.RowHeight == 59 && grid.Columns.Count(c => c.IsVisible) == 1,
            "Feed keeps selection and uses two lines per request");
        Check(window.FindControl<GridSplitter>("InspectorSplitter")!.ResizeDirection == GridResizeDirection.Columns,
            "Feed opens details on the right");
        var applications = window.FindControl<StackPanel>("ApplicationChoices")!.Children.OfType<CheckBox>();
        Control? AppIcon(string name) => applications.Single(box => AutomationProperties.GetName(box) == name)
            .GetVisualDescendants().OfType<Control>().SingleOrDefault(c => c.IsEffectivelyVisible && c is Image or IconGlyph);
        Check(AppIcon("Chrome") is Image { Source: not null } chrome && AppIcon("Edge") is Image { Source: not null } edge &&
            !ReferenceEquals(chrome.Source, edge.Source) && AppIcon("Nova · Android") is IconGlyph { Kind: "Applications" },
            "Feed shows distinct browser logos and the default application icon");
        var devices = window.FindControl<StackPanel>("DeviceChoices")!.GetVisualDescendants().OfType<IconGlyph>()
            .Where(icon => icon.IsEffectivelyVisible).Select(icon => icon.Kind).ToHashSet();
        Check(devices.IsSupersetOf(["Phone", "Laptop"]), "Feed shows phone and local device icons");
        Frame("feed");
        app.ApplyTheme("Violet");
        Mode("Timeline");
        wait(() => !string.IsNullOrEmpty(window.FindControl<TextBlock>("TimelineEnd")!.Text));
        Check(grid.GetVisualDescendants().OfType<TimelineBar>().Any(b => b.Bounds.Width > 50) &&
            grid.SelectedItem == selected && grid.RowHeight == 31, "Timeline uses realized data grid cells");
        Frame("timeline");
        var search = window.FindControl<TextBox>("UrlSearch")!;
        search.Text = "409";
        wait(() => grid.ItemsSource.OfType<Exchange>().Count() == 1 &&
            window.FindControl<TextBlock>("TimelineEnd")!.Text == "+684 мс");
        search.Clear();
        wait(() => grid.ItemsSource.OfType<Exchange>().Count() == items.Length);
        Mode("Table");
        Check(grid.SelectedItem == selected && grid.Columns.Where(c => c.IsVisible).SequenceEqual(columns),
            "Returning to table preserves selection and columns");
        Frame("table");
        var view = window.FindControl<Menu>("CaptionMenu")!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "_Вид"));
        view.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Добавить вкладку журнала"))
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        wait(() => grid.SelectedItem == selected);
        Frame("tabs");
        window.FindControl<Button>("JournalTab")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        wait(() => grid.SelectedItem == selected);
        Frame("primary");
        window.Width = 830;
        app.ApplyAppearance(new(FontSize: 20));
        Mode("Feed");
        Frame("narrow");
        foreach (var panel in new[] { request, response })
        {
            var caption = panel.PacketCaption;
            var first = panel.FindControl<TabControl>("Tabs")!.Items.OfType<TabItem>().First(tab => tab.IsVisible);
            Check(caption.Bounds.Right <= first.TranslatePoint(default, panel)!.Value.X, "Packet caption clears tabs at 20 px");
        }
        app.ApplyTheme("Midnight");
        request.PacketCaption.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
        Check(response.FindControl<TabControl>("Tabs")!.Items.OfType<TabItem>().Where(tab => tab.IsVisible)
            .All(tab => tab.TranslatePoint(new Point(0, tab.Bounds.Height), response)!.Value.Y <= response.Bounds.Height)
            && !editors[1].IsEffectivelyVisible, "Collapsed response keeps all wrapped tabs at 20 px");
        Frame("narrow-request");
        request.PacketCaption.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        app.ApplyAppearance(new());
        Mode("Table");

        void Mode(string name)
        {
            window.FindControl<MenuItem>(name + "ModeMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
        void Frame(string name)
        {
            if (screenshots == null) return;
            Directory.CreateDirectory(screenshots);
            window.UpdateLayout();
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(screenshots, name + ".png"));
        }
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }
}
