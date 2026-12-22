using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static class CacheUiChecks
{
    internal static void Run(MainWindow owner, RuleEngine engine, Action<Func<bool>> wait, string? screenshots)
    {
        var app = (App)Application.Current!;
        string previous = app.CurrentThemeKey;
        var original = engine.Read();
        var tools = owner.FindControl<Menu>("CaptionMenu")!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "_Инструменты"));
        var command = owner.FindControl<MenuItem>("CacheMenu")!;
        var indicator = owner.FindControl<Panel>("ToolIndicators")!.Children.OfType<Button>().Single(b => Equals(b.Content, "Без кэша"));
        static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            Console.WriteLine("PASS " + message);
        }
        void MenuShot(string name)
        {
            if (screenshots == null) return;
            Directory.CreateDirectory(screenshots);
            tools.IsSubMenuOpen = true;
            var popup = tools.GetVisualDescendants().OfType<Popup>().Single(p => p.Name == "PART_Popup");
            var panel = (Border)popup.Child!;
            wait(() => panel.Bounds.Width > 0);
            using var image = new RenderTargetBitmap(PixelSize.FromSize(panel.Bounds.Size, 1));
            image.Render(panel);
            image.Save(Path.Combine(screenshots, name + ".png"));
            tools.IsSubMenuOpen = false;
        }
        var originalSize = (owner.Width, owner.Height);
        Control Page() => (Control)typeof(MainWindow).GetField("activeWorkspace",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(owner)!;
        T Find<T>(string caption) where T : Control => Page().GetVisualDescendants().OfType<T>()
            .Single(c => AutomationProperties.GetName(c) == caption);
        void Shot(string name)
        {
            owner.UpdateLayout();
            using var frame = owner.CaptureRenderedFrame()!;
            if (screenshots != null) frame.Save(Path.Combine(screenshots, name + ".png"));
        }
        try
        {
            owner.Width = 1280;
            owner.Height = 600;
            app.ApplyTheme("Paper");
            owner.UpdateLayout();
            Check(tools.Items.OfType<MenuItem>().Count(i => i.Header?.ToString()?.Contains("кэш") == true) == 1 &&
                command.Header is "Отключить кэш" && !indicator.IsVisible, "One cache command");
            MenuShot("cache-menu");
            Click(command);
            var view = (ToolRuleList)Page();
            wait(() => view.IsEffectivelyVisible && view.Bounds.Width > 0);
            Click(command);
            Check(Page() == view && !engine.Read().CacheBypass.Enabled, "Opening the list does not change traffic");
            var power = Find<ToggleButton>("Отключить кэш");
            var scope = Find<ComboBox>("Область отключения кэша");
            void Toggle()
            {
                power.Focus();
                owner.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                owner.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            }
            Toggle();
            wait(() => indicator.IsVisible);
            Check(engine.Read().CacheBypass is { Enabled:true, AllHosts:true }, "Power enables global cache bypass");
            scope.SelectedIndex = 1;
            wait(() => !indicator.IsVisible);
            Check(!engine.Read().CacheBypass.AllHosts, "An empty rule list does not apply to all hosts");
            Press(Find<Button>("Создать правило"));
            owner.UpdateLayout();
            Find<TextBox>("Название правила").Text = "Статика";
            Find<ComboBox>("Режим URL").SelectedItem = "Хост";
            Find<TextBox>("Хост").Text = "static.example.test";
            Press(Find<Button>("Сохранить"));
            wait(() => Page() == view && indicator.IsVisible);
            var entry = new Exchange { Request = new() { Method = "GET", Url = "https://cdn.example.test/b.js?v=3" } };
            var journalMenu = (MenuItem)typeof(MainWindow).GetMethod("CreateJournalRuleMenu",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(owner, [entry])!;
            Click(journalMenu.Items.OfType<MenuItem>().Single(i => i.Header is "Отключить кэш для запроса…"));
            owner.UpdateLayout();
            Check(Find<TextBox>("URL").Text == entry.Request.Url && Find<ComboBox>("Режим URL").SelectedItem is "Точный URL",
                "Journal action preserves exact URL including query");
            Press(Find<Button>("Сохранить"));
            wait(() => Page() == view && engine.Read().CacheBypass.Rules.Count == 2);
            var rows = Find<ListBox>("Правила отключения кэша");
            rows.SelectedIndex = 1;
            Press(Find<Button>("Изменить"));
            owner.UpdateLayout();
            Find<TextBox>("Название правила").Text = "Скрипты терминала";
            Find<ComboBox>("Режим URL").SelectedItem = "Маска";
            Find<TextBox>("URL").Text = "https://cdn.example.test/mfs/mf-terminal/*.js";
            Shot("cache-editor");
            Press(Find<Button>("Сохранить"));
            wait(() => Page() == view);
            var cache = engine.Read().CacheBypass;
            Check(cache.Rules is [{ MatchKind:"Host" }, { Method:"GET", MatchKind:"Mask" }], "Edit keeps both cache rules");
            wait(() => rows.ContainerFromIndex(0) != null);
            rows.SelectedIndex = 0;
            rows.ContainerFromIndex(0)!.Focus();
            owner.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            owner.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            wait(() => !engine.Read().CacheBypass.Rules[0].Enabled);
            foreach (var theme in new[] { "Paper", "Midnight", "Harbor" })
            {
                app.ApplyTheme(theme);
                Shot("cache-list-" + theme);
            }
            Press(indicator);
            Check(Page() == view, "Footer opens the same cache workspace");
            owner.Width = owner.MinWidth;
            wait(() => owner.Bounds.Width == owner.MinWidth);
            Shot("cache-narrow");
            Toggle();
            wait(() => !indicator.IsVisible);
            Check(Page() == view && !engine.Read().CacheBypass.Enabled && scope.SelectedIndex == 1 &&
                engine.Read().CacheBypass.Rules[1].Enabled, "Power preserves scope and selected rules");
        }
        finally
        {
            typeof(MainWindow).GetMethod("CloseWorkspace", System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance)!.Invoke(owner, [Page()]);
            engine.Save(original);
            app.ApplyTheme(previous);
            (owner.Width, owner.Height) = originalSize;
            wait(() => !indicator.IsVisible);
        }
    }
}
