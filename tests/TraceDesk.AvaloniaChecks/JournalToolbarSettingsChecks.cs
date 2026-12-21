using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using TraceDesk.Core;
using static TraceDesk.Avalonia.JournalFilters;

internal static class JournalToolbarSettingsChecks
{
    internal static void Seed(string profile)
    {
        var url = new JournalCondition("itrd/…/orders/info", "URL", "содержит", "/orders/info", true);
        var simple = new JournalFilterSet(1, 5, [new("Заказы", true, [url])]);
        var longSet = simple with { Groups = [new("Заказы", true, [url,
            new("Ответ API дольше 0,5 с", "Длительность", "больше", "500", true),
            new("Хост тестового контура", "Хост", "равно", "api.demo.test", true),
            new("Запрос со страницы заказов", "URL", "содержит", "itrd", false),
            new("Заполненный номер заказа", "URL", "содержит", "info", true)])] };
        var sameName = new JournalFilterSet(0, 0, [
            new("Первая", true, [new("order", "URL", "содержит", "/orders", true)]),
            new("Вторая", true, [new("Plbyin", "Хост", "содержит", "demo.test", true),
                new("order", "Путь", "содержит", "/orders/info", false)])]);
        var config = new { Filter = simple, FilterSets = new Dictionary<string, JournalFilterSet> {
            ["Длинный набор"] = longSet, ["Одинаковые метки"] = sameName } };
        File.WriteAllText(Path.Combine(profile, "journal-ui.json"), JsonSerializer.Serialize(config));
    }

