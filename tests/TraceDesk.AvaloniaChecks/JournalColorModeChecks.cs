using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using TraceDesk.Avalonia;
using TraceDesk.Core;

internal static partial class JournalColorChecks
{
    private static readonly string[] HighlightLabels = ["Фон и полоса", "Фон строки", "Полоса слева", "Фон ячеек", "Цвет текста"];

    private static void CheckHighlightModes(MainWindow owner, TraceSession session, string profile, Exchange winner, Exchange unmatched,
        Func<Window> open, Action<Window> save, Action<string> mark, Action<Func<bool>> wait, string? screenshots)
    {
        var journal = Find<DataGrid>(owner, "Journal");
        var app = (App)Application.Current!;
        var columns = journal.Columns.Where(column => column.Header is "URL" or "Путь" or "Алиас").ToArray();
        var initialVisibility = columns.Select(column => column.IsVisible).ToArray();
        var status = journal.Columns.Single(column => Equals(column.Header, "Статус"));
        var file = System.IO.Path.Combine(profile, "journal-ui.json");
        var teal = Color.Parse(Teal);
        var defaultMode = JournalColorMode.RowAndMarker;
        var stored = ReadSettings().Rules[0];
        var legacy = JsonSerializer.SerializeToNode(stored)!.AsObject();
        legacy.Remove("Mode");
        legacy.Remove("MatchAny");
        Check(legacy.Deserialize<JournalColorRule>()?.MatchAny == false, "rules stored without a match option still require all conditions");
        Check(legacy.Deserialize<JournalColorRule>()?.Mode == defaultMode && stored.Mode == defaultMode,
            "old JSON and new rules default to row background and marker");
        JournalColorSettings ReadSettings() => JsonNode.Parse(File.ReadAllText(file))!["RowColors"]!.Deserialize<JournalColorSettings>()!;
        DataGridRow? Row(Exchange entry) => journal.GetVisualDescendants().OfType<DataGridRow>()
            .FirstOrDefault(row => row.IsEffectivelyVisible && ReferenceEquals(row.DataContext, entry));
        Border? Marker(Exchange entry) => Row(entry)?.GetVisualDescendants().OfType<Border>()
            .FirstOrDefault(marker => marker.Name == "JournalColorMarker" && marker.IsEffectivelyVisible);
        Rectangle Selection(DataGridRow row) => Find<Rectangle>(row, "BackgroundRectangle");
        TextBlock Text(DataGridColumn column, DataGridRow row) =>
            column.GetCellContent(row) is TextBlock value ? value :
                column.GetCellContent(row)!.GetVisualDescendants().OfType<TextBlock>().Single();
        DataGridCell Cell(DataGridColumn column, DataGridRow row) =>
            column.GetCellContent(row)!.FindAncestorOfType<DataGridCell>(includeSelf: true)!;
        bool IsTint(IBrush? brush) => brush is ISolidColorBrush fill &&
            fill.Color.R == teal.R && fill.Color.G == teal.G && fill.Color.B == teal.B && fill.Color.A < 255;
        Color Solid(IBrush? brush) => brush is ISolidColorBrush fill ? fill.Color : Colors.Transparent;
        Color Resource(string key) => Solid((IBrush)app.Resources[key]!);
        Color DefaultTextColor() => Solid((IBrush)new JournalFormat().Convert(winner, typeof(IBrush),
            "DefaultTextBrush", System.Globalization.CultureInfo.InvariantCulture)!);
        bool HasWinner() => Row(winner) is { } row &&
            AutomationProperties.GetHelpText(row)?.Contains("Самовывоз", StringComparison.Ordinal) == true;
        ComboBox Mode(Window editor) => Find<ComboBox>(editor, "JournalColorMode");

        var editor = open();
        var picker = Mode(editor);
        Check(picker.Items.Cast<object>().Select(item => item.ToString()).SequenceEqual(HighlightLabels) &&
            AutomationProperties.GetName(picker) == "Выделение" &&
            AutomationProperties.GetHelpText(picker)?.Contains("URL, Путь и Алиас", StringComparison.Ordinal) == true,
            "the highlight selector shows all five modes and describes the affected columns");
        Check(picker.Focus(NavigationMethod.Tab), "the mode selector is available by keyboard");
        KeyRule(editor, Key.Down, PhysicalKey.ArrowDown);
        wait(() => picker.SelectedIndex == 1);
        ToolTip.SetIsOpen(picker, true);
        var preview = ((StackPanel)ToolTip.GetTip(picker)!).Children.OfType<Border>().Single();
        wait(() => preview.Child is Grid { Bounds.Width: > 0 });
        Check(IsTint(((Grid)preview.Child!).Background) &&
            preview.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "/api/orders/42"),
            "the highlight tooltip previews a request in the draft mode and color");
        ToolTip.SetIsOpen(picker, false);
        Check(Solid(Marker(winner)?.Background) == teal, "changing a mode in the draft preserves the current mark");
        KeyRule(editor, Key.Escape, PhysicalKey.Escape);
        wait(() => !editor.IsVisible);
        Check(ReadSettings().Rules[0].Mode == defaultMode && Solid(Marker(winner)?.Background) == teal,
            "cancelled mode changes preserve the saved rule and journal");

