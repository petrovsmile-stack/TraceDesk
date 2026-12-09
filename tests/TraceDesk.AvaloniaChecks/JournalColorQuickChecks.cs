using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static partial class JournalColorChecks
{
    private const string DuplicateQuickRuleName = "Совпадающие имена длинных резервных правил ответа сервера";
    private const string LongQuickRuleName =
        "Проверка длинного имени резервного правила сортировки ответов для тестовых операций в отдельных профилях, " +
        "которое описывает резервное поведение при фильтрации журнала с одинаковыми статусами и полным набором пользовательских условий.";

    private sealed class QuickChecks(MainWindow owner, string profile, Action<Func<bool>> wait)
    {
        private JournalColorToggles Switches => Find<JournalColorToggles>(owner, "JournalColorTogglesButton");
        internal Button Stack => Find<Button>(Switches, "JournalColorTogglesTrigger");
        private Popup Flyout => Find<Popup>(Switches, "JournalColorQuickPopup");
        private Control Panel => Flyout.Child!;
        private string Configuration => File.ReadAllText(System.IO.Path.Combine(profile, "journal-ui.json"));

        internal ToggleButton[] Targets() => Panel.GetVisualDescendants().OfType<ToggleButton>().ToArray();

        internal void OpenWithEnter()
        {
            wait(() => Stack.IsEffectivelyVisible && Stack.Bounds.Width >= 29);
            Check(Stack.Focus(NavigationMethod.Tab), "the quick stack can receive keyboard focus");
            Press(Key.Enter, PhysicalKey.Enter);
            wait(() => Flyout.IsOpen && Targets().Length != 0 && Targets()[0].IsFocused);
        }

        internal void Escape()
        {
            Press(Key.Escape, PhysicalKey.Escape);
            wait(() => !Flyout.IsOpen && Stack.IsFocused);
        }

        internal void CheckSingleRule(Func<bool> journalUnchanged, string? screenshots)
        {
            ((App)Application.Current!).ApplyTheme("Harbor");
            owner.Width = 1200;
            wait(() => Math.Abs(owner.ClientSize.Width - 1200) <= 1);
            string previous = Configuration;
            OpenWithEnter();
            Check(Targets().Length == 1 && Targets()[0].IsChecked == true && Configuration == previous && journalUnchanged(),
                "opening a one-rule stack leaves its switch, file and journal unchanged");
            Check(Panel.TranslatePoint(default, owner) is { } panelPoint &&
                Stack.TranslatePoint(new Point(0, Stack.Bounds.Height), owner) is { } stackBottom &&
                panelPoint.Y >= stackBottom.Y, "the panel opens just below the compact stack");
            CheckSurface();
            Capture(owner, screenshots, "quick-stack-single.png");
            Click(Stack);
            wait(() => !Flyout.IsOpen);
            Check(Configuration == previous && journalUnchanged(), "clicking the same stack closes without changing the rule");
            OpenWithEnter();
            Escape();
            Check(Stack.Focus(NavigationMethod.Tab), "the closed stack receives focus after a mouse dismissal");
            Press(Key.Space, PhysicalKey.Space);
            wait(() => Flyout.IsOpen && Targets()[0].IsFocused);
            MouseClick(new Point(30, 390));
            wait(() => !Flyout.IsOpen);
            Check(Configuration == previous, "an outside click dismisses the quick panel without saving");
        }

        internal void CheckPriorityAndFailedWrite(DataGrid journal, Exchange selected, Func<bool> red, Func<bool> teal)
        {
            var source = journal.ItemsSource;
            string previous = Configuration;
            var stackSize = Stack.Bounds.Size;
            OpenWithEnter();
            var rule = Targets()[0];
            Check(Configuration == previous && red() && ReferenceEquals(journal.SelectedItem, selected),
                "opening several switches keeps the current winner and selected row");
            ClickOn(rule);
            wait(() => teal() && rule.IsChecked == false);
            Check(Flyout.IsOpen && rule.IsFocused && ReferenceEquals(Targets()[0], rule) && Stack.Bounds.Size == stackSize
                && ReferenceEquals(journal.ItemsSource, source) && ReferenceEquals(journal.SelectedItem, selected),
                "quick switching updates the winner without rebuilding the popup or journal");
            Check(ReadSettings().Rules[0].Enabled == false, "quick switching saves immediately");
            Check(CompactDots()[0] is { StrokeThickness: 2, Stroke: ISolidColorBrush ring } && ring.Color == Color.Parse(Red),
                "the disabled rule remains as a ring in its original compact position");

            var temp = System.IO.Path.Combine(profile, "journal-ui.json.tmp");
            string persisted = Configuration;
            Directory.CreateDirectory(temp);
            try
            {
                Press(Key.Space, PhysicalKey.Space);
                var error = Find<TextBlock>(Panel, "JournalColorQuickError");
                wait(() => error.IsEffectivelyVisible && rule.IsChecked == false);
                Check(error.Text == "Не удалось сохранить изменение." && Configuration == persisted && teal()
                    && rule.IsFocused && Flyout.IsOpen,
                    "a write failure restores the switch and preserves the file, current color, popup and focus");
            }
            finally { Directory.Delete(temp); }
            Press(Key.Space, PhysicalKey.Space);
            wait(() => red() && rule.IsChecked == true);
            Check(ReadSettings().Rules[0].Enabled && !Find<TextBlock>(Panel, "JournalColorQuickError").IsVisible,
                "enabling the first rule restores its color and clears a previous save error");
            Check(CompactDots()[0].Fill is ISolidColorBrush fill && fill.Color == Color.Parse(Red),
                "an enabled rule is filled again in the compact stack");
            Escape();
        }

        internal (Guid Id, bool Enabled)[] RuleStates() =>
            ReadSettings().Rules.Select(rule => (rule.Id, rule.Enabled)).ToArray();

        internal void CheckPaused((Guid Id, bool Enabled)[] previous, Func<bool> colorsUnchanged)
        {
            Check(!Switches.IsEffectivelyVisible && !Flyout.IsOpen,
                "pausing automatic colors hides the quick stack and its popup");
            Check(!ReadSettings().Enabled && RuleStates().SequenceEqual(previous) && colorsUnchanged(),
                "pausing preserves the individual rule flags and the manual marker");
        }

        internal void CheckResumed((Guid Id, bool Enabled)[] previous)
        {
            wait(() => Stack.IsEffectivelyVisible);
            Check(ReadSettings().Enabled && RuleStates().SequenceEqual(previous) && !Flyout.IsOpen,
                "resuming restores the quick stack with the same rules without opening its popup");
        }

        internal void CheckOverflow(string? screenshots)
        {
            owner.Width = owner.MinWidth;
            wait(() => owner.ClientSize.Width <= owner.MinWidth + 1);
            CheckCompact(4, "+12");
            CheckNarrowSearch(screenshots);
            OpenWithEnter();
            var items = Targets();
            var scroller = Find<ScrollViewer>(Panel, "JournalColorQuickScroll");
            wait(() => items.Length == 16 && items[0].Bounds.Height >= 32 && items[0].Bounds.Width >= 32);
            Check(Equals(AutomationProperties.GetName(items[14]), $"15. {DuplicateQuickRuleName}")
                && Equals(AutomationProperties.GetName(items[15]), $"16. {DuplicateQuickRuleName}"),
                "equal names and colors still have distinct accessible positions");
            CheckDuplicatePositions(items);
            CheckSurface();
            Capture(owner, screenshots, "quick-stack-harbor-minimum.png");
            var scrollBar = scroller.GetVisualDescendants().OfType<ScrollBar>()
                .Single(bar => bar.Orientation == global::Avalonia.Layout.Orientation.Vertical && bar.IsEffectivelyVisible);
            ClickOn(scrollBar);
            Check(Flyout.IsOpen, "clicking the scroll bar does not dismiss the quick panel");
            CheckLongFocusedName(items[12]);
            Check(items[15].Focus(NavigationMethod.Tab), "a rule after the compact limit is keyboard reachable");
            wait(() => scroller.Offset.Y > 0 && ToolTip.GetIsOpen(items[15]));
            Capture(owner, screenshots, "quick-stack-harbor-minimum-focused.png");
            var offset = scroller.Offset;
            Press(Key.Space, PhysicalKey.Space);
            wait(() => items[15].IsChecked == false);
            var saved = ReadSettings();
            Check(items[14].IsChecked == true && items[15].IsFocused && Flyout.IsOpen && scroller.Offset == offset &&
                saved.Rules[14].Enabled && !saved.Rules[15].Enabled && AutomationProperties.GetItemStatus(items[15]) == "Выключено",
                "toggling the last duplicate preserves focus and scroll and changes exactly its saved rule");
            Escape();
            owner.Width = 1200;
            wait(() => Math.Abs(owner.ClientSize.Width - 1200) <= 1);
            CheckCompact(6, "+10");
            wait(() => Find<Border>(owner, "SearchShortcutBadge").IsEffectivelyVisible);
            Check(Find<Border>(owner, "SearchShortcutBadge").IsEffectivelyVisible, "the wide search keeps its visible shortcut");
            OpenWithEnter();
            Capture(owner, screenshots, "quick-stack-harbor-wide.png");
            Escape();
            ((App)Application.Current!).ApplyTheme("Paper");
            OpenWithEnter();
            CheckSurface();
            items = Targets();
            CheckDuplicatePositions(items);
            Check(items[15].Focus(NavigationMethod.Tab), "the long duplicate also takes keyboard focus in wide Paper");
            wait(() => ToolTip.GetIsOpen(items[15]));
            Capture(owner, screenshots, "quick-stack-paper-wide.png");
            Escape();
        }

        private void CheckNarrowSearch(string? screenshots)
        {
            var searchRegion = Find<Grid>(owner, "JournalSearchRegion");
            var search = Find<TextBox>(owner, "UrlSearch");
            var journal = Find<DataGrid>(owner, "Journal");
            var shortcut = Find<Border>(owner, "SearchShortcutBadge");
            var clear = Find<Button>(owner, "ClearUrlSearchButton");
            var history = Find<Button>(owner, "UrlHistoryButton");
            var presenter = Find<TextPresenter>(search, "PART_TextPresenter");
            Check(shortcut.IsEffectivelyVisible == (searchRegion.Bounds.Width >= 170) && history.IsEffectivelyVisible,
                "the shortcut hint follows the search width and history stays visible at the minimum window width");

            void TypeStatus()
            {
                var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                owner.KeyPress(Key.K, modifier, PhysicalKey.K, "k");
                owner.KeyRelease(Key.K, modifier, PhysicalKey.K, "k");
                wait(() => search.IsFocused);
                owner.KeyTextInput("503");
                wait(() => search.Text == "503" && search.CaretIndex == 3 &&
                    journal.ItemsSource?.Cast<Exchange>().Count() == 2);
                Check(journal.ItemsSource!.Cast<Exchange>().All(row => row.Response.Status == 503),
                    "the actual keyboard shortcut and text input filter the two 503 rows");
                var caret = presenter.TextLayout.HitTestTextPosition(3);
                Check(presenter.IsEffectivelyVisible && presenter.Bounds.Width > caret.Right + 1 &&
                    clear.IsEffectivelyVisible && history.IsEffectivelyVisible,
                    "the narrow text presenter has room for all three characters and their caret beside both actions");
            }

            TypeStatus();
            Capture(owner, screenshots, "quick-search-harbor-minimum.png");
            var width = search.Bounds.Width;
            Press(Key.Enter, PhysicalKey.Enter);
            OpenWithEnter();
            TypeStatus();
            Check(Flyout.IsOpen && Math.Abs(search.Bounds.Width - width) <= .1,
                "opening the quick panel does not move or narrow the search");
            Capture(owner, screenshots, "quick-search-harbor-minimum-open.png");
            Escape();
            ClickOn(clear);
            wait(() => string.IsNullOrEmpty(search.Text) && journal.ItemsSource?.Cast<Exchange>().Count() == 5);
            ClickOn(history);
            var menu = (MenuFlyout)FlyoutBase.GetAttachedFlyout(history)!;
            wait(() => menu.IsOpen);
            var entry = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "503"));
            entry.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            menu.Hide();
            wait(() => search.Text == "503" && journal.ItemsSource?.Cast<Exchange>().Count() == 2);
            search.Clear();
            wait(() => journal.ItemsSource?.Cast<Exchange>().Count() == 5);
            Check(true, "clear and history remain usable at the minimum width");
        }

        private static void CheckDuplicatePositions(IReadOnlyList<ToggleButton> items)
        {
            var positions = items.Select(item => Find<TextBlock>(item, "JournalColorQuickPosition")).ToArray();
            Check(positions.Where(position => position.IsVisible).Select(position => position.Text).SequenceEqual(["#15", "#16"]),
                "only exact name-and-color duplicates display their two distinct priority numbers");
            Check(ToolTip.GetTip(items[15]) is TextBlock { Text: { } tip } && tip.Contains(DuplicateQuickRuleName, StringComparison.Ordinal),
                "the full duplicate name remains available as a mouse tooltip");
        }

        private void CheckLongFocusedName(ToggleButton item)
        {
            var initial = Panel.Bounds.Size;
            Check(item.Focus(NavigationMethod.Tab), "a target with a very long name is keyboard focusable");
            wait(() => ToolTip.GetIsOpen(item));
            Check(Panel.Bounds.Size == initial && item.IsFocused && ToolTip.GetTip(item) is TextBlock { Text: { } tip }
                && tip.Contains(LongQuickRuleName, StringComparison.Ordinal),
                "a clipped rule name appears in a keyboard tooltip without resizing the panel");
        }

        internal void CloseOwnerWithPanelOpen()
        {
            OpenWithEnter();
            var panel = Flyout;
            owner.Close();
            wait(() => !owner.IsVisible && !panel.IsOpen);
            Check(true, "closing the owner dismisses the quick panel before reopening the profile");
        }

        private void CheckCompact(int count, string remainder)
        {
            var dots = CompactDots();
            Check(dots.Length == count && Find<TextBlock>(Stack, "JournalColorTogglesRemainder").Text == remainder,
                "the compact stack keeps enough space for the toolbar and reports overflow");
            var positions = dots.Select(dot => dot.TranslatePoint(default, owner)!.Value.X).Order().ToArray();
            Check(dots.All(dot => Math.Abs(dot.Bounds.Width - 15) <= .1) &&
                positions.Zip(positions.Skip(1), (left, right) => right - left).All(step => Math.Abs(step - 6) <= .1),
                "adjacent circles overlap by sixty percent of their diameter");
        }

        private Ellipse[] CompactDots() => Find<Canvas>(Stack, "JournalColorTogglesStrip").GetVisualDescendants().OfType<Ellipse>()
            .Where(ellipse => ellipse.Name == "JournalColorDot").ToArray();

        private void CheckSurface()
        {
            var app = (App)Application.Current!;
            var option = Targets()[0].GetVisualDescendants().OfType<ContentPresenter>()
                .Single(presenter => presenter.Name == "PART_ContentPresenter");
            bool ColorMatches(IBrush? brush, string key) => brush is ISolidColorBrush actual &&
                app.Resources[key] is ISolidColorBrush expected && actual.Color == expected.Color;
            wait(() => option.Background is ISolidColorBrush { Color.A: 0 } &&
                option.BorderThickness == default && ColorMatches(option.Foreground, "Ink"));
            Check(!Panel.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Name == "JournalColorQuickFocusedName"),
                $"quick choices have themed text, unpainted backgrounds and no repeated name under the list in {app.CurrentThemeKey}");
            var background = ((ISolidColorBrush)app.Resources["SurfaceAlt"]!).Color;
            using var frame = owner.CaptureRenderedFrame()!;
            using var bytes = new MemoryStream();
            frame.Save(bytes);
            bytes.Position = 0;
            using var bitmap = SkiaSharp.SKBitmap.Decode(bytes);
            var origin = Panel.TranslatePoint(default, owner)!.Value;
            int x = (int)(origin.X + Panel.Bounds.Width - 10);
            int y = (int)origin.Y + 10;
            Check(background.A == 255 && bitmap.GetPixel(x, y) == new SkiaSharp.SKColor(background.R, background.G, background.B),
                $"the quick panel paints an opaque themed surface over the journal in {app.CurrentThemeKey}");
        }

        private JournalColorSettings ReadSettings()
        {
            using var json = JsonDocument.Parse(Configuration);
            return json.RootElement.GetProperty("RowColors").Deserialize<JournalColorSettings>()!;
        }

        private void Press(Key key, PhysicalKey physicalKey)
        {
            string? symbol = key == Key.Space ? " " : null;
            owner.KeyPress(key, RawInputModifiers.None, physicalKey, symbol);
            owner.KeyRelease(key, RawInputModifiers.None, physicalKey, symbol);
        }

        private void ClickOn(Control control)
        {
            if (!owner.IsActive) owner.Activate();
            Dispatcher.UIThread.RunJobs();
            owner.UpdateLayout();
            using var frame = owner.CaptureRenderedFrame();
            var point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, owner)!.Value;
            owner.MouseMove(new Point(point.X - 2, point.Y));
            owner.MouseMove(point);
            Check(owner.InputHitTest(point) is Visual target && target.GetSelfAndVisualAncestors().Contains(control),
                $"pointer hits the {control.GetType().Name} at its rendered coordinates");
            owner.MouseDown(point, MouseButton.Left, RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();
            owner.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }

        private void MouseClick(Point point)
        {
            owner.MouseMove(point);
            owner.MouseDown(point, MouseButton.Left, RawInputModifiers.LeftMouseButton);
            owner.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        }
    }
}
