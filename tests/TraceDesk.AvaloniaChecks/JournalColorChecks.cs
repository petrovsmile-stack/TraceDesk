using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static partial class JournalColorChecks
{
    private const string Red = "#EA5056";
    private const string Teal = "#29B8B8";

    internal static void Run(MainWindow owner, TraceSession session, string profile, Action<Func<bool>> wait, string? screenshots)
    {
        CheckMatcher();
        if (screenshots != null) Directory.CreateDirectory(screenshots);
        var app = (App)Application.Current!;
        var journal = Find<DataGrid>(owner, "Journal");
        var now = DateTimeOffset.UtcNow;
        const string endpoint = "https://shop.example.test/api/delivery/quote";
        session.Import(
        [
            new(new() { Url = "https://shop.example.test/api/cart" }, new() { Status = 200 }, now.AddSeconds(-3), 999),
            new(new() { Url = "https://shop.example.test/api/cart" }, new() { Status = 200 }, now.AddSeconds(-2), 1000),
            new(new() { Url = endpoint + "?retry=1", Method = "POST",
                  Text = """{"delivery":"pickup"}""", Headers = [new("X-Client", "desktop")] },
                new() { Status = 503, Text = """{"state":"available"}""",
                    Headers = [new("Content-Type", "application/json"), new("X-Fulfillment", "pickup")] },
                now.AddSeconds(-1), 1300),
            new(new() { Url = endpoint, Method = "GET" }, new() { Status = 200 }, now, 48)
        ], "color-check.har");
        wait(() => journal.ItemsSource?.Cast<Exchange>().Count() == 4);
        var rows = journal.ItemsSource!.Cast<Exchange>().ToArray();
        var overlap = rows.Single(row => row.Request.Method == "POST");
        journal.SelectedItem = overlap;
        journal.ScrollIntoView(overlap, null);
        owner.UpdateLayout();
        var source = journal.ItemsSource;
        var quick = new QuickChecks(owner, profile, wait);
        var toolbarSettings = SettingsChecks.Open(owner, "SettingsJournal");
        foreach (var id in new[] { "Palette", "Colors", "Layout" })
            Find<ToggleSwitch>(toolbarSettings, "ToolbarShow" + id).IsChecked = true;
        Click(toolbarSettings.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Сохранить")));
        wait(() => !toolbarSettings.IsVisible);

        void CheckPaletteButton(int activeRules, string mode, bool paused = false)
        {
            var button = Find<Button>(owner, "JournalColorButton");
            string expectedTip = paused ? "Цвет строк журнала · Автоматическая подсветка на паузе" :
                activeRules == 0 ? "Цвет строк журнала" : $"Цвет строк журнала · Активных правил: {activeRules}";
            Check(button is { IsEffectivelyVisible: true, Content: IconGlyph { Kind: "Palette", IsEffectivelyVisible: true } }
                && button.Classes.Contains("active") == (activeRules != 0)
                && AutomationProperties.GetName(button) == "Цвет строк журнала" && Equals(ToolTip.GetTip(button), expectedTip),
                $"{mode}: the palette icon has no label or badge and keeps its tooltip and accessible name");
            var actions = (StackPanel)button.Parent!;
            var index = actions.Children.IndexOf(button);
            var clear = Find<Button>(owner, "ClearFiltersButton");
            Check(clear.TranslatePoint(new Point(clear.Bounds.Width, 0), owner)!.Value.X <= button.TranslatePoint(default, owner)!.Value.X
                && actions.Children[index + 1] is Border { Name: "JournalColorTogglesRegion", Child: JournalColorToggles }
                && actions.Children[index + 2] is Button { Name: "LayoutButton" },
                "the palette stays after reset and directly before the quick stack");
        }

        Window Open()
        {
            Click(Find<Button>(owner, "JournalColorButton"));
            var dialog = owner.OwnedWindows.Single(window => window.Title == "Автоматическая подсветка");
            dialog.UpdateLayout();
            return dialog;
        }

        void SetCondition(Window editor, int number, string field, string comparison, string value)
        {
            Select(Find<ComboBox>(editor, $"JournalColorField{number}"), field);
            var choice = Find<ComboBox>(editor, $"JournalColorComparison{number}");
            if (field == "Длительность")
                Check(choice.Items.Cast<string>().SequenceEqual(["больше", "меньше"]),
                    "the duration editor offers only both strict comparisons");
            Select(choice, comparison);
            Find<TextBox>(editor, $"JournalColorValue{number}").Text = value;
        }

        void AddRule(Window editor, string name, int paletteIndex, params (string Field, string Comparison, string Value)[] definitions)
        {
            Click(Find<Button>(editor, "JournalColorAddRuleButton"));
            Find<TextBox>(editor, "JournalColorRuleName").Text = name;
            SetRuleColor(editor, paletteIndex, wait);
            for (int i = 0; i < definitions.Length; i++)
            {
                if (i != 0) Click(Find<Button>(editor, "JournalColorAddConditionButton"));
                var (field, comparison, value) = definitions[i];
                SetCondition(editor, i + 1, field, comparison, value);
            }
        }

        void Save(Window editor)
        {
            var button = Find<Button>(editor, "JournalColorSaveButton");
            wait(() => button.IsEnabled);
            Click(button);
            wait(() => !editor.IsVisible);
        }

        DataGridRow? Realized(Exchange entry) => journal.GetVisualDescendants().OfType<DataGridRow>()
            .FirstOrDefault(row => row.IsEffectivelyVisible && ReferenceEquals(row.DataContext, entry));
        Border? Marker(Exchange entry) => Realized(entry)?.GetVisualDescendants().OfType<Border>()
            .FirstOrDefault(marker => marker.Name == "JournalColorMarker" && marker.IsEffectivelyVisible);
        bool IsMarked(Exchange entry, string color) => Marker(entry)?.Background is ISolidColorBrush brush
            && brush.Color == Color.Parse(color);
        ContextMenu OpenRowMenu()
        {
            owner.UpdateLayout();
            var row = Realized(overlap)!;
            var point = row.TranslatePoint(new Point(18, row.Bounds.Height / 2), owner)!.Value;
            owner.MouseMove(point);
            owner.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
            owner.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
            var menu = journal.ContextMenu!;
            wait(() => menu.IsOpen);
            return menu;
        }

        MenuItem ContextCommand(string title)
        {
            var menu = OpenRowMenu();
            var highlights = menu.ItemsView.OfType<MenuItem>().Single(item => Equals(item.Header, "Подсветка записей"));
            var command = highlights.ItemsView.OfType<MenuItem>().Single(item => Equals(item.Header, title));
            menu.Close();
            return command;
        }

        var rowMenu = OpenRowMenu();
        var entries = rowMenu.ItemsView.OfType<MenuItem>().ToArray();
        Check(entries.Select(item => item.Header).SequenceEqual([
            "Копировать", "Добавить в фильтры", "Добавить в сравнение",
            "Повторить запрос", "Изменить и повторить…", "Обработка трафика",
            "Закрепить запрос", "Добавить комментарий…", "Настроить алиас…", "Подсветка записей",
            "HTTPS для хоста", "Удаление из журнала", "Экспортировать в HAR…"]), "the single-entry menu follows the approved action order");
        Check(entries[0].ItemsView.OfType<MenuItem>().Select(item => item.Header).SequenceEqual([
            "URL", "Включать Authorization и Cookie в cURL", "cURL для PowerShell", "cURL для Bash"]),
            "the copy submenu groups URL and both cURL variants");
        Check(entries[8] is { Icon: IconGlyph { Kind: "Tag" }, InputGesture.Key: Key.F2 }
            && entries[4].Icon is IconGlyph { Kind: "Edit" }, "alias is a separate F2 action with a tag icon");
        Check(entries[10].ItemsView.OfType<MenuItem>().Any(item => item.Header is "Просмотр HTTPS" &&
            item.ToggleType == MenuItemToggleType.CheckBox), "the HTTPS host inspection action displays its state as a checkbox");
        rowMenu.Close();

        CheckPaletteButton(0, "automatic colors enabled without rules");
        Check(!quick.Stack.IsEffectivelyVisible, "with zero rules the toolbar shows only the palette");
        CheckPaletteText();

        void CheckPaletteText()
        {
            var previous = app.CurrentThemeKey;
            app.ApplyTheme("Studio");
            const string sample = "light-text.har";
            string[] paths = ["Account/Settings", "QS_PLByInstrument", "Data/AccountList", "Widgets/List", "Screen/List", "UserStat/ByTrade"];
            session.Import(paths.Select((path, i) => new JournalImport.Entry(
                new() { Method = "GET", Url = $"https://example.test/{path}" }, new() { Status = 200 },
                now.AddSeconds(i + 1), 50)), sample);
            wait(() => journal.ItemsSource!.Cast<Exchange>().Count() == rows.Length + paths.Length);
            var examples = journal.ItemsSource!.Cast<Exchange>().Where(entry => entry.ImportedFileName == sample).ToArray();
            var draft = Open();
            foreach (var (path, color) in new[] { ("PLByInstrument", 3), ("Screen/List", 16) })
            {
                AddRule(draft, path, color, ("Путь", "содержит", path));
                Find<ComboBox>(draft, "JournalColorMode").SelectedIndex = (int)JournalColorMode.CellText;
            }
            Save(draft);
            var alias = journal.Columns.Single(c => c.Header is "Алиас");
            TextBlock Alias(string path) => alias.GetCellContent(Realized(examples.Single(e => e.Path == path))!)!
                .GetVisualDescendants().OfType<TextBlock>().Single();
            journal.SelectedItem = null;
            journal.ScrollIntoView(examples[0], alias);
            draft = Open();
            var colorPicker = Find<Button>(draft, "JournalColorRuleSwatch");
            var palette = (UniformGrid)((Flyout)colorPicker.Flyout!).Content!;
            Color Paint(IBrush? brush) => ((ISolidColorBrush)brush!).Color;
            Color Sample(int index) => Paint(((Border)((Button)palette.Children[index]).Content!).Background);
            foreach (var theme in App.Themes)
            {
                app.ApplyTheme(theme.Key);
                owner.UpdateLayout();
                wait(() => examples.All(e => Realized(e) != null) &&
                    examples.Count(e => JournalColorPaint.GetCellText(Realized(e)!) != null) == 2);
                var purple = Alias("/QS_PLByInstrument");
                var pink = Alias("/Screen/List");
                var surface = ((ISolidColorBrush)app.Resources["Surface"]!).Color;
                var selection = JournalColorPaint.Blend(surface, ((ISolidColorBrush)app.Resources["JournalHighlight"]!).Color);
                var dots = Find<Canvas>(owner, "JournalColorTogglesStrip").GetVisualDescendants().OfType<Ellipse>()
                    .Where(dot => dot.Name == "JournalColorDot").ToArray();
                var list = RuleRows(draft).Select(row => ((Grid)ChooseRule(row).Content!).Children.OfType<Border>().Single()).ToArray();
                Check(Paint(Find<Border>(draft, "JournalColorSelectedSwatch").Background) == Paint(purple.Foreground) &&
                    Sample(3) == Paint(purple.Foreground) && Sample(16) == Paint(pink.Foreground) &&
                    Paint(list[0].Background) == Sample(3) && Paint(list[1].Background) == Sample(16) &&
                    Paint(dots[0].Fill) == Sample(3) && Paint(dots[1].Fill) == Sample(16),
                    $"{theme.Key} palette {Sample(3)}/{Sample(16)}, picker {Paint(Find<Border>(draft, "JournalColorSelectedSwatch").Background)}, " +
                    $"list {Paint(list[0].Background)}/{Paint(list[1].Background)} and toolbar {Paint(dots[0].Fill)}/{Paint(dots[1].Fill)} " +
                    $"match the actual purple and pink alias text {Paint(purple.Foreground)}/{Paint(pink.Foreground)}");
                var colors = Enumerable.Range(0, palette.Children.Count).Select(Sample).ToArray();
                Check(colors.Distinct().Count() == 20 && colors.All(c => JournalColorPaint.Contrast(c, surface) >= 4.5 &&
                    JournalColorPaint.Contrast(c, selection) >= 4.5), $"{theme.Key} has twenty distinct readable text colors");
                if (screenshots != null && theme.Key is "Studio" or "Harbor")
                {
                    var flyout = (Flyout)colorPicker.Flyout!;
                    flyout.ShowAt(colorPicker);
                    wait(() => flyout.IsOpen && palette.Bounds.Height > 0);
                    using var frame = TopLevel.GetTopLevel(palette)!.CaptureRenderedFrame()!;
                    frame.Save(System.IO.Path.Combine(screenshots, $"text-{theme.Key.ToLowerInvariant()}-palette.png"));
                    flyout.Hide();
                }
                Capture(owner, screenshots, $"text-{theme.Key}.png");
                if (theme.Dark) continue;
                foreach (var label in new[] { purple, pink })
                {
                    var paint = ((ISolidColorBrush)label.Foreground!).Color;
                    Check(new HsvColor(paint).S > .85 && JournalColorPaint.Contrast(paint, surface) >= 4.5 &&
                        JournalColorPaint.Contrast(paint, selection) >= 4.5 && label.FontWeight == FontWeight.Bold,
                        $"{theme.Key} {label.Text} retains saturation and contrast on regular and selected rows ({paint})");
                }
                Check(Alias("/Widgets/List").FontWeight == FontWeight.Normal && purple.Foreground != pink.Foreground,
                    $"{theme.Key} light text uses distinct colors and leaves neighboring aliases unchanged");
            }
            app.ApplyTheme(previous);
            var mode = Find<ComboBox>(draft, "JournalColorMode");
            mode.SelectedIndex = (int)JournalColorMode.LeftMarker;
            Check(Sample(3) == Color.Parse("#B788E9"), "marker mode restores the original purple swatch");
            mode.SelectedIndex = (int)JournalColorMode.CellText;
            Check(Sample(3) == Paint(Alias("/QS_PLByInstrument").Foreground), "text mode restores the rendered swatch");
            foreach (var _ in RuleRows(draft)) Click(RemoveRuleButton(RuleRows(draft)[0]));
            Save(draft);
            session.Remove(examples.Select(e => e.Id));
            wait(() => journal.ItemsSource!.Cast<Exchange>().Count() == rows.Length);
            journal.SelectedItem = overlap;
            journal.ScrollIntoView(overlap, null);
            owner.UpdateLayout();
        }

        var editor = Open();
        AddRule(editor, "Ошибки сервера", 14, ("Статус", "равно", "5xx"));
        CheckInlineRuleValidation(editor, wait, screenshots);
        Save(editor);
        wait(() => IsMarked(overlap, Red));
        quick.CheckSingleRule(() => IsMarked(overlap, Red) && ReferenceEquals(journal.ItemsSource, source), screenshots);
        editor = Open();
        AddRule(editor, "Медленные ответы", 12, ("Статус", "равно", "200"), ("Длительность", "больше", "999"));
        AddRule(editor, "Самовывоз", 6,
            ("Тело запроса", "содержит", @"""delivery"":""pickup"""),
            ("Тело ответа", "содержит", @"""state"":""available"""),
            ("Заголовки запроса", "содержит", "x-client: desktop"),
            ("Заголовки ответа", "содержит", "X-Fulfillment: pickup"));
        CheckValidationAcrossRules(editor, wait);
        Check(Find<CheckBox>(editor, "JournalColorEnabledCheck") is { Content: "Применять правила подсветки" } global &&
            AutomationProperties.GetName(global) == "Применять правила подсветки",
            "the editor title and global checkbox use the new labels and accessible name");
        foreach (var theme in new[] { "Paper", "Harbor" })
        {
            app.ApplyTheme(theme);
            editor.Width = 770;
            wait(() => Math.Abs(editor.ClientSize.Width - 770) <= 1);
            CheckColorPicker(editor, wait, theme);
            Capture(editor, screenshots, $"manager-{theme.ToLowerInvariant()}.png");
            CheckCompactPayloadEditor(editor, wait, theme);
            CheckColorPicker(editor, wait, theme, screenshots);
            var ordered = Find<TextBlock>(editor, "JournalColorOrderedPriority");
            bool ReadableHint(TextBlock hint) => hint.IsEffectivelyVisible && hint.Bounds.Height + 1 >= hint.TextLayout.Height
                && hint.TranslatePoint(new Point(hint.Bounds.Width, hint.Bounds.Height), editor) is { } bottom
                && bottom.X < editor.ClientSize.Width && bottom.Y < editor.ClientSize.Height - 30;
            wait(() => ReadableHint(ordered));
            Check(ordered.Text == "Чем выше правило в списке, тем выше его приоритет.",
                $"the rule order explanation fits at the minimum editor width in {theme}");
            Check(!editor.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text is
                "Ручная отметка имеет приоритет." or "После сохранения" ||
                label.Text?.Contains("Для одного заголовка", StringComparison.Ordinal) == true),
                "the editor has no preview, manual priority or header comparison copy");
            Capture(editor, screenshots, $"manager-{theme.ToLowerInvariant()}-minimum.png");
        }
        Save(editor);
        wait(() => IsMarked(overlap, Red));
        quick.CheckPriorityAndFailedWrite(journal, overlap, () => IsMarked(overlap, Red), () => IsMarked(overlap, Teal));
        var marked = Marker(overlap)!;
        Check(ReferenceEquals(journal.ItemsSource, source) && ReferenceEquals(journal.SelectedItem, overlap)
            && Realized(overlap) is { IsSelected: true }, "saving ordered rules updates the current view and preserves selection");
        Check(marked.Bounds.Width == 3 && marked.Bounds.Height > 8, "selected row has a narrow left marker");
        wait(() => IsMarked(rows.Single(row => row.Response.Status == 200 && row.DurationMs == 1000), "#F59A35"));
        Check(Marker(rows.Single(row => row.DurationMs == 999)) == null, "duration includes 1000 ms and excludes 999 ms");

        foreach (var theme in new[] { "Paper", "Harbor" })
        {
            app.ApplyTheme(theme);
            owner.Width = owner.MinWidth;
            wait(() => owner.ClientSize.Width <= owner.MinWidth + 1 && IsMarked(overlap, Red));
            CheckPaletteButton(3, $"minimum width in {theme}");
            var row = Realized(overlap)!;
            Check(row.GetVisualDescendants().OfType<Rectangle>().Any(rectangle => rectangle.Name == "BackgroundRectangle" &&
                rectangle.Fill is ISolidColorBrush fill && app.Resources["JournalHighlight"] is ISolidColorBrush highlight &&
                fill.Color == highlight.Color), $"selected row retains the standard background in {theme}");
            Check(AutomationProperties.GetHelpText(row)?.Contains("Ошибки сервера", StringComparison.Ordinal) == true,
                "rule name is available through row automation help");
            CheckMarkerPixel(owner, Marker(overlap)!, Color.Parse(Red));
            Capture(owner, screenshots, $"journal-{theme.ToLowerInvariant()}-minimum.png");
            owner.Width = 1200;
            wait(() => Math.Abs(owner.ClientSize.Width - 1200) <= 1);
            CheckPaletteButton(3, $"wide window in {theme}");
            Capture(owner, screenshots, $"journal-{theme.ToLowerInvariant()}.png");
        }

        editor = Open();
        CheckRuleListDeletion(editor, wait, screenshots);
        KeyRule(editor, Key.Escape, PhysicalKey.Escape);
        wait(() => !editor.IsVisible);

        editor = Open();
        Click(ChooseRule(RuleRows(editor)[2]));
        CheckRuleListReordering(editor, wait, screenshots);
        Check(IsMarked(overlap, Red), "reordering the draft leaves the live marker unchanged until saved");
        Save(editor);
        wait(() => IsMarked(overlap, Teal));
        using (var json = JsonDocument.Parse(File.ReadAllText(System.IO.Path.Combine(profile, "journal-ui.json"))))
        {
            var saved = json.RootElement.GetProperty("RowColors").Deserialize<JournalColorSettings>()!;
            Check(saved.Enabled && saved.Rules[0].Name == "Самовывоз" && saved.Rules[0].Conditions.Length == 4,
                "all four separate payload fields and rule priority persisted");
        }
        editor = Open();
        SetCondition(editor, 4, "Заголовки ответа", "равно", "X-Fulfillment: pickup");
        Save(editor);
        wait(() => IsMarked(overlap, Red));
        editor = Open();
        var logic = Find<ComboBox>(editor, "JournalColorMatch");
        Check(logic.SelectedItem is "Выполняются все условия", "rules require every condition by default");
        Select(logic, "Выполняется любое условие");
        Check(IsMarked(overlap, Red), "change to OR is a draft until saved");
        Save(editor);
        wait(() => IsMarked(overlap, Teal));
        editor = Open();
        Check(Find<ComboBox>(editor, "JournalColorMatch").SelectedIndex == 1, "the selected rule retains OR");
        Click(ChooseRule(RuleRows(editor)[1]));
        Check(Find<ComboBox>(editor, "JournalColorMatch").SelectedIndex == 0, "other rules still use AND");
        Click(ChooseRule(RuleRows(editor)[0]));
        Select(Find<ComboBox>(editor, "JournalColorMatch"), "Выполняются все условия");
        Save(editor);
        wait(() => IsMarked(overlap, Red));
        editor = Open();
        SetCondition(editor, 4, "Заголовки ответа", "содержит", "X-Fulfillment: pickup");
        Save(editor);
        wait(() => IsMarked(overlap, Teal));
        Check(true, "the journal compares the full response header block for equality");
        CheckHighlightModes(owner, session, profile, overlap, rows.Single(row => row.DurationMs == 999),
            Open, Save, color => ContextCommand("Цвет этой записи").ItemsView.OfType<MenuItem>()
                .Single(item => Equals(item.Header, color)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)), wait, screenshots);

        session.Annotate(overlap, false, "Проверка комментария", "");
        var manual = ContextCommand("Цвет этой записи");
        manual.ItemsView.OfType<MenuItem>().Single(item => Equals(item.Header, "Синий")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        wait(() => IsMarked(overlap, "#4276ED"));
        Check((string?)ToolTip.GetTip(Realized(overlap)!) == "Проверка комментария", "manual color wins and preserves the comment tooltip");
        manual = ContextCommand("Цвет этой записи");
        manual.ItemsView.OfType<MenuItem>().Single(item => Equals(item.Header, "Сбросить")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        wait(() => IsMarked(overlap, Teal));
        ContextCommand("Создать правило…").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        editor = owner.OwnedWindows.Single(window => window.Title == "Автоматическая подсветка");
        Check(Find<TextBox>(editor, "JournalColorValue1").Text == "shop.example.test" &&
            Find<TextBox>(editor, "JournalColorValue2").Text == "/api/delivery/quote", "context action seeds host and the exact path without query");
        Capture(editor, screenshots, "manager-from-row.png");
        editor.Close();
        session.Import([new(overlap.Request, overlap.Response, now.AddSeconds(1), overlap.DurationMs)], "color-addition.har");
        wait(() => journal.ItemsSource?.Cast<Exchange>().Count() == 5);
        var added = journal.ItemsSource!.Cast<Exchange>().Single(row => row.ImportedFileName == "color-addition.har");
        journal.ScrollIntoView(added, null);
        owner.UpdateLayout();
        wait(() => IsMarked(added, Teal));
        Check(ReferenceEquals(journal.ItemsSource, source), "newly imported requests get color without replacing the view");
        journal.ScrollIntoView(overlap, null);
        owner.UpdateLayout();
        journal.SelectedItem = overlap;
        manual = ContextCommand("Цвет этой записи");
        manual.ItemsView.OfType<MenuItem>().Single(item => Equals(item.Header, "Синий")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        wait(() => IsMarked(overlap, "#4276ED"));
        var ruleStatesBeforePause = quick.RuleStates();
        editor = Open();
        var notice = Find<Grid>(owner, "JournalColorPausedNotice");
        var paused = Find<TextBlock>(editor, "JournalColorPaused");
        Check(!paused.IsVisible && Find<TextBox>(editor, "JournalColorRuleName").IsEffectivelyEnabled,
            "active highlighting keeps rules editable without a pause hint");
        Find<CheckBox>(editor, "JournalColorEnabledCheck").IsChecked = false;
        editor.UpdateLayout();
        Check(paused.IsEffectivelyVisible && paused.Text == "После сохранения правила не будут применяться." && !notice.IsVisible &&
            Find<TextBox>(editor, "JournalColorRuleName").IsEffectivelyEnabled,
            "pausing in the draft explains the change and keeps rules editable");
        Capture(editor, screenshots, "manager-paused.png");
        var temp = System.IO.Path.Combine(profile, "journal-ui.json.tmp");
        Directory.CreateDirectory(temp);
        try
        {
            Click(Find<Button>(editor, "JournalColorSaveButton"));
            Check(editor.IsVisible && !notice.IsVisible &&
                Find<TextBlock>(editor, "JournalColorFeedback") is { IsVisible: true, Text: { } error } &&
                error.Contains("Не удалось сохранить правила"), "failed writes keep the editor open without a success notice");
        }
        finally { Directory.Delete(temp); }
        Save(editor);
        wait(() => Marker(added) == null);
        Check(notice.IsEffectivelyVisible && notice.Children.OfType<TextBlock>().Single().Text ==
            "Правила сохранены. Автоматическая подсветка отключена.", "saving while paused shows a notice in the journal");
        Capture(owner, screenshots, "journal-paused-notice.png");
        Click(notice.Children.OfType<Button>().Single());
        Check(!notice.IsVisible, "the paused notice can be dismissed");
        editor = Open();
        Select(Find<ComboBox>(editor, "JournalColorMatch"), "Выполняется любое условие");
        Save(editor);
        Check(notice.IsEffectivelyVisible, "saving changes while already paused shows the notice again");
        CheckPaletteButton(0, "automatic colors paused", paused: true);
        quick.CheckPaused(ruleStatesBeforePause, () => Marker(added) == null && IsMarked(overlap, "#4276ED"));
        Check(ReferenceEquals(journal.ItemsSource, source) && ReferenceEquals(journal.SelectedItem, overlap) &&
            IsMarked(overlap, "#4276ED"), "disabling auto-color preserves the selection and manual mark");
        manual = ContextCommand("Цвет этой записи");
        manual.ItemsView.OfType<MenuItem>().Single(item => Equals(item.Header, "Сбросить")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        wait(() => Marker(overlap) == null);

        editor = Open();
        Select(Find<ComboBox>(editor, "JournalColorMatch"), "Выполняются все условия");
        Find<CheckBox>(editor, "JournalColorEnabledCheck").IsChecked = true;
        Save(editor);
        Check(!notice.IsVisible, "resuming clears the paused notice");
        wait(() => IsMarked(added, Teal));
        quick.CheckResumed(ruleStatesBeforePause);

        var search = Find<TextBox>(owner, "UrlSearch");
        search.Text = "/api/cart";
        wait(() => journal.ItemsSource?.Cast<Exchange>().Count() == 2);
        var filtered = journal.ItemsSource;
        editor = Open();
        foreach (var check in Find<StackPanel>(editor, "JournalColorRulesList").GetVisualDescendants().OfType<CheckBox>())
            check.IsChecked = false;
        Save(editor);
        CheckPaletteButton(0, "automatic colors enabled with all rules disabled");
        editor = Open();
        foreach (var check in Find<StackPanel>(editor, "JournalColorRulesList").GetVisualDescendants().OfType<CheckBox>())
            check.IsChecked = true;
        Save(editor);
        Check(ReferenceEquals(journal.ItemsSource, filtered) && filtered!.Cast<Exchange>().All(row => row.Path == "/api/cart"),
            "rules can be saved without altering the current filter");
        search.Text = "";
        wait(() => journal.ItemsSource?.Cast<Exchange>().Count() == 5);
        journal.ScrollIntoView(overlap, null);
        owner.UpdateLayout();
        wait(() => IsMarked(overlap, Teal));
        Check(true, "a row hidden during rule changes matches after clearing the filter");

        editor = Open();
        for (int i = 0; i < 13; i++)
            AddRule(editor, i >= 10 ? DuplicateQuickRuleName : i == 9 ? LongQuickRuleName : $"Проверка переполнения {i + 1}",
                i == 10 ? 6 : 14,
                ("Хост", "равно", "do-not-highlight.example.test"));
        Save(editor);
        quick.CheckOverflow(screenshots);
        editor = Open();
        CheckLongRuleDrag(editor, wait);
        KeyRule(editor, Key.Escape, PhysicalKey.Escape);
        wait(() => !editor.IsVisible);

        quick.CloseOwnerWithPanelOpen();
        var reopened = new MainWindow(profile, null);
        reopened.Show();
        try
        {
            var reloaded = Find<DataGrid>(reopened, "Journal");
            wait(() => reloaded.ItemsSource?.Cast<Exchange>().Count() == 5);
            var previous = reloaded.ItemsSource!.Cast<Exchange>().Single(row => row.Id == overlap.Id);
            reloaded.ScrollIntoView(previous, null);
            reopened.UpdateLayout();
            wait(() => reloaded.GetVisualDescendants().OfType<DataGridRow>()
                .Where(row => ReferenceEquals(row.DataContext, previous))
                .SelectMany(row => row.GetVisualDescendants().OfType<Border>())
                .Any(marker => marker.Name == "JournalColorMarker" && marker.IsEffectivelyVisible &&
                    marker.Background is ISolidColorBrush brush && brush.Color == Color.Parse(Teal)));
            Check(true, "opening the same profile restores the rules and colors its saved HAR rows");
            var restoredQuick = new QuickChecks(reopened, profile, wait);
            restoredQuick.OpenWithEnter();
            Check(restoredQuick.Targets().Length == 16 && restoredQuick.Targets()[14].IsChecked == true
                && restoredQuick.Targets()[15].IsChecked == false,
                "the quick stack restores the chosen rule by identity after restart");
            restoredQuick.Escape();
        }
        finally
        {
            reopened.Close();
            wait(() => !reopened.IsVisible);
        }
    }

    private static void CheckMatcher()
    {
        var shortDuration = new JournalColorRule(Guid.NewGuid(), "Быстрые", Red, true,
            [new(JournalColorField.Duration, JournalColorComparison.LessThan, "1")]);
        var durationMatcher = new JournalColorMatcher([shortDuration]);
        Check(durationMatcher.Find(new Exchange { ImportedFileName = "zero.har", DurationMs = 0 }, default) == shortDuration &&
            durationMatcher.Find(new Exchange { ImportedFileName = "unknown.har", DurationMs = -1 }, default) == null,
            "a known zero HAR duration matches the color rule while an absent measurement does not");
        int bodyReads = 0;
        var row = new Exchange
        {
            RequestBytes = 200,
            Request = new()
            {
                Url = "https://shop.example.test/api/delivery/quote?retry=1",
                Headers = [new("X-Client", "Desktop")],
                CapturedBodyLength = 12,
                LoadBody = () => { bodyReads++; return "partial body"u8.ToArray(); }
            },
            Response = new() { Status = 503, Text = """{"state":"available"}""", Headers = [new("X-Fulfillment", "Pickup")] }
        };
        bool Matches(params JournalColorCondition[] conditions)
        {
            var rule = new JournalColorRule(Guid.NewGuid(), "Правило", Red, true, conditions);
            return new JournalColorMatcher([rule]).Find(row, CancellationToken.None) != null;
        }
        Check(Matches(new JournalColorCondition(JournalColorField.RequestHeaders, JournalColorComparison.Contains, "x-client: desktop"))
            && Matches(new JournalColorCondition(JournalColorField.ResponseHeaders, JournalColorComparison.Equals, "x-fulfillment: pickup"))
            && Matches(new JournalColorCondition(JournalColorField.ResponseBody, JournalColorComparison.Contains, "available")),
            "request headers, response headers, and response body match independently, with case-independent text");
        Check(!Matches(new JournalColorCondition(JournalColorField.RequestBody, JournalColorComparison.Contains, "partial"))
            && !Matches(new JournalColorCondition(JournalColorField.RequestBody, JournalColorComparison.DoesNotContain, "other"))
            && !Matches(new JournalColorCondition(JournalColorField.RequestBody, JournalColorComparison.DoesNotEqual, "other"))
            && bodyReads == 0, "truncated text cannot produce any match or trigger a body read");
        var expired = new Exchange
        {
            Request = new() { CapturedBodyLength = 4, LoadBody = () => throw new JournalEntryExpiredException() }
        };
        var negative = new JournalColorRule(Guid.NewGuid(), "Пропавший ответ", Red, true,
            [new(JournalColorField.RequestBody, JournalColorComparison.DoesNotContain, "text")]);
        Check(new JournalColorMatcher([negative]).Find(expired, CancellationToken.None) == null,
            "a deleted request does not match a negative body comparison");
        var either = negative with
        {
            MatchAny = true,
            Conditions = [new(JournalColorField.Status, JournalColorComparison.Equals, "500"),
                new(JournalColorField.Status, JournalColorComparison.Equals, "503")]
        };
        var fallback = shortDuration with { Conditions = [either.Conditions[1]] };
        Check(new JournalColorMatcher([either, fallback]).Find(row, default) == either &&
            new JournalColorMatcher([either]).Find(expired, default) == null &&
            new JournalColorMatcher([either with { Enabled = false }, fallback]).Find(row, default) == fallback,
            "OR matches later conditions, rejects rows with no match and respects priority and disabled rules");
        var fast = either with { Conditions = [negative.Conditions[0], either.Conditions[1]] };
        var lazy = new Exchange
        {
            Request = new() { CapturedBodyLength = 4, LoadBody = () => throw new InvalidOperationException("unexpected body read") },
            Response = new() { Status = 503 }
        };
        Check(new JournalColorMatcher([fast]).Find(lazy, default) == fast, "an OR status match avoids loading the request body");
        var seed = JournalColorRule.FromEntry(row, Red);
        Check(seed.Conditions.Select(condition => condition.Value).SequenceEqual(["shop.example.test", "/api/delivery/quote"]),
            "a new rule from a row uses host and exact path without query");
    }

    private static T Find<T>(Control parent, string name) where T : Control =>
        parent.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Select(ComboBox selector, string value)
    {
        selector.SelectedIndex = selector.Items.Cast<string>().ToList().IndexOf(value);
        if (selector.SelectedIndex < 0) throw new InvalidOperationException($"Нет варианта «{value}».");
    }

    private static void Capture(Window window, string? directory, string name)
    {
        if (directory == null) return;
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame()!;
        using var file = File.Create(System.IO.Path.Combine(directory, name));
        frame.Save(file);
    }

    private static void CheckMarkerPixel(Window window, Border marker, Color expected)
    {
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame()!;
        using var encoded = new MemoryStream();
        frame.Save(encoded);
        encoded.Position = 0;
        using var bitmap = SkiaSharp.SKBitmap.Decode(encoded);
        var origin = marker.TranslatePoint(default, window)!.Value;
        var pixel = bitmap.GetPixel((int)origin.X + 1, (int)(origin.Y + marker.Bounds.Height / 2));
        Check(pixel == new SkiaSharp.SKColor(expected.R, expected.G, expected.B), "marker is painted over the selected row");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException(label);
        Console.WriteLine($"PASS {label}");
    }
}