    internal static void Run(MainWindow owner, string profile, TraceSession session, Action<Func<bool>> wait, string? shots)
    {
        static void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            Console.WriteLine("PASS " + message);
        }
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static void Invoke(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        static T Get<T>(Control parent, string name) where T : Control =>
            parent.GetVisualDescendants().OfType<T>().Single(x => x.Name == name);
        static void Press(Window window, string label) =>
            Click(window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, label)));
        void Shot(Window window, string name)
        {
            if (shots == null) return;
            Directory.CreateDirectory(shots);
            window.UpdateLayout();
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(shots, name + ".png"));
        }
        Button Btn(string name) => owner.FindControl<Button>(name)!;
        MenuFlyout Menu(string name)
        {
            Click(Btn(name));
            var menu = (MenuFlyout)FlyoutBase.GetAttachedFlyout(Btn(name))!;
            wait(() => menu.IsOpen);
            return menu;
        }
        MenuItem Command(string name, string title)
        {
            var menu = Menu(name);
            var item = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, title));
            menu.Hide();
            return item;
        }
        var app = (App)Application.Current!;
        app.ApplyTheme("Studio");
        var search = owner.FindControl<TextBox>("UrlSearch")!;
        var strip = owner.FindControl<ScrollViewer>("FilterTagStrip")!;
        var region = owner.FindControl<Grid>("FilterTagRegion")!;
        var counter = owner.FindControl<TextBlock>("FilterBadgeCount")!;
        var extra = Btn("HiddenFiltersButton");
        var journal = owner.FindControl<DataGrid>("Journal")!;
        var toolbar = owner.FindControl<Grid>("JournalToolbar")!;
        var tags = owner.FindControl<StackPanel>("FilterTags")!;
        double Top(Control c) => c.TranslatePoint(default, owner)!.Value.Y;
        void CheckResetPosition()
        {
            var sets = Btn("FilterSetsButton");
            var reset = Btn("ClearFiltersButton");
            double gap = reset.TranslatePoint(default, owner)!.Value.X -
                sets.TranslatePoint(new Point(sets.Bounds.Width, 0), owner)!.Value.X;
            Check(reset.IsEffectivelyVisible && gap is >= 0 and <= 4 && Math.Abs(Top(reset) - Top(sets)) <= 2,
                "Reset is adjacent to the filter set dropdown");
        }
        Window DoubleClickTag(int i)
        {
            owner.Activate();
            owner.UpdateLayout();
            var chip = tags.Children[i];
            var center = chip.TranslatePoint(new Rect(chip.Bounds.Size).Center, owner)!.Value;
            var width = chip.Bounds.Width;
            owner.MouseMove(center);
            wait(() => chip.IsPointerOver);
            owner.UpdateLayout();
            Check(chip.Bounds.Width == width, "Hover actions keep the chip width stable");
            for (int click = 0; click < 2; click++)
            {
                owner.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
                owner.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
            }
            wait(() => owner.OwnedWindows.Any(w => w.IsVisible && w.Title == "Фильтры журнала"));
            return owner.OwnedWindows.Single(w => w.IsVisible && w.Title == "Фильтры журнала");
        }
        void CheckTarget(int i, string text)
        {
            var editor = DoubleClickTag(i);
            var value = editor.GetVisualDescendants().OfType<TextBox>().Single(t =>
                AutomationProperties.GetName(t) == "Значение условия" && t.Text == text);
            wait(() => value.IsFocused && value.CaretIndex == text.Length && value.SelectionStart == value.SelectionEnd);
            var scroll = value.FindAncestorOfType<ScrollViewer>()!;
            var y = value.TranslatePoint(default, scroll)!.Value.Y;
            Check(y >= -1 && y + value.Bounds.Height <= scroll.Bounds.Height + 1,
                $"Double-click focuses the visible value of row {i} ({text})");
            if (i == 2) Shot(editor, "editor-" + (toolbar.Bounds.Height == 54 ? "inline" : "separate"));
            value.Text = "discard";
            Press(editor, "Отмена");
            wait(() => !editor.IsVisible);
        }
        owner.Width = 1133;
        owner.Height = 650;
        const string url = "https://api.demo.test/itrd/api/v1/orders/info";
        var now = DateTimeOffset.UtcNow;
        session.Import([new(new() { Url = url, Method = "GET" }, new() { Status = 502 }, now.AddSeconds(-3), 1045),
            new(new() { Url = url, Method = "GET" }, new() { Status = 200 }, now.AddSeconds(-1), 857)]);
        wait(() => journal.ItemsSource.Cast<Exchange>().Count() == 1 && search.Bounds.Width == 190);
        Check(strip.IsEffectivelyVisible && Math.Abs(Top(strip) - Top(search)) <= 1
            && tags.Children.Count == 3 && tags.Children.All(tag => tag.IsEffectivelyVisible && tag.Bounds.Width > 0
                && tag.Bounds.Left >= strip.Offset.X - 0.5 && tag.Bounds.Right <= strip.Offset.X + strip.Viewport.Width + 0.5)
            && !extra.IsVisible && counter.Text == "3" && !Btn("JournalColorButton").IsVisible,
            $"Legacy profile defaults to one row and three complete filters in {region.Bounds.Width} DIP");
        CheckResetPosition();
        Shot(owner, "toolbar-inline");
        CheckTarget(2, "/orders/info");
        var quickEditor = DoubleClickTag(1);
        wait(() => quickEditor.GetVisualDescendants().OfType<ToggleButton>().Any(b => b.IsFocused &&
            AutomationProperties.GetName(b) == "5xx"));
        Press(quickEditor, "Отмена");
        wait(() => !quickEditor.IsVisible);
        search.Text = "orders";
        Click(strip.GetVisualDescendants().OfType<Button>().Single(b =>
            AutomationProperties.GetName(b)?.StartsWith("Приостановить условие «5xx»") == true));
        wait(() => journal.ItemsSource.Cast<Exchange>().Count() == 2 && counter.Text == "2");
        Shot(owner, "toolbar-inline-paused");
        Invoke(Command("ToolbarMoreButton", "Настроить панель…"));
        var dialog = owner.OwnedWindows.Single(w => w.Title == "Настройки");
        RadioButton Mode(bool separate) => Get<RadioButton>(dialog, separate ? "ToolbarSeparate" : "ToolbarInline");
        ToggleSwitch Switch(string id) => Get<ToggleSwitch>(dialog, "ToolbarShow" + id);
        wait(() => Get<ScrollViewer>(dialog, "SettingsScroll").Offset.Y > 0);
        Shot(dialog, "settings-inline");
        Switch("Hosts").IsChecked = false;
        Mode(true).IsChecked = true;
        wait(() => Top(strip) > Top(search) + search.Bounds.Height);
        Check(Btn("HostToggle").IsVisible && Switch("View").IsChecked == true,
            "The other layout starts with its own buttons");
        Switch("Steps").IsChecked = false;
        Switch("View").IsChecked = false;
        Mode(false).IsChecked = true;
        Check(!Btn("HostToggle").IsVisible && Btn("ReproductionStepsButton").IsVisible,
            "Switching back restores unsaved inline choices");
        Mode(true).IsChecked = true;
        Check(!Btn("ReproductionStepsButton").IsVisible && !Btn("JournalModeButton").IsVisible,
            "Switching again restores unsaved separate-row choices");
        Shot(dialog, "settings-separate");
        Click(Get<Button>(dialog, "SettingsConnection"));
        Press(dialog, "Сохранить");
        wait(() => !dialog.IsVisible && region.Bounds.Width > 800);
        Check(search.Text == "orders" && counter.Text == "2" && journal.ItemsSource.Cast<Exchange>().Count() == 2,
            $"Saving the new mode preserves search and paused filters with {region.Bounds.Width} DIP for tags");
        CheckResetPosition();
        Shot(owner, "toolbar-separate");
        string path = Path.Combine(profile, "journal-ui.json");
        using (var config = JsonDocument.Parse(File.ReadAllText(path)))
        {
            var saved = config.RootElement.GetProperty("Toolbar");
            Check(saved.GetProperty("SeparateRow").GetBoolean() && !saved.GetProperty("Inline").GetProperty("Hosts").GetBoolean()
                && !saved.GetProperty("Separate").GetProperty("Steps").GetBoolean(), "Both button sets persist with the selected mode");
        }
        var more = Menu("ToolbarMoreButton");
        Check(more.Items.OfType<MenuItem>().Any(item => item.Header is "Шаги воспроизведения" && item.Items.Count > 0)
            && more.Items.OfType<MenuItem>().Any(item => item.Header is "Представление журнала" && item.Items.Count == 3),
            "Hidden commands are reachable through More");
        more.Hide();
        Invoke(Command("FilterSetsButton", "Одинаковые метки"));
        owner.Height = 485;
        wait(() => owner.ClientSize.Height <= 486);
        wait(() => tags.Children.Count == 3 && tags.Children[2].Bounds.Width > 0 && counter.Text == "2");
        CheckTarget(2, "/orders/info");
        CheckTarget(0, "/orders");
        CheckTarget(1, "demo.test");
        owner.Height = 650;
        wait(() => owner.ClientSize.Height >= 649);
        Check(counter.Text == "2", "Double-clicking a paused duplicate tag does not enable or remove conditions");
        dialog = SettingsChecks.Open(owner, "SettingsJournal");
        Click(Get<Button>(dialog, "ToolbarDefaults"));
        Check(Switch("Steps").IsChecked == true && Switch("View").IsChecked == true, "Defaults affect the current mode");
        Mode(false).IsChecked = true;
        Check(Switch("Hosts").IsChecked == false, "Resetting the second row keeps inline settings");
        Press(dialog, "Отмена");
        wait(() => !dialog.IsVisible && Top(strip) > Top(search) + search.Bounds.Height);
        Check(!Btn("ReproductionStepsButton").IsVisible && !Btn("JournalModeButton").IsVisible, "Cancel reverts live preview");

        Invoke(Command("FilterSetsButton", "Длинный набор"));
        wait(() => counter.Text == "6");
        foreach (var theme in new[] { "Paper", "Midnight", "Harbor", "Studio" })
        {
            app.ApplyTheme(theme);
            owner.Width = 830;
            wait(() => owner.ClientSize.Width <= 831);
            owner.UpdateLayout();
            Shot(owner, "toolbar-narrow-" + theme);
            Check(search.Bounds.Width == 120 && search.Text == "orders",
                $"Compact search in {theme}: text '{search.Text}', width {search.Bounds.Width}, toolbar {toolbar.Bounds.Width}, tags {region.Bounds.Width}");
            Check(Top(strip) > Top(search) && Top(Btn("ClearFiltersButton")) < Top(journal), $"Two rows at minimum width in {theme}");
            if (theme == "Midnight")
            {
                dialog = SettingsChecks.Open(owner, "SettingsJournal");
                dialog.Width = 450;
                dialog.Height = 520;
                wait(() => Get<ComboBox>(dialog, "SettingsPagePicker").IsVisible);
                Get<ScrollViewer>(dialog, "SettingsScroll").ScrollToEnd();
                Shot(dialog, "settings-narrow-dark");
                Mode(false).IsChecked = true;
                dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                wait(() => !dialog.IsVisible && Top(strip) > Top(search));
                Check(!Btn("ReproductionStepsButton").IsVisible, "Escape reverts a mode preview");
            }
        }
        double before = Top(journal);
        Click(Btn("ClearFiltersButton"));
        owner.UpdateLayout();
        CheckResetPosition();
        Check(Top(journal) == before && !strip.IsVisible && !extra.IsVisible &&
            !region.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible) &&
            !Btn("ClearFiltersButton").IsEnabled && search.Text == "orders", "Reset preserves the pinned row and search");
        Shot(owner, "toolbar-empty");
        Invoke(Command("FilterSetsButton", "Длинный набор"));
        dialog = SettingsChecks.Open(owner, "SettingsJournal");
        Mode(false).IsChecked = true;
        Press(dialog, "Сохранить");
        wait(() => !dialog.IsVisible && extra.IsEffectivelyVisible && extra.Bounds.Width > 0);
        Shot(owner, "toolbar-overflow");
        Click(extra);
        var flyout = (Flyout)FlyoutBase.GetAttachedFlyout(extra)!;
        wait(() => flyout.IsOpen);
        var rows = (StackPanel)((ScrollViewer)flyout.Content!).Content!;
        Check(extra.Content as string == "+" + rows.Children.Count && rows.Children.Count > 0,
            "Overflow lists the hidden tags including paused ones");
        var toggle = rows.GetVisualDescendants().OfType<Button>().First(b =>
            AutomationProperties.GetName(b)?.StartsWith("Возобновить") == true);
        Click(toggle);
        wait(() => counter.Text == "7" && !flyout.IsOpen);
        Check(search.Text == "orders" && toolbar.Bounds.Height == 54, "Hidden paused condition can be resumed in one row");
        owner.UpdateLayout();
        wait(() => extra.IsEffectivelyVisible && extra.Bounds.Width > 0);
        Click(extra);
        flyout = (Flyout)FlyoutBase.GetAttachedFlyout(extra)!;
        wait(() => flyout.IsOpen);
        rows = (StackPanel)((ScrollViewer)flyout.Content!).Content!;
        Click(rows.GetVisualDescendants().OfType<Button>().First(b =>
            AutomationProperties.GetName(b)?.StartsWith("Убрать условие") == true));
        wait(() => counter.Text == "6" && !flyout.IsOpen);
        Check(search.Text == "orders", "Removing a hidden condition keeps the search");
        owner.Close();
        wait(() => !owner.IsVisible);
        var reopened = new MainWindow(profile, null);
        try
        {
            reopened.Show();
            reopened.UpdateLayout();
            Check(!reopened.FindControl<Button>("HostToggle")!.IsVisible &&
                reopened.FindControl<Button>("ReproductionStepsButton")!.IsVisible, "Reopening restores the inline profile");
            dialog = SettingsChecks.Open(reopened, "SettingsJournal");
            Mode(true).IsChecked = true;
            Check(Switch("Hosts").IsChecked == true && Switch("Steps").IsChecked == false &&
                Switch("View").IsChecked == false, "Reopening also restores the inactive mode");
            Press(dialog, "Отмена");
            wait(() => !dialog.IsVisible);
        }
        finally
        {
            reopened.Close();
            wait(() => !reopened.IsVisible);
        }
    }
}