        foreach (var column in columns) column.IsVisible = true;
        try
        {
            foreach (var mode in Enum.GetValues<JournalColorMode>())
            {
                if (mode != defaultMode)
                {
                    editor = open();
                    picker = Mode(editor);
                    picker.SelectedIndex = (int)mode;
                    if (mode == JournalColorMode.CellBackground && screenshots != null)
                    {
                        picker.IsDropDownOpen = true;
                        wait(() => picker.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>()
                            .Any(popup => popup.Child?.Bounds.Height > 0));
                        Capture(editor, screenshots, "manager-highlight-modes.png");
                        picker.IsDropDownOpen = false;
                    }
                    save(editor);
                    Check(ReadSettings().Rules[0].Mode == mode, $"the {mode} mode is saved on the winning rule");
                }
                wait(HasWinner);
                foreach (var theme in new[] { "Paper", "Harbor" })
                {
                    app.ApplyTheme(theme);
                    var baseline = DefaultTextColor();
                    var surface = Resource("Surface");
                    var selection = JournalColorPaint.Blend(surface, Resource("JournalHighlight"));
                    var textColor = JournalColorPaint.EndpointColor(teal, theme == "Harbor");
                    foreach (bool selected in new[] { false, true })
                    {
                        journal.SelectedItem = selected ? winner : unmatched;
                        foreach (var column in columns)
                        {
                            journal.ScrollIntoView(winner, column);
                            owner.UpdateLayout();
                            wait(() => Row(winner) is { } row && column.GetCellContent(row)?.Bounds.Width > 0);
                            var row = Row(winner)!;
                            Check(IsTint(Cell(column, row).Background) == (mode == JournalColorMode.CellBackground) &&
                                Solid(Text(column, row).Foreground) == (mode == JournalColorMode.CellText ? textColor : baseline),
                                $"{theme} {mode} selected={selected} paints only the specified part of {column.Header}");
                        }
                        var winningRow = Row(winner)!;
                        var marker = Marker(winner);
                        Check((marker != null) == (mode is JournalColorMode.RowAndMarker or JournalColorMode.LeftMarker) &&
                            (marker is null || marker.Bounds.Width == 3 && Solid(marker.Background) == teal) &&
                            IsTint(winningRow.Background) == (mode is JournalColorMode.RowAndMarker or JournalColorMode.RowBackground),
                            $"{theme} {mode} selected={selected} uses the correct row background and 3-DIP marker");
                        Check(!IsTint(Cell(status, winningRow).Background) && Marker(unmatched) == null &&
                            JournalColorPaint.GetCellText(Row(unmatched)!) == null && JournalColorPaint.GetCellBackground(Row(unmatched)!) == null,
                            "status and an unmatched row have no residue from the winning rule");
                        if (selected)
                        {
                            var outline = Selection(winningRow);
                            Check(outline.StrokeThickness == 1 && Solid(outline.Stroke) == Resource("JournalOutline") &&
                                (mode == JournalColorMode.RowBackground
                                    ? Solid(outline.Fill) != Resource("JournalHighlight") && HasPaintedSelection(owner, winningRow, Solid(outline.Fill))
                                    : Solid(outline.Fill) == Resource("JournalHighlight")),
                                $"the selected {theme} row preserves the normal outline in {mode}");
                        }
                    }
                    if (mode == JournalColorMode.CellText)
                        Check(JournalColorPaint.Contrast(textColor, surface) >= 4.5 && JournalColorPaint.Contrast(textColor, selection) >= 4.5,
                            $"{theme} text color meets 4.5:1 contrast on normal and selected rows");
                }
            }

            var alias = columns.Single(column => Equals(column.Header, "Алиас"));
            journal.ScrollIntoView(winner, alias);
            owner.UpdateLayout();
            var initialColumnIndex = alias.DisplayIndex;
            alias.DisplayIndex = 0;
            owner.UpdateLayout();
            var pinnedStroke = (Avalonia.Controls.Shapes.Path)((Grid)alias.GetCellContent(Row(winner)!)!).Children[0];
            Check(Solid(pinnedStroke.Stroke) == Resource("Ink"), "text mode does not change the pin icon color");
            alias.DisplayIndex = initialColumnIndex;
            foreach (var column in columns) column.IsVisible = false;
            owner.UpdateLayout();
            Check(HasWinner() && Marker(winner) == null && !IsTint(Row(winner)!.Background),
                "hiding all endpoint columns keeps the winning text rule without substituting a lower row rule");
            alias.IsVisible = true;
            journal.ScrollIntoView(winner, alias);
            owner.UpdateLayout();
            wait(() => Row(winner) is { } row && alias.GetCellContent(row) is { } content &&
                Solid(Text(alias, row).Foreground) == Solid(JournalColorPaint.GetCellText(content)));
            const string scrollFixture = "highlight-scroll-check.har";
            int originalCount = journal.ItemsSource!.Cast<Exchange>().Count();
            var start = DateTimeOffset.UtcNow.AddMinutes(1);
            session.Import(Enumerable.Range(1, 55).Select(i => new JournalImport.Entry(
                new() { Url = $"https://shop.example.test/scroll-check/{i}" }, new() { Status = 200 },
                start.AddSeconds(i), 48)), scrollFixture);
            try
            {
                wait(() => journal.ItemsSource!.Cast<Exchange>().Count() == originalCount + 55);
                var first = journal.ItemsSource!.Cast<Exchange>().Where(row => row.ImportedFileName == scrollFixture).MaxBy(row => row.Started)!;
                journal.ScrollIntoView(first, alias);
                owner.UpdateLayout();
                wait(() => Row(first) != null && Row(winner) == null);
                Check(JournalColorPaint.GetCellText(Row(first)!) == null &&
                    Solid(Text(alias, Row(first)!).Foreground) == DefaultTextColor(),
                    "a row realized after scrolling restores the ordinary endpoint text brush");
                journal.ScrollIntoView(winner, alias);
                owner.UpdateLayout();
                wait(() => Row(winner) is { } container && alias.GetCellContent(container) is { } endpoint &&
                    JournalColorPaint.GetCellText(endpoint) is { } matching && Solid(Text(alias, container).Foreground) == Solid(matching));
                Check(true, "scrolling back reapplies the matching text brush to the realized row");
            }
            finally
            {
                session.Remove(session.Snapshot().Where(row => row.ImportedFileName == scrollFixture).Select(row => row.Id));
                wait(() => journal.ItemsSource!.Cast<Exchange>().Count() == originalCount);
                journal.ScrollIntoView(winner, alias);
                owner.UpdateLayout();
            }
            editor = open();
            Find<CheckBox>(editor, "JournalColorEnabledCheck").IsChecked = false;
            save(editor);
            wait(() => Row(winner) is { } container && JournalColorPaint.GetCellText(container) == null &&
                Solid(Text(alias, container).Foreground) == DefaultTextColor());
            editor = open();
            Find<CheckBox>(editor, "JournalColorEnabledCheck").IsChecked = true;
            save(editor);
            wait(HasWinner);
            Check(JournalColorPaint.GetCellText(Row(winner)!) != null, "pausing restores ordinary text and resuming reapplies the mode");
            mark("Синий");
            wait(() => Solid(Marker(winner)?.Background) == Color.Parse("#4276ED"));
            Check(JournalColorPaint.GetCellText(Row(winner)!) == null, "manual row markup removes automatic text styling");
            mark("Сбросить");
            wait(() => HasWinner() && Marker(winner) == null && JournalColorPaint.GetCellText(Row(winner)!) != null);
            Capture(owner, screenshots, "journal-highlight-text.png");
        }
        finally
        {
            for (int i = 0; i < columns.Length; i++) columns[i].IsVisible = initialVisibility[i];
            journal.ScrollIntoView(winner, null);
        }

        editor = open();
        Mode(editor).SelectedIndex = 0;
        save(editor);
        wait(() => Solid(Marker(winner)?.Background) == teal && JournalColorPaint.GetCellText(Row(winner)!) == null);
        Check(true, "restoring the combined mode removes the text override and restores the default marker");
    }

    private static bool HasPaintedSelection(Window owner, DataGridRow row, Color paint)
    {
        var at = row.TranslatePoint(new Point(5, row.Bounds.Height / 2), owner)!.Value;
        using var frame = owner.CaptureRenderedFrame()!;
        using var stream = new MemoryStream();
        frame.Save(stream);
        stream.Position = 0;
        using var bitmap = SkiaSharp.SKBitmap.Decode(stream);
        var pixel = bitmap.GetPixel((int)at.X, (int)at.Y);
        return pixel == new SkiaSharp.SKColor(paint.R, paint.G, paint.B);
    }
}
